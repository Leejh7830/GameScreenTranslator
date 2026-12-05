namespace GameScreenTranslator.Models;

public enum TranslationEngineType
{
    GoogleFree = 0,
    DeepL = 1,
    Gemini = 2
}

public enum CaptureModeType
{
    FullScreen = 0,
    RegionDrag = 1
}

public enum OcrEngineType
{
    RapidOcr = 0,   // 로컬 ONNX PP-OCRv5 (영어/라틴 도트·게임폰트 최강)
    WindowsOcr = 1  // Windows 내장 OCR (일본어/중국어 포함 다국어)
}

public sealed class AppSettings
{
    public TranslationEngineType Engine { get; set; } = TranslationEngineType.GoogleFree;
    public CaptureModeType CaptureMode { get; set; } = CaptureModeType.FullScreen;
    public OcrEngineType OcrEngine { get; set; } = OcrEngineType.RapidOcr;
    public string DeepLApiKey { get; set; } = string.Empty;
    public string GeminiApiKey { get; set; } = string.Empty;
    public string GeminiModel { get; set; } = "gemini-2.5-flash";
    public string SourceLanguageTag { get; set; } = "en-US";
    public int OverlayBackgroundAlpha { get; set; } = 255; // 255 = 완전 불투명(원문 겹침 방지)
    public bool AutoMatchColors { get; set; } = true; // 원본 배경색/글자색 자동 매칭
    public bool AutoHideTopBanner { get; set; } = true; // 상단 안내 배너 2.5초 후 자동 숨김
    public bool EnableOcrBoost { get; set; } = true; // OCR 2배 확대 + 대비 강화 전처리
    public string OverlayFontFamily { get; set; } = "Malgun Gothic";
    public float FontScale { get; set; } = 1.0f;
    public int AutoHideSeconds { get; set; } = 0; // 0 = 수동 숨기기 (Alt+T 토글)
    public string GlossaryRepo { get; set; } = "Leejh7830/GameScreenTranslator";
    public string SelectedGlossaryFile { get; set; } = string.Empty; // 빈 문자열 = 사용 안 함
    public string GlossaryText { get; set; } = string.Empty; // 한 줄에 "원문=번역" 형식

    public Dictionary<string, string> ParseGlossary()
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(GlossaryText))
            return dict;

        foreach (var rawLine in GlossaryText.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (line.StartsWith('#') || !line.Contains('='))
                continue;

            var idx = line.IndexOf('=');
            var key = line[..idx].Trim();
            var value = line[(idx + 1)..].Trim();
            if (key.Length > 0 && value.Length > 0)
                dict[key] = value;
        }

        return dict;
    }
}
