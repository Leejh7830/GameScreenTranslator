using System.Text;
using System.Text.Json;

namespace GameScreenTranslator.Services.Translation;

/// <summary>
/// API 키 없이 즉시 테스트·사용 가능한 무료 Google 번역 엔진.
/// </summary>
public sealed class GoogleTranslator : ITranslator
{
    private readonly HttpClient _httpClient;
    private const string Separator = "\n<<<GST_SEP>>>\n";

    public string Name => "Google (무료)";

    public GoogleTranslator(HttpClient httpClient)
    {
        _httpClient = httpClient;
    }

    public async Task<IReadOnlyList<string>> TranslateBatchAsync(
        IReadOnlyList<string> texts,
        string sourceLangTag,
        string targetLang,
        IReadOnlyDictionary<string, string>? glossary,
        CancellationToken ct = default)
    {
        if (texts.Count == 0)
            return Array.Empty<string>();

        var sl = string.IsNullOrWhiteSpace(sourceLangTag)
            ? "auto"
            : sourceLangTag.Split('-', '_')[0].ToLowerInvariant();
        var tl = targetLang.ToLowerInvariant();

        // 1차: 구분자로 묶어서 1~2회 배치 호출 (속도 최적화)
        var results = new string[texts.Count];
        var chunks = BuildChunks(texts, maxChars: 2400);

        foreach (var (startIndex, items) in chunks)
        {
            if (items.Count == 1)
            {
                results[startIndex] = await TranslateSingleAsync(items[0], sl, tl, ct).ConfigureAwait(false);
                continue;
            }

            var combined = string.Join(Separator, items);
            var translatedCombined = await TranslateSingleAsync(combined, sl, tl, ct).ConfigureAwait(false);
            var parts = translatedCombined.Split(
                new[] { "<<<GST_SEP>>>", "<<< GST_SEP >>>" },
                StringSplitOptions.None);

            if (parts.Length == items.Count)
            {
                for (int i = 0; i < items.Count; i++)
                    results[startIndex + i] = parts[i].Trim();
            }
            else
            {
                // 구분자가 변형된 경우 안전하게 개별 병렬 번역으로 폴백
                var tasks = items.Select(item => TranslateSingleAsync(item, sl, tl, ct)).ToArray();
                var singles = await Task.WhenAll(tasks).ConfigureAwait(false);
                for (int i = 0; i < singles.Length; i++)
                    results[startIndex + i] = singles[i];
            }
        }

        return results;
    }

    private async Task<string> TranslateSingleAsync(string text, string sl, string tl, CancellationToken ct)
    {
        var url = $"https://translate.googleapis.com/translate_a/single?client=gtx&sl={Uri.EscapeDataString(sl)}&tl={Uri.EscapeDataString(tl)}&dt=t&q={Uri.EscapeDataString(text)}";

        using var resp = await _httpClient.GetAsync(url, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();

        var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);

        var sb = new StringBuilder();
        var sentences = doc.RootElement[0];
        foreach (var sentence in sentences.EnumerateArray())
        {
            if (sentence.GetArrayLength() > 0 && sentence[0].ValueKind == JsonValueKind.String)
                sb.Append(sentence[0].GetString());
        }

        return sb.ToString().Trim();
    }

    private static List<(int StartIndex, List<string> Items)> BuildChunks(IReadOnlyList<string> texts, int maxChars)
    {
        var chunks = new List<(int, List<string>)>();
        var current = new List<string>();
        int startIndex = 0;
        int currentLen = 0;

        for (int i = 0; i < texts.Count; i++)
        {
            var len = texts[i].Length + Separator.Length;
            if (current.Count > 0 && currentLen + len > maxChars)
            {
                chunks.Add((startIndex, current));
                current = new List<string>();
                startIndex = i;
                currentLen = 0;
            }

            current.Add(texts[i]);
            currentLen += len;
        }

        if (current.Count > 0)
            chunks.Add((startIndex, current));

        return chunks;
    }
}
