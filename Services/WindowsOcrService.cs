using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text;
using GameScreenTranslator.Models;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace GameScreenTranslator.Services;

public sealed record OcrLanguageOption(string LanguageTag, string DisplayName)
{
    public override string ToString() => $"{DisplayName} ({LanguageTag})";
}

public sealed class WindowsOcrService
{
    public static IReadOnlyList<OcrLanguageOption> GetAvailableLanguages()
    {
        return OcrEngine.AvailableRecognizerLanguages
            .Select(lang => new OcrLanguageOption(lang.LanguageTag, lang.DisplayName))
            .ToList();
    }

    public async Task<List<TextBlockItem>> RecognizeBlocksAsync(
        Bitmap screenshot,
        string languageTag,
        bool enableOcrBoost = true)
    {
        var engine = CreateEngine(languageTag);
        if (engine is null)
            throw new InvalidOperationException(
                $"Windows OCR 언어({languageTag})를 초기화할 수 없습니다. Windows 설정 > 시간 및 언어에서 해당 언어 팩을 설치해 주세요.");

        float scale = 1.0f;
        Bitmap? boostedBitmap = null;

        try
        {
            Bitmap ocrInput = screenshot;
            if (enableOcrBoost)
            {
                (boostedBitmap, scale) = CreateBoostedBitmap(screenshot);
                ocrInput = boostedBitmap;
            }

            using var softwareBitmap = await ConvertToSoftwareBitmapAsync(ocrInput).ConfigureAwait(false);
            var ocrResult = await engine.RecognizeAsync(softwareBitmap);

            var rawLines = ExtractLines(ocrResult, scale);
            var isCjk = languageTag.StartsWith("ja", StringComparison.OrdinalIgnoreCase)
                        || languageTag.StartsWith("zh", StringComparison.OrdinalIgnoreCase);

            return ClusterLinesIntoBlocks(rawLines, isCjk);
        }
        finally
        {
            boostedBitmap?.Dispose();
        }
    }

    /// <summary>
    /// 작은 게임 폰트 인식률을 높이기 위해 최대 3840px 상한 내에서 최대 2배 확대 + 대비(Contrast) 강화를 적용합니다.
    /// </summary>
    private static (Bitmap Boosted, float Scale) CreateBoostedBitmap(Bitmap source)
    {
        const float maxDimension = 3840f;
        var longest = Math.Max(source.Width, source.Height);
        var scale = Math.Min(2.0f, maxDimension / Math.Max(1, longest));
        if (scale < 1.15f)
            scale = 1.0f;

        var newW = Math.Max(1, (int)Math.Round(source.Width * scale));
        var newH = Math.Max(1, (int)Math.Round(source.Height * scale));

        var dst = new Bitmap(newW, newH, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(dst);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.SmoothingMode = SmoothingMode.HighQuality;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        // 은은한 대비 강화 (1.22x)로 어두운 게임 배경 위 얇은 글씨 획을 또렷하게 보정
        const float contrast = 1.22f;
        const float t = (1.0f - contrast) * 0.5f;
        var colorMatrix = new ColorMatrix(new[]
        {
            new[] { contrast, 0f, 0f, 0f, 0f },
            new[] { 0f, contrast, 0f, 0f, 0f },
            new[] { 0f, 0f, contrast, 0f, 0f },
            new[] { 0f, 0f, 0f, 1f, 0f },
            new[] { t, t, t, 0f, 1f }
        });

        using var attrs = new ImageAttributes();
        attrs.SetColorMatrix(colorMatrix);

        g.DrawImage(
            source,
            new Rectangle(0, 0, newW, newH),
            0, 0, source.Width, source.Height,
            GraphicsUnit.Pixel,
            attrs);

        return (dst, scale);
    }

    private static OcrEngine? CreateEngine(string languageTag)
    {
        if (!string.IsNullOrWhiteSpace(languageTag))
        {
            try
            {
                var lang = new Language(languageTag);
                if (OcrEngine.IsLanguageSupported(lang))
                    return OcrEngine.TryCreateFromLanguage(lang);
            }
            catch
            {
                // fallback below
            }
        }

        // 영어가 설치되어 있으면 영어 우선, 아니면 사용자 프로필 언어 사용
        var enLang = OcrEngine.AvailableRecognizerLanguages
            .FirstOrDefault(l => l.LanguageTag.StartsWith("en", StringComparison.OrdinalIgnoreCase));
        if (enLang is not null)
            return OcrEngine.TryCreateFromLanguage(enLang);

        return OcrEngine.TryCreateFromUserProfileLanguages();
    }

    private static async Task<SoftwareBitmap> ConvertToSoftwareBitmapAsync(Bitmap bitmap)
    {
        using var ms = new MemoryStream();
        bitmap.Save(ms, ImageFormat.Bmp);
        ms.Position = 0;

        var decoder = await BitmapDecoder.CreateAsync(ms.AsRandomAccessStream());
        return await decoder.GetSoftwareBitmapAsync(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Premultiplied);
    }

    private sealed class RawOcrLine
    {
        public Rectangle Bounds { get; init; }
        public string Text { get; init; } = string.Empty;
        public float LineHeight { get; init; }
    }

    private static List<RawOcrLine> ExtractLines(OcrResult result, float scale)
    {
        var list = new List<RawOcrLine>();
        var invScale = 1.0 / Math.Max(0.1f, scale);

        foreach (var line in result.Lines)
        {
            if (line.Words.Count == 0)
                continue;

            var text = line.Text.Trim();
            if (!ShouldTranslateText(text))
                continue;

            double minX = double.MaxValue, minY = double.MaxValue;
            double maxX = double.MinValue, maxY = double.MinValue;

            foreach (var word in line.Words)
            {
                var r = word.BoundingRect;
                if (r.X < minX) minX = r.X;
                if (r.Y < minY) minY = r.Y;
                if (r.X + r.Width > maxX) maxX = r.X + r.Width;
                if (r.Y + r.Height > maxY) maxY = r.Y + r.Height;
            }

            // 업스케일된 좌표를 원래 모니터 좌표계로 정확히 역변환
            var origX = (int)Math.Floor(minX * invScale);
            var origY = (int)Math.Floor(minY * invScale);
            var origW = Math.Max(1, (int)Math.Ceiling((maxX - minX) * invScale));
            var origH = Math.Max(1, (int)Math.Ceiling((maxY - minY) * invScale));

            // 너무 작아 노이즈일 가능성이 높은 영역은 제외
            if (origH < 8 || origW < 8)
                continue;

            list.Add(new RawOcrLine
            {
                Bounds = new Rectangle(origX, origY, origW, origH),
                Text = text,
                LineHeight = origH
            });
        }

        return list;
    }

    private static bool ShouldTranslateText(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length < 2)
            return false;

        int nonHangulLetters = 0;
        int hangulCount = 0;

        foreach (var c in text)
        {
            if (c >= '\uAC00' && c <= '\uD7A3')
                hangulCount++;
            else if (char.IsLetter(c))
                nonHangulLetters++;
        }

        // 번역 대상 외국어 문자가 하나도 없거나(숫자/기호만), 이미 한글 위주인 경우 제외
        if (nonHangulLetters == 0)
            return false;

        if (hangulCount > 0 && hangulCount >= nonHangulLetters)
            return false;

        return true;
    }

