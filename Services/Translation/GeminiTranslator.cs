using System.Text;
using System.Text.Json;

namespace GameScreenTranslator.Services.Translation;

public sealed class GeminiTranslator : ITranslator
{
    private readonly HttpClient _httpClient;
    private readonly string _apiKey;
    private readonly string _model;

    public string Name => $"Gemini ({_model})";

    public GeminiTranslator(HttpClient httpClient, string apiKey, string model = "gemini-2.5-flash")
    {
        _httpClient = httpClient;
        _apiKey = apiKey.Trim();
        _model = string.IsNullOrWhiteSpace(model) ? "gemini-2.5-flash" : model.Trim();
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

        if (string.IsNullOrWhiteSpace(_apiKey))
            throw new InvalidOperationException("Gemini API 키가 입력되지 않았습니다. 설정에서 API 키를 입력해 주세요.");

        var glossaryBlock = BuildGlossaryPrompt(glossary);
        var inputJson = JsonSerializer.Serialize(texts);

        var prompt =
            "You are an expert video game translator. Translate each string in the input JSON array into natural, idiomatic Korean suitable for PC/Steam games (UI labels, tooltips, dialogues).\n" +
            "Rules:\n" +
            "1. Keep UI labels concise so they fit neatly on screen.\n" +
            "2. Fix obvious minor OCR typos in context.\n" +
            "3. Preserve numbers, hotkeys, and game symbols.\n" +
            "4. Return ONLY a JSON array of strings with the EXACT SAME LENGTH and order as the input array.\n" +
            glossaryBlock +
            "\nInput JSON array:\n" + inputJson;

        var requestBody = new
        {
            contents = new[]
            {
                new
                {
                    parts = new[] { new { text = prompt } }
                }
            },
            generationConfig = new
            {
                temperature = 0.2,
                responseMimeType = "application/json"
            }
        };

        var url = $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(_model)}:generateContent?key={Uri.EscapeDataString(_apiKey)}";

        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(JsonSerializer.Serialize(requestBody), Encoding.UTF8, "application/json")
        };

        using var resp = await _httpClient.SendAsync(req, ct).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"Gemini API 오류 ({(int)resp.StatusCode}): {body}");

        using var doc = JsonDocument.Parse(body);
        var rawText = doc.RootElement
            .GetProperty("candidates")[0]
            .GetProperty("content")
            .GetProperty("parts")[0]
            .GetProperty("text")
            .GetString() ?? "[]";

        var translated = JsonSerializer.Deserialize<List<string>>(rawText)
            ?? throw new InvalidOperationException("Gemini 응답을 JSON 배열로 파싱하지 못했습니다.");

        // 길이가 다를 경우 안전하게 보정
        while (translated.Count < texts.Count)
            translated.Add(texts[translated.Count]);

        return translated.Take(texts.Count).ToList();
    }

    private static string BuildGlossaryPrompt(IReadOnlyDictionary<string, string>? glossary)
    {
        if (glossary is null || glossary.Count == 0)
            return string.Empty;

        var sb = new StringBuilder();
        sb.AppendLine("\nGlossary (strictly follow these term translations):");
        foreach (var kv in glossary)
        {
            sb.AppendLine($"- {kv.Key} => {kv.Value}");
        }

        return sb.ToString();
    }
}
