using System.Text.Json;

namespace GameScreenTranslator.Services;

public sealed class GlossaryPack
{
    public string FileName { get; init; } = string.Empty; // 빈 문자열 = 사용 안 함
    public string DisplayName { get; init; } = "(사용 안 함 — 기본 번역)";
    public Dictionary<string, string> Terms { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    public bool IsNone => string.IsNullOrEmpty(FileName);

    public override string ToString() => IsNone
        ? DisplayName
        : $"{DisplayName} ({Terms.Count}개)";
}

/// <summary>
/// GitHub 저장소의 glossaries/ 폴더에서 게임별 용어집 JSON을 원클릭 다운로드하고 로컬에서 관리합니다.
/// 표준 형식({"gameName": "...", "glossary": {...}})과 단순 형식({"원문": "번역"})을 모두 지원합니다.
/// </summary>
public sealed class GlossaryPackService
{
    private readonly HttpClient _httpClient;

    public static string LocalDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "GameScreenTranslator",
        "glossaries");

    public GlossaryPackService()
    {
        _httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("GameScreenTranslator/1.0");
        _httpClient.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
    }

    public async Task<int> DownloadFromGitHubAsync(string ownerRepo, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(ownerRepo) || !ownerRepo.Contains('/'))
            throw new InvalidOperationException("GitHub 저장소 형식은 '계정/저장소'여야 합니다.");

        Directory.CreateDirectory(LocalDirectory);

        var apiUrl = $"https://api.github.com/repos/{ownerRepo.Trim()}/contents/glossaries";
        using var resp = await _httpClient.GetAsync(apiUrl, ct).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        if ((int)resp.StatusCode == 404)
            throw new InvalidOperationException($"GitHub 저장소({ownerRepo})에 glossaries 폴더가 없습니다.");

        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"GitHub 목록 조회 실패 ({(int)resp.StatusCode})");

        using var doc = JsonDocument.Parse(body);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
            return 0;

        int downloaded = 0;
        foreach (var entry in doc.RootElement.EnumerateArray())
        {
            var type = entry.TryGetProperty("type", out var t) ? t.GetString() : null;
            var name = entry.TryGetProperty("name", out var n) ? n.GetString() : null;
            var downloadUrl = entry.TryGetProperty("download_url", out var d) ? d.GetString() : null;

            if (!string.Equals(type, "file", StringComparison.OrdinalIgnoreCase))
                continue;
            if (string.IsNullOrWhiteSpace(name) || !name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                continue;
            if (string.IsNullOrWhiteSpace(downloadUrl))
                continue;

            var json = await _httpClient.GetStringAsync(downloadUrl, ct).ConfigureAwait(false);
            var localPath = Path.Combine(LocalDirectory, Path.GetFileName(name));
            await File.WriteAllTextAsync(localPath, json, ct).ConfigureAwait(false);
            downloaded++;
        }

        return downloaded;
    }

    public List<GlossaryPack> LoadLocalPacks()
    {
        var list = new List<GlossaryPack> { new GlossaryPack() }; // 첫 항목: 사용 안 함

        if (!Directory.Exists(LocalDirectory))
            return list;

        var files = Directory.GetFiles(LocalDirectory, "*.json")
            .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase);

        foreach (var path in files)
        {
            var pack = TryParsePack(path);
            if (pack is not null && pack.Terms.Count > 0)
                list.Add(pack);
        }

        return list;
    }

    public Dictionary<string, string> LoadTermsForFile(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        var path = Path.Combine(LocalDirectory, Path.GetFileName(fileName));
        if (!File.Exists(path))
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        return TryParsePack(path)?.Terms
               ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    public static GlossaryPack? TryParsePack(string filePath)
    {
        try
        {
            var json = File.ReadAllText(filePath);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return null;

            var fileName = Path.GetFileName(filePath);
            var defaultName = Path.GetFileNameWithoutExtension(filePath);
            var displayName = defaultName;
            var terms = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            // 1) 표준 형식: { "gameName": "...", "glossary": { "Key": "Val" } }
            if (doc.RootElement.TryGetProperty("glossary", out var glossaryEl)
                && glossaryEl.ValueKind == JsonValueKind.Object)
            {
                if (doc.RootElement.TryGetProperty("gameName", out var gnEl)
                    && gnEl.ValueKind == JsonValueKind.String
                    && !string.IsNullOrWhiteSpace(gnEl.GetString()))
                {
                    displayName = gnEl.GetString()!.Trim();
                }

                ReadStringMap(glossaryEl, terms);
            }
            else
            {
                // 2) 단순 딕셔너리 형식: { "Site of Grace": "축복", ... }
                ReadStringMap(doc.RootElement, terms);
            }

            return new GlossaryPack
            {
                FileName = fileName,
                DisplayName = displayName,
                Terms = terms
            };
        }
        catch
        {
            return null;
        }
    }

    private static void ReadStringMap(JsonElement obj, Dictionary<string, string> target)
    {
        foreach (var prop in obj.EnumerateObject())
        {
            if (prop.Value.ValueKind != JsonValueKind.String)
                continue;

            var k = prop.Name.Trim();
            var v = prop.Value.GetString()?.Trim() ?? string.Empty;
            if (k.Length > 0 && v.Length > 0)
                target[k] = v;
        }
    }
}
