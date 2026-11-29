using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using GameScreenTranslator.Models;

namespace GameScreenTranslator.Services.Translation;

public sealed class TranslationRunInfo
{
    public string UsedEngineName { get; init; } = string.Empty;
    public bool UsedFallback { get; init; }
    public string? FallbackNotice { get; init; }
}

public sealed class CachedTranslationService
{
    private readonly HttpClient _httpClient;
    private readonly ConcurrentDictionary<string, string> _cache = new();

    public CachedTranslationService()
    {
        _httpClient = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(20)
        };
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("GameScreenTranslator/1.0");
    }

    public int CacheCount => _cache.Count;

    public void ClearCache() => _cache.Clear();

    public async Task<TranslationRunInfo> TranslateBlocksAsync(
        IList<TextBlockItem> blocks,
        AppSettings settings,
        IReadOnlyDictionary<string, string>? externalGlossary = null,
        CancellationToken ct = default)
    {
        if (blocks.Count == 0)
            return new TranslationRunInfo { UsedEngineName = GetEngineLabel(settings.Engine) };

        var mergedGlossary = MergeGlossaries(externalGlossary, settings.ParseGlossary());
        var glossarySignature = ComputeGlossarySignature(mergedGlossary);

        var chain = BuildFallbackChain(settings);
        Exception? primaryError = null;
        var primaryType = settings.Engine;

        for (int attempt = 0; attempt < chain.Count; attempt++)
        {
            var currentType = chain[attempt];
            try
            {
                await TranslateWithEngineAsync(blocks, settings, currentType, mergedGlossary, glossarySignature, ct).ConfigureAwait(false);

                var usedFallback = attempt > 0;
                string? notice = null;
                if (usedFallback)
                {
                    var reason = SummarizeErrorReason(primaryType, primaryError);
                    notice = $"{reason} → {GetEngineLabel(currentType)}로 자동 전환";
                }

                return new TranslationRunInfo
                {
                    UsedEngineName = GetEngineLabel(currentType),
                    UsedFallback = usedFallback,
                    FallbackNotice = notice
                };
            }
            catch (Exception ex) when (attempt < chain.Count - 1)
            {
                primaryError ??= ex;
                // 다음 폴백 엔진으로 자동 교체하여 재시도
            }
        }

        throw primaryError ?? new InvalidOperationException("사용 가능한 번역 엔진이 없습니다.");
    }

    private async Task TranslateWithEngineAsync(
        IList<TextBlockItem> blocks,
        AppSettings settings,
        TranslationEngineType engineType,
        Dictionary<string, string> glossary,
        int glossarySignature,
        CancellationToken ct)
    {
        var translator = CreateTranslator(engineType, settings);

        var uncachedIndices = new List<int>();
        var uncachedTexts = new List<string>();
        var placeholderMaps = new List<List<(string Token, string KoreanValue)>>();

        // 긴 용어부터 먼저 치환해야 부분 단어 충돌 방지 (예: "Somber Smithing Stone" -> "Smithing Stone")
        var orderedGlossary = glossary
            .OrderByDescending(kv => kv.Key.Length)
            .ToList();

        bool usePlaceholders = engineType != TranslationEngineType.Gemini && orderedGlossary.Count > 0;

        for (int i = 0; i < blocks.Count; i++)
        {
            var src = blocks[i].SourceText;
            var cacheKey = $"{engineType}|{settings.GeminiModel}|{settings.SourceLanguageTag}|{glossarySignature}|{src}";

            if (_cache.TryGetValue(cacheKey, out var cached))
            {
                blocks[i].TranslatedText = cached;
            }
            else
            {
                uncachedIndices.Add(i);

                if (usePlaceholders)
                {
                    var (masked, map) = MaskGlossaryTerms(src, orderedGlossary);
                    uncachedTexts.Add(masked);
                    placeholderMaps.Add(map);
                }
                else
                {
                    uncachedTexts.Add(src);
                    placeholderMaps.Add(new List<(string, string)>());
                }
            }
        }

        if (uncachedTexts.Count == 0)
            return;

        var translated = await translator.TranslateBatchAsync(
            uncachedTexts,
            settings.SourceLanguageTag,
            "KO",
            glossary,
            ct).ConfigureAwait(false);

        for (int i = 0; i < uncachedIndices.Count; i++)
        {
            var blockIndex = uncachedIndices[i];
            var resultText = i < translated.Count ? translated[i] : blocks[blockIndex].SourceText;

            if (usePlaceholders && placeholderMaps[i].Count > 0)
            {
                resultText = RestoreGlossaryTerms(resultText, placeholderMaps[i]);
            }

            blocks[blockIndex].TranslatedText = resultText;

            var cacheKey = $"{engineType}|{settings.GeminiModel}|{settings.SourceLanguageTag}|{glossarySignature}|{blocks[blockIndex].SourceText}";
            if (_cache.Count > 3000)
                _cache.Clear();
            _cache[cacheKey] = resultText;
        }
    }

    private static Dictionary<string, string> MergeGlossaries(
        IReadOnlyDictionary<string, string>? externalGlossary,
        Dictionary<string, string> manualGlossary)
    {
        var merged = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (externalGlossary is not null)
        {
            foreach (var kv in externalGlossary)
                merged[kv.Key] = kv.Value;
        }

        // 사용자가 직접 입력한 용어가 다운로드 팩보다 우선
        foreach (var kv in manualGlossary)
            merged[kv.Key] = kv.Value;

        return merged;
    }

    private static int ComputeGlossarySignature(Dictionary<string, string> glossary)
    {
        if (glossary.Count == 0)
            return 0;

        var hash = new HashCode();
        foreach (var kv in glossary.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            hash.Add(kv.Key, StringComparer.OrdinalIgnoreCase);
            hash.Add(kv.Value, StringComparer.Ordinal);
        }
        return hash.ToHashCode();
    }

    /// <summary>
    /// 번역 전 게임 고유명사를 번역기가 건드리지 않는 고유 토큰(XTERM0X 등)으로 치환합니다.
    /// </summary>
    private static (string Masked, List<(string Token, string KoreanValue)> Map) MaskGlossaryTerms(
        string text,
        List<KeyValuePair<string, string>> orderedGlossary)
    {
        var masked = text;
        var map = new List<(string Token, string KoreanValue)>();

        foreach (var kv in orderedGlossary)
        {
            var key = kv.Key;
            var isAsciiWord = key.All(c => c <= 127 && (char.IsLetterOrDigit(c) || c == ' ' || c == '\'' || c == '-'));
            var pattern = isAsciiWord
                ? $@"\b{Regex.Escape(key)}\b"
                : Regex.Escape(key);

            if (!Regex.IsMatch(masked, pattern, RegexOptions.IgnoreCase))
                continue;

            var token = $"XTERM{map.Count}X";
            masked = Regex.Replace(masked, pattern, token, RegexOptions.IgnoreCase);
            map.Add((token, kv.Value));
        }

        return (masked, map);
    }

    private static string RestoreGlossaryTerms(string translated, List<(string Token, string KoreanValue)> map)
    {
        var result = translated;
        foreach (var (token, koreanValue) in map)
        {
            result = Regex.Replace(result, Regex.Escape(token), koreanValue, RegexOptions.IgnoreCase);
        }
        return result;
    }

    private static List<TranslationEngineType> BuildFallbackChain(AppSettings settings)
    {
        var chain = new List<TranslationEngineType> { settings.Engine };

        // 보조 유료/키 엔진이 입력되어 있으면 2순위로 시도, 최종 폴백은 항상 무료 Google 번역
        if (settings.Engine == TranslationEngineType.DeepL && !string.IsNullOrWhiteSpace(settings.GeminiApiKey))
            chain.Add(TranslationEngineType.Gemini);
        else if (settings.Engine == TranslationEngineType.Gemini && !string.IsNullOrWhiteSpace(settings.DeepLApiKey))
            chain.Add(TranslationEngineType.DeepL);

        if (!chain.Contains(TranslationEngineType.GoogleFree))
            chain.Add(TranslationEngineType.GoogleFree);

        return chain;
    }

    private ITranslator CreateTranslator(TranslationEngineType engineType, AppSettings settings) => engineType switch
    {
        TranslationEngineType.DeepL => new DeepLTranslator(_httpClient, settings.DeepLApiKey),
        TranslationEngineType.Gemini => new GeminiTranslator(_httpClient, settings.GeminiApiKey, settings.GeminiModel),
        _ => new GoogleTranslator(_httpClient)
    };

    private static string GetEngineLabel(TranslationEngineType type) => type switch
    {
        TranslationEngineType.DeepL => "DeepL",
        TranslationEngineType.Gemini => "Gemini",
        _ => "Google 무료 번역"
    };

    private static string SummarizeErrorReason(TranslationEngineType primary, Exception? ex)
    {
        var name = GetEngineLabel(primary);
        var msg = ex?.Message ?? string.Empty;

        if (msg.Contains("API 키가 입력되지 않았습니다", StringComparison.OrdinalIgnoreCase))
            return $"{name} 키 미입력";
        if (msg.Contains("456", StringComparison.OrdinalIgnoreCase) || msg.Contains("quota", StringComparison.OrdinalIgnoreCase))
            return $"{name} 한도 초과";
        if (msg.Contains("429", StringComparison.OrdinalIgnoreCase))
            return $"{name} 요청 제한";
        if (msg.Contains("401", StringComparison.OrdinalIgnoreCase) || msg.Contains("403", StringComparison.OrdinalIgnoreCase))
            return $"{name} 인증 오류";

        return $"{name} 일시 오류";
    }

    private static string ApplyGlossaryFallback(string text, Dictionary<string, string> glossary)
    {
        var updated = text;
        foreach (var kv in glossary)
        {
            updated = Regex.Replace(
                updated,
                Regex.Escape(kv.Key),
                kv.Value,
                RegexOptions.IgnoreCase);
        }

        return updated;
    }
}
