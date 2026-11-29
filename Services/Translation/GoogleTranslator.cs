using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GameScreenTranslator.Services.Translation;

/// <summary>
/// API 키 없이 즉시 사용 가능한 무료 Google 번역 엔진.
/// 화면 전체 텍스트를 번호 태그([0], [1], ...)로 묶어 단 1~2회의 POST 요청으로 처리해
/// 429(Too Many Requests) 차단을 방지합니다.
/// </summary>
public sealed class GoogleTranslator : ITranslator
{
    private readonly HttpClient _httpClient;

    // "[0] 번역문" 또는 "[ 0 ] 번역문" 형태를 안전하게 매칭
    private static readonly Regex IndexedLineRegex = new(
        @"(?:^|\n)\[\s*(\d+)\s*\]\s*",
        RegexOptions.Compiled);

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

        var results = new string[texts.Count];
        var chunks = BuildChunks(texts, maxChars: 3200);

        for (int c = 0; c < chunks.Count; c++)
        {
            if (c > 0)
                await Task.Delay(250, ct).ConfigureAwait(false);

            var (startIndex, items) = chunks[c];

            if (items.Count == 1)
            {
                results[startIndex] = await TranslatePostAsync(items[0], sl, tl, ct).ConfigureAwait(false);
                continue;
            }

            // 각 항목 내부의 줄바꿈은 공백으로 정규화한 뒤 "[i] 원문" 형식으로 묶어 1회 POST 전송
            var sb = new StringBuilder();
            for (int i = 0; i < items.Count; i++)
            {
                if (i > 0) sb.Append('\n');
                var singleLine = items[i].Replace('\r', ' ').Replace('\n', ' ').Trim();
                sb.Append('[').Append(i).Append("] ").Append(singleLine);
            }

            var translatedBlob = await TranslatePostAsync(sb.ToString(), sl, tl, ct).ConfigureAwait(false);
            var parsed = ParseIndexedResponse(translatedBlob, items);

            for (int i = 0; i < items.Count; i++)
            {
                results[startIndex + i] = parsed[i];
            }
        }

        return results;
    }

    private async Task<string> TranslatePostAsync(string text, string sl, string tl, CancellationToken ct)
    {
        using var content = new FormUrlEncodedContent(new[]
        {
            new KeyValuePair<string, string>("client", "gtx"),
            new KeyValuePair<string, string>("sl", sl),
            new KeyValuePair<string, string>("tl", tl),
            new KeyValuePair<string, string>("dt", "t"),
            new KeyValuePair<string, string>("q", text)
        });

        using var resp = await _httpClient.PostAsync(
            "https://translate.googleapis.com/translate_a/single",
            content,
            ct).ConfigureAwait(false);

        if ((int)resp.StatusCode == 429)
            throw new InvalidOperationException("Google 무료 번역이 일시적으로 요청 제한(429) 상태입니다. 30초 정도 후 다시 시도하거나 DeepL/Gemini API 키를 입력해 주세요.");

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

    private static string[] ParseIndexedResponse(string blob, List<string> originalItems)
    {
        var output = new string[originalItems.Count];
        var matches = IndexedLineRegex.Matches(blob);

        if (matches.Count > 0)
        {
            for (int m = 0; m < matches.Count; m++)
            {
                if (!int.TryParse(matches[m].Groups[1].Value, out var idx))
                    continue;
                if (idx < 0 || idx >= output.Length)
                    continue;

                var start = matches[m].Index + matches[m].Length;
                var end = (m + 1 < matches.Count) ? matches[m + 1].Index : blob.Length;
                if (end > start)
                    output[idx] = blob[start..end].Trim();
            }
        }

        // 누락된 항목이 있으면 줄 순서 기반 보정 (절대 추가 병렬 HTTP 요청을 날리지 않음)
        var lines = blob.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < output.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(output[i]))
            {
                if (i < lines.Length)
                    output[i] = Regex.Replace(lines[i], @"^\[\s*\d+\s*\]\s*", string.Empty).Trim();
                else
                    output[i] = originalItems[i];
            }
        }

        return output;
    }

    private static List<(int StartIndex, List<string> Items)> BuildChunks(IReadOnlyList<string> texts, int maxChars)
    {
        var chunks = new List<(int, List<string>)>();
        var current = new List<string>();
        int startIndex = 0;
        int currentLen = 0;

        for (int i = 0; i < texts.Count; i++)
        {
            var len = texts[i].Length + 8;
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
