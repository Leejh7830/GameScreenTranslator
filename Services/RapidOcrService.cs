using System.Drawing;
using System.Drawing.Imaging;
using System.Text;
using GameScreenTranslator.Models;
using RapidOcrNet;
using SkiaSharp;

namespace GameScreenTranslator.Services;

/// <summary>
/// PaddleOCR PP-OCRv5 ONNX 모델 기반 로컬 무료 OCR 서비스.
/// Windows 기본 OCR이 약한 도트/픽셀 폰트 및 게임 UI 폰트에서 훨씬 높은 인식률을 제공합니다.
/// (기본 내장 모델은 영어/라틴 문자용이며, 일본어/중국어는 Windows OCR로 자동 위임됩니다.)
/// </summary>
public sealed class RapidOcrService : IDisposable
{
    private readonly SemaphoreSlim _lock = new(1, 1);
    private RapidOcr? _engine;
    private bool _disposed;

    public static bool SupportsLanguage(string languageTag)
    {
        if (string.IsNullOrWhiteSpace(languageTag))
            return true;

        var prefix = languageTag.Split('-', '_')[0].ToLowerInvariant();
        // 내장 PP-OCRv5 Latin 모델은 영어 및 유럽권 라틴 문자 지원
        return prefix is not ("ja" or "zh" or "ko" or "ru" or "th" or "ar");
    }

