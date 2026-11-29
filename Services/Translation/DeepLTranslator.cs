using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace GameScreenTranslator.Services.Translation;

public sealed class DeepLTranslator : ITranslator
{
    private readonly HttpClient _httpClient;
    private readonly string _apiKey;

    public string Name => "DeepL";

    public DeepLTranslator(HttpClient httpClient, string apiKey)
    {
        _httpClient = httpClient;
        _apiKey = apiKey.Trim();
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
            throw new InvalidOperationException("DeepL API 키가 입력되지 않았습니다. 설정에서 API 키를 입력해 주세요.");

        // DeepL Free 키는 ":fx"로 끝남
        var endpoint = _apiKey.EndsWith(":fx", StringComparison.OrdinalIgnoreCase)
            ? "https://api-free.deepl.com/v2/translate"
            : "https://api.deepl.com/v2/translate";

        var payload = new Dictionary<string, object>
        {
            ["text"] = texts,
            ["target_lang"] = targetLang.ToUpperInvariant()
        };

        var sourceCode = MapToDeepLSourceLang(sourceLangTag);
        if (!string.IsNullOrEmpty(sourceCode))
            payload["source_lang"] = sourceCode;

        using var req = new HttpRequestMessage(HttpMethod.Post, endpoint);
        req.Headers.Authorization = new AuthenticationHeaderValue("DeepL-Auth-Key", _apiKey);
        req.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

        using var resp = await _httpClient.SendAsync(req, ct).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"DeepL 오류 ({(int)resp.StatusCode}): {body}");

        using var doc = JsonDocument.Parse(body);
        var translations = doc.RootElement.GetProperty("translations");
        var results = new List<string>(texts.Count);

        foreach (var item in translations.EnumerateArray())
        {
            results.Add(item.GetProperty("text").GetString() ?? string.Empty);
        }

        return results;
    }

    private static string? MapToDeepLSourceLang(string langTag)
    {
        if (string.IsNullOrWhiteSpace(langTag))
            return null;

        var prefix = langTag.Split('-', '_')[0].ToUpperInvariant();
        return prefix switch
        {
            "EN" or "JA" or "ZH" or "DE" or "FR" or "ES" or "IT" or "PT" or "RU" or "PL" or "NL" => prefix,
            _ => null
        };
    }
}