    /// <summary>
    /// 같은 문단/대화창에 속한 인접 줄들을 하나의 블록으로 병합해 번역 품질과 가독성을 높입니다.
    /// </summary>
    private static List<TextBlockItem> ClusterLinesIntoBlocks(List<RawOcrLine> lines, bool isCjk)
    {
        if (lines.Count == 0)
            return new List<TextBlockItem>();

        var sorted = lines
            .OrderBy(l => l.Bounds.Top)
            .ThenBy(l => l.Bounds.Left)
            .ToList();

        var clusters = new List<List<RawOcrLine>>();

        foreach (var line in sorted)
        {
            List<RawOcrLine>? bestCluster = null;
            double bestScore = double.MaxValue;

            foreach (var cluster in clusters)
            {
                var last = cluster[^1];
                var avgHeight = cluster.Average(c => c.LineHeight);

                // 폰트 크기 차이가 너무 크면 다른 UI 요소로 간주
                var heightRatio = Math.Max(line.LineHeight, avgHeight) / Math.Max(1f, Math.Min(line.LineHeight, avgHeight));
                if (heightRatio > 1.65)
                    continue;

                if (IsShortUiLabel(last.Text) || IsShortUiLabel(line.Text))
                    continue;

                var verticalGap = line.Bounds.Top - last.Bounds.Bottom;
                if (verticalGap < -avgHeight * 0.35 || verticalGap > avgHeight * 0.85)
                    continue;

                // 가로 겹침 또는 좌측/중앙 정렬 근접도 확인
                var clusterLeft = cluster.Min(c => c.Bounds.Left);
                var clusterRight = cluster.Max(c => c.Bounds.Right);
                var overlap = Math.Min(clusterRight, line.Bounds.Right) - Math.Max(clusterLeft, line.Bounds.Left);

                var leftDiff = Math.Abs(clusterLeft - line.Bounds.Left);
                var centerDiff = Math.Abs(((clusterLeft + clusterRight) / 2.0) - ((line.Bounds.Left + line.Bounds.Right) / 2.0));

                bool horizontallyAligned = overlap > 0
                    || leftDiff <= avgHeight * 2.5
                    || centerDiff <= avgHeight * 2.5;

                if (!horizontallyAligned)
                    continue;

                var score = Math.Abs(verticalGap) + Math.Min(leftDiff, centerDiff) * 0.25;
                if (score < bestScore)
                {
                    bestScore = score;
                    bestCluster = cluster;
                }
            }

            if (bestCluster is not null)
                bestCluster.Add(line);
            else
                clusters.Add(new List<RawOcrLine> { line });
        }

        var result = new List<TextBlockItem>(clusters.Count);
        foreach (var cluster in clusters)
        {
            var minX = cluster.Min(c => c.Bounds.Left);
            var minY = cluster.Min(c => c.Bounds.Top);
            var maxX = cluster.Max(c => c.Bounds.Right);
            var maxY = cluster.Max(c => c.Bounds.Bottom);

            var sb = new StringBuilder();
            for (int i = 0; i < cluster.Count; i++)
            {
                if (i > 0 && !isCjk)
                    sb.Append(' ');
                sb.Append(cluster[i].Text);
            }

            result.Add(new TextBlockItem
            {
                Bounds = new Rectangle(minX, minY, maxX - minX, maxY - minY),
                SourceText = sb.ToString().Trim(),
                EstimatedFontHeight = (float)cluster.Average(c => c.LineHeight)
            });
        }

        return result;
    }

    private static bool IsShortUiLabel(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return true;

        var trimmed = text.Trim();
        var words = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        bool hasSentencePunctuation = trimmed.EndsWith('.') || trimmed.EndsWith('!') || trimmed.EndsWith('?') || trimmed.Contains(',');
        return words.Length <= 2 && trimmed.Length <= 18 && !hasSentencePunctuation;
    }
}
