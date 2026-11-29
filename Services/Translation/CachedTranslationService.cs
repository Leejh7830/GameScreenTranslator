using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using GameScreenTranslator.Models;

namespace GameScreenTranslator.Services.Translation;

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

    public async Task TranslateBlocksAsync(
        IList<TextBlockItem> blocks,
        AppSettings settings,
        CancellationToken ct = default)
    {
        if (blocks.Count == 0)
            return;

        var glossary = settings.ParseGlossary();
        var translator = CreateTranslator(settings);
        var glossaryHash = settings.GlossaryText.GetHashCode();

        var uncachedIndices = new List<int>();
        var uncachedTexts = new List<string>();

        for (int i = 0; i < blocks.Count; i++)
        {
            var src = blocks[i].SourceText;
            var cacheKey = $"{settings.Engine}|{settings.GeminiModel}|{settings.SourceLanguageTag}|{glossaryHash}|{src}";

            if (_cache.TryGetValue(cacheKey, out var cached))
            {
                blocks[i].TranslatedText = cached;
            }
            else
            {
                uncachedIndices.Add(i);
                // DeepL/Google은 용어집 원문을 간단히 사전 치환할 수 있도록 전처리 가능하지만,
                // Gemini는 프롬프트에 직접 전달하므로 원문 유지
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

            // 비-LLM 엔진에도 용어집 후처리 보정 적용 (원문이 그대로 남아있는 고유명사 치환)
            if (settings.Engine != TranslationEngineType.Gemini && glossary.Count > 0)
            {
                resultText = ApplyGlossaryFallback(resultText, glossary);
            }

            blocks[blockIndex].TranslatedText = resultText;

            var cacheKey = $"{settings.Engine}|{settings.GeminiModel}|{settings.SourceLanguageTag}|{glossaryHash}|{blocks[blockIndex].SourceText}";
            if (_cache.Count > 3000)
                _cache.Clear();
            _cache[cacheKey] = resultText;
        }
    }

    private ITranslator CreateTranslator(AppSettings settings) => settings.Engine switch
    {
        TranslationEngineType.DeepL => new DeepLTranslator(_httpClient, settings.DeepLApiKey),
        TranslationEngineType.Gemini => new GeminiTranslator(_httpClient, settings.GeminiApiKey, settings.GeminiModel),
        _ => new GoogleTranslator(_httpClient)
    };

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