    public async Task<List<TextBlockItem>> RecognizeBlocksAsync(
        Bitmap screenshot,
        CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            EnsureInitialized();

            using var skBitmap = ConvertToSkBitmap(screenshot);
            // 고해상도(1080p/QHD/4K) 화면의 작은 UI 글자 누락 방지를 위해 ImgResize를 최대 1600px까지 동적 확대
            var targetResize = Math.Clamp(Math.Max(screenshot.Width, screenshot.Height), 960, 1600);
            var options = RapidOcrOptions.Default with
            {
                ImgResize = targetResize,
                DoAngle = false,
                MostAngle = false
            };

            var ocrResult = await _engine!.DetectAsync(skBitmap, options, progress: null, ct).ConfigureAwait(false);
            var rawLines = ExtractLines(ocrResult);
            return ClusterLinesIntoBlocks(rawLines);
        }
        finally
        {
            _lock.Release();
        }
    }

    private void EnsureInitialized()
    {
        if (_engine is not null)
            return;

        var modelDir = Path.Combine(AppContext.BaseDirectory, "models", "v5");
        var detPath = Path.Combine(modelDir, "ch_PP-OCRv5_mobile_det.onnx");
        var clsPath = Path.Combine(modelDir, "ch_PP-LCNet_x0_25_textline_ori_cls_mobile.onnx");
        var recPath = Path.Combine(modelDir, "latin_PP-OCRv5_rec_mobile_infer.onnx");
        var keysPath = Path.Combine(modelDir, "ppocrv5_latin_dict.txt");

        var ocr = new RapidOcr();
        if (File.Exists(detPath) && File.Exists(clsPath) && File.Exists(recPath) && File.Exists(keysPath))
            ocr.InitModels(detPath, clsPath, recPath, keysPath, numThread: 0);
        else
            ocr.InitModels();

        _engine = ocr;
    }

    private static SKBitmap ConvertToSkBitmap(Bitmap bitmap)
    {
        using var ms = new MemoryStream();
        bitmap.Save(ms, ImageFormat.Png);
        ms.Position = 0;
        return SKBitmap.Decode(ms)
               ?? throw new InvalidOperationException("이미지를 RapidOCR 입력(SKBitmap)으로 변환하지 못했습니다.");
    }

    private sealed class RawLine
    {
        public Rectangle Bounds { get; init; }
        public string Text { get; init; } = string.Empty;
        public float LineHeight { get; init; }
    }

    private static List<RawLine> ExtractLines(OcrResult result)
    {
        var list = new List<RawLine>();
        if (result.TextBlocks is null)
            return list;

        foreach (var block in result.TextBlocks)
        {
            var text = block.Text?.Trim() ?? string.Empty;
            if (!ShouldTranslateText(text))
                continue;

            var pts = block.BoxPoints;
            if (pts is null || pts.Length == 0)
                continue;

            int minX = int.MaxValue, minY = int.MaxValue;
            int maxX = int.MinValue, maxY = int.MinValue;
            foreach (var p in pts)
            {
                if (p.X < minX) minX = p.X;
                if (p.Y < minY) minY = p.Y;
                if (p.X > maxX) maxX = p.X;
                if (p.Y > maxY) maxY = p.Y;
            }

            var w = Math.Max(1, maxX - minX);
            var h = Math.Max(1, maxY - minY);
            if (w < 8 || h < 8)
                continue;

            list.Add(new RawLine
            {
                Bounds = new Rectangle(minX, minY, w, h),
                Text = text,
                LineHeight = h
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

        if (nonHangulLetters == 0)
            return false;

        if (hangulCount > 0 && hangulCount >= nonHangulLetters)
            return false;

        return true;
    }

    private static List<TextBlockItem> ClusterLinesIntoBlocks(List<RawLine> lines)
    {
        if (lines.Count == 0)
            return new List<TextBlockItem>();

        // 1단계: 같은 가로줄에 바짝 붙어 분리된 단어(예: "FREE" + "PLAY", "STEAM" + "WORKSHOP") 먼저 병합
        var mergedHorizontal = MergeSameHorizontalLine(lines);

        var sorted = mergedHorizontal
            .OrderBy(l => l.Bounds.Top)
            .ThenBy(l => l.Bounds.Left)
            .ToList();

        var clusters = new List<List<RawLine>>();

        foreach (var line in sorted)
        {
            List<RawLine>? bestCluster = null;
            double bestScore = double.MaxValue;

            foreach (var cluster in clusters)
            {
                var last = cluster[^1];
                var avgHeight = cluster.Average(c => c.LineHeight);

                var heightRatio = Math.Max(line.LineHeight, avgHeight) / Math.Max(1f, Math.Min(line.LineHeight, avgHeight));
                if (heightRatio > 1.65)
                    continue;

                // 짧은 메뉴/스탯 항목(1~2단어)은 세로 병합하지 않아 빡빡한 목록이 한 덩어리로 뭉치는 현상 원천 방지
                if (IsShortUiLabel(last.Text) || IsShortUiLabel(line.Text))
                    continue;

                var verticalGap = line.Bounds.Top - last.Bounds.Bottom;
                if (verticalGap < -avgHeight * 0.35 || verticalGap > avgHeight * 0.85)
                    continue;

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
                clusters.Add(new List<RawLine> { line });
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
                if (i > 0) sb.Append(' ');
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

    private static List<RawLine> MergeSameHorizontalLine(List<RawLine> lines)
    {
        var ordered = lines
            .OrderBy(l => l.Bounds.Top)
            .ThenBy(l => l.Bounds.Left)
            .ToList();

        var merged = new List<RawLine>();

        foreach (var cur in ordered)
        {
            int matchIdx = -1;
            for (int i = 0; i < merged.Count; i++)
            {
                var prev = merged[i];
                var avgH = (prev.LineHeight + cur.LineHeight) * 0.5f;

                var sameRow = Math.Abs(prev.Bounds.Top - cur.Bounds.Top) <= avgH * 0.45f
                              && Math.Abs(prev.Bounds.Bottom - cur.Bounds.Bottom) <= avgH * 0.45f;
                if (!sameRow)
                    continue;

                var gapX = cur.Bounds.Left - prev.Bounds.Right;
                if (gapX >= -avgH * 0.5f && gapX <= avgH * 1.35f)
                {
                    matchIdx = i;
                    break;
                }
            }

            if (matchIdx >= 0)
            {
                var prev = merged[matchIdx];
                var minX = Math.Min(prev.Bounds.Left, cur.Bounds.Left);
                var minY = Math.Min(prev.Bounds.Top, cur.Bounds.Top);
                var maxX = Math.Max(prev.Bounds.Right, cur.Bounds.Right);
                var maxY = Math.Max(prev.Bounds.Bottom, cur.Bounds.Bottom);

                merged[matchIdx] = new RawLine
                {
                    Bounds = new Rectangle(minX, minY, maxX - minX, maxY - minY),
                    Text = $"{prev.Text} {cur.Text}",
                    LineHeight = (prev.LineHeight + cur.LineHeight) * 0.5f
                };
            }
            else
            {
                merged.Add(cur);
            }
        }

        return merged;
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

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _engine?.Dispose();
        _lock.Dispose();
    }
}
