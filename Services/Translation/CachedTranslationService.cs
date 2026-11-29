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
        CancellationToken ct = default)
    {
        if (blocks.Count == 0)
            return new TranslationRunInfo { UsedEngineName = GetEngineLabel(settings.Engine) };

        var chain = BuildFallbackChain(settings);
        Exception? primaryError = null;
        var primaryType = settings.Engine;

        for (int attempt = 0; attempt < chain.Count; attempt++)
        {
            var currentType = chain[attempt];
            try
            {
                await TranslateWithEngineAsync(blocks, settings, currentType, ct).ConfigureAwait(false);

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
        CancellationToken ct)
    {
        var glossary = settings.ParseGlossary();
        var translator = CreateTranslator(engineType, settings);
        var glossaryHash = settings.GlossaryText.GetHashCode();

        var uncachedIndices = new List<int>();
        var uncachedTexts = new List<string>();

        for (int i = 0; i < blocks.Count; i++)
        {
            var src = blocks[i].SourceText;
            var cacheKey = $"{engineType}|{settings.GeminiModel}|{settings.SourceLanguageTag}|{glossaryHash}|{src}";

            if (_cache.TryGetValue(cacheKey, out var cached))
            {
                blocks[i].TranslatedText = cached;
            }
            else
            {
                uncachedIndices.Add(i);
                uncachedTexts.Add(src);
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

            if (engineType != TranslationEngineType.Gemini && glossary.Count > 0)
            {
                resultText = ApplyGlossaryFallback(resultText, glossary);
            }

            blocks[blockIndex].TranslatedText = resultText;

            var cacheKey = $"{engineType}|{settings.GeminiModel}|{settings.SourceLanguageTag}|{glossaryHash}|{blocks[blockIndex].SourceText}";
            if (_cache.Count > 3000)
                _cache.Clear();
            _cache[cacheKey] = resultText;
        }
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
