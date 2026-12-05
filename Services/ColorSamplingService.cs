using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using GameScreenTranslator.Models;

namespace GameScreenTranslator.Services;

/// <summary>
/// 캡처된 게임 화면에서 각 텍스트 영역의 실제 배경색과 글자색을 LockBits로 초고속(수 ms) 추출합니다.
/// 대비가 부족한 노이즈 배경에서는 자동으로 가독성 있는 글자색으로 보정합니다.
/// </summary>
public static class ColorSamplingService
{
    public static void SampleBlockColors(Bitmap screenshot, IList<TextBlockItem> blocks)
    {
        if (blocks.Count == 0)
            return;

        var width = screenshot.Width;
        var height = screenshot.Height;
        var rect = new Rectangle(0, 0, width, height);
        var data = screenshot.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);

        try
        {
            var stride = data.Stride;
            var totalBytes = Math.Abs(stride) * height;
            var buffer = new byte[totalBytes];
            Marshal.Copy(data.Scan0, buffer, 0, totalBytes);

            foreach (var block in blocks)
            {
                var (bg, isComplex) = SampleBorderBackground(buffer, stride, width, height, block.Bounds);
                block.IsComplexBackground = isComplex;

                if (isComplex)
                {
                    // 화려한 3D 풍경/텍스처 위 자막은 알록달록한 배경 대신 깔끔한 다크 자막 스타일로 자동 전환
                    block.SampledBackground = Color.FromArgb(255, 14, 17, 24);
                    block.SampledForeground = Color.FromArgb(255, 255, 255, 255);
                }
                else
                {
                    var fg = SampleContrastingForeground(buffer, stride, width, height, block.Bounds, bg);
                    block.SampledBackground = bg;
                    block.SampledForeground = EnsureReadableContrast(bg, fg);
                }
            }
        }
        finally
        {
            screenshot.UnlockBits(data);
        }
    }

    private static (Color Background, bool IsComplex) SampleBorderBackground(byte[] buf, int stride, int imgW, int imgH, Rectangle b)
    {
        // 바운딩 박스 바로 바깥쪽 2~4px 테두리에서 배경색 샘플링
        var rList = new List<byte>(64);
        var gList = new List<byte>(64);
        var bList = new List<byte>(64);

        var pad = 3;
        var left = Math.Max(0, b.Left - pad);
        var right = Math.Min(imgW - 1, b.Right + pad);
        var top = Math.Max(0, b.Top - pad);
        var bottom = Math.Min(imgH - 1, b.Bottom + pad);

        var stepX = Math.Max(1, (right - left) / 24);
        var stepY = Math.Max(1, (bottom - top) / 12);

        for (int x = left; x <= right; x += stepX)
        {
            AddPixel(buf, stride, x, top, rList, gList, bList);
            AddPixel(buf, stride, x, bottom, rList, gList, bList);
        }

        for (int y = top; y <= bottom; y += stepY)
        {
            AddPixel(buf, stride, left, y, rList, gList, bList);
            AddPixel(buf, stride, right, y, rList, gList, bList);
        }

        if (rList.Count == 0)
            return (Color.FromArgb(255, 18, 20, 28), true);

        // 중앙값(Median)을 사용해 UI 테두리나 아이콘 픽셀의 이상치 영향을 제거
        var rSorted = new List<byte>(rList);
        var gSorted = new List<byte>(gList);
        var bSorted = new List<byte>(bList);
        rSorted.Sort();
        gSorted.Sort();
        bSorted.Sort();
        var mid = rSorted.Count / 2;

        byte medR = rSorted[mid];
        byte medG = gSorted[mid];
        byte medB = bSorted[mid];

        // 테두리 픽셀들의 중앙값 대비 평균 색상 편차로 단색 UI vs 복잡한 3D 배경 자동 판별
        double totalDev = 0;
        for (int i = 0; i < rList.Count; i++)
        {
            totalDev += (Math.Abs(rList[i] - medR) + Math.Abs(gList[i] - medG) + Math.Abs(bList[i] - medB)) / 3.0;
        }
        var avgDev = totalDev / rList.Count;
        bool isComplex = avgDev > 26.0;

        return (Color.FromArgb(255, medR, medG, medB), isComplex);
    }

    private static Color SampleContrastingForeground(byte[] buf, int stride, int imgW, int imgH, Rectangle b, Color bg)
    {
        var left = Math.Clamp(b.Left, 0, imgW - 1);
        var right = Math.Clamp(b.Right, 0, imgW - 1);
        var top = Math.Clamp(b.Top, 0, imgH - 1);
        var bottom = Math.Clamp(b.Bottom, 0, imgH - 1);

        var stepX = Math.Max(1, (right - left) / 28);
        var stepY = Math.Max(1, (bottom - top) / 14);

        var candidates = new List<(int Dist, byte R, byte G, byte B)>(256);

        for (int y = top; y <= bottom; y += stepY)
        {
            var rowOffset = y * stride;
            for (int x = left; x <= right; x += stepX)
            {
                var idx = rowOffset + x * 4;
                var pb = buf[idx];
                var pg = buf[idx + 1];
                var pr = buf[idx + 2];

                var dr = pr - bg.R;
                var dg = pg - bg.G;
                var db = pb - bg.B;
                var distSq = dr * dr + dg * dg + db * db;
                candidates.Add((distSq, pr, pg, pb));
            }
        }

        if (candidates.Count == 0)
            return IsDark(bg) ? Color.White : Color.FromArgb(255, 24, 24, 28);

        // 배경과 색 차이가 가장 큰 상위 8% 픽셀(= 안티앨리어싱 테두리가 아닌 순수 글자 중심 획)의 평균색 추출
        candidates.Sort((a, c) => c.Dist.CompareTo(a.Dist));
        var take = Math.Max(3, candidates.Count / 12);

        long sumR = 0, sumG = 0, sumB = 0;
        for (int i = 0; i < take; i++)
        {
            sumR += candidates[i].R;
            sumG += candidates[i].G;
            sumB += candidates[i].B;
        }

        return Color.FromArgb(255, (int)(sumR / take), (int)(sumG / take), (int)(sumB / take));
    }

    private static Color EnsureReadableContrast(Color bg, Color fg)
    {
        var ratio = ContrastRatio(bg, fg);
        if (ratio >= 4.2)
            return fg;

        // 대비가 약하면 원문 색조를 살짝 살리면서 명도를 강하게 벌려 가독성 확보
        if (IsDark(bg))
        {
            // 어두운 배경 -> 밝은 글자색으로 보정
            var r = Math.Min(255, (int)(fg.R * 0.45 + 255 * 0.55));
            var g = Math.Min(255, (int)(fg.G * 0.45 + 255 * 0.55));
            var b = Math.Min(255, (int)(fg.B * 0.45 + 255 * 0.55));
            var boosted = Color.FromArgb(255, r, g, b);
            return ContrastRatio(bg, boosted) >= 4.2 ? boosted : Color.FromArgb(255, 248, 250, 252);
        }
        else
        {
            // 밝은 배경(양피지/화이트 UI) -> 진한 글자색으로 보정
            var r = (int)(fg.R * 0.35);
            var g = (int)(fg.G * 0.35);
            var b = (int)(fg.B * 0.35);
            var boosted = Color.FromArgb(255, r, g, b);
            return ContrastRatio(bg, boosted) >= 4.2 ? boosted : Color.FromArgb(255, 22, 24, 30);
        }
    }

    private static void AddPixel(byte[] buf, int stride, int x, int y, List<byte> rs, List<byte> gs, List<byte> bs)
    {
        var idx = y * stride + x * 4;
        bs.Add(buf[idx]);
        gs.Add(buf[idx + 1]);
        rs.Add(buf[idx + 2]);
    }

    public static bool IsDark(Color c) => RelativeLuminance(c) < 0.32;

    private static double ContrastRatio(Color a, Color b)
    {
        var l1 = RelativeLuminance(a);
        var l2 = RelativeLuminance(b);
        return (Math.Max(l1, l2) + 0.05) / (Math.Min(l1, l2) + 0.05);
    }

    private static double RelativeLuminance(Color c)
    {
        static double Lin(byte channel)
        {
            var s = channel / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
    }
}
