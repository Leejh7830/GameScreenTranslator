using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using GameScreenTranslator.Models;
using GameScreenTranslator.Services;

namespace GameScreenTranslator.Forms;

/// <summary>
/// Per-pixel Alpha(UpdateLayeredWindow)를 사용하는 전체 화면 클릭-통과 투명 오버레이 창.
/// 게임 창 포커스를 뺏지 않으면서 원문 위치 바로 위에 한글 번역을 깔끔하게 렌더링합니다.
/// </summary>
public sealed class TranslationOverlayForm : Form
{
    private const int WsExLayered = 0x00080000;
    private const int WsExTransparent = 0x00000020;
    private const int WsExTopMost = 0x00000008;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;

    private const byte AcSrcOver = 0x00;
    private const byte AcSrcAlpha = 0x01;
    private const int UlwAlpha = 0x00000002;

    private readonly System.Windows.Forms.Timer _autoHideTimer;
    private readonly System.Windows.Forms.Timer _bannerHideTimer;

    private Rectangle _lastMonitorBounds;
    private IReadOnlyList<TextBlockItem>? _lastBlocks;
    private int _lastBgAlpha;
    private float _lastFontScale;
    private bool _lastAutoMatchColors;
    private string _lastFontFamily = "Malgun Gothic";

    public TranslationOverlayForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;

        _autoHideTimer = new System.Windows.Forms.Timer();
        _autoHideTimer.Tick += (_, _) =>
        {
            _autoHideTimer.Stop();
            HideOverlay();
        };

        _bannerHideTimer = new System.Windows.Forms.Timer { Interval = 2500 };
        _bannerHideTimer.Tick += (_, _) =>
        {
            _bannerHideTimer.Stop();
            if (!Visible || _lastBlocks is null)
                return;

            using var cleanCanvas = RenderOverlayBitmap(
                _lastMonitorBounds.Size,
                _lastBlocks,
                _lastBgAlpha,
                _lastFontScale,
                _lastAutoMatchColors,
                _lastFontFamily,
                bannerText: null);

            ApplyLayeredBitmap(cleanCanvas, _lastMonitorBounds);
        };
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WsExLayered | WsExTransparent | WsExTopMost | WsExToolWindow | WsExNoActivate;
            return cp;
        }
    }

    public void ShowStatusBanner(Rectangle monitorBounds, string message, bool isError = false, int autoHideSeconds = 0)
    {
        _autoHideTimer.Stop();
        _bannerHideTimer.Stop();
        _lastBlocks = null;
        Bounds = monitorBounds;
        if (!Visible)
            Show();

        using var canvas = new Bitmap(monitorBounds.Width, monitorBounds.Height, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(canvas))
        {
            ConfigureGraphics(g);
            DrawTopBanner(g, monitorBounds.Width, message, isError);
        }

        ApplyLayeredBitmap(canvas, monitorBounds);

        if (autoHideSeconds > 0)
        {
            _autoHideTimer.Interval = autoHideSeconds * 1000;
            _autoHideTimer.Start();
        }
    }

    public void ShowTranslations(
        Rectangle monitorBounds,
        IReadOnlyList<TextBlockItem> blocks,
        int backgroundAlpha,
        float fontScale,
        bool autoMatchColors,
        string fontFamily,
        string? bannerText,
        bool autoHideTopBanner,
        int autoHideSeconds)
    {
        _autoHideTimer.Stop();
        _bannerHideTimer.Stop();

        _lastMonitorBounds = monitorBounds;
        _lastBlocks = blocks;
        _lastBgAlpha = backgroundAlpha;
        _lastFontScale = fontScale;
        _lastAutoMatchColors = autoMatchColors;
        _lastFontFamily = fontFamily;

        Bounds = monitorBounds;
        if (!Visible)
            Show();

        using var canvas = RenderOverlayBitmap(
            monitorBounds.Size,
            blocks,
            backgroundAlpha,
            fontScale,
            autoMatchColors,
            fontFamily,
            bannerText);

        ApplyLayeredBitmap(canvas, monitorBounds);

        if (autoHideTopBanner && !string.IsNullOrWhiteSpace(bannerText))
        {
            _bannerHideTimer.Start();
        }

        if (autoHideSeconds > 0)
        {
            _autoHideTimer.Interval = autoHideSeconds * 1000;
            _autoHideTimer.Start();
        }
    }

    public static Bitmap RenderOverlayBitmap(
        Size screenSize,
        IReadOnlyList<TextBlockItem> blocks,
        int backgroundAlpha,
        float fontScale,
        bool autoMatchColors,
        string fontFamily,
        string? bannerText)
    {
        var canvas = new Bitmap(screenSize.Width, screenSize.Height, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(canvas))
        {
            ConfigureGraphics(g);

            var clampedAlpha = Math.Clamp(backgroundAlpha, 180, 255);
            var safeFont = string.IsNullOrWhiteSpace(fontFamily) ? "Malgun Gothic" : fontFamily.Trim();
            var placedCards = new List<Rectangle>(blocks.Count);

            var orderedBlocks = blocks
                .Where(b => !string.IsNullOrWhiteSpace(b.TranslatedText))
                .OrderBy(b => b.Bounds.Top)
                .ThenBy(b => b.Bounds.Left);

            foreach (var block in orderedBlocks)
            {
                DrawTranslationCard(g, block, screenSize, clampedAlpha, fontScale, autoMatchColors, safeFont, placedCards);
            }

            if (!string.IsNullOrWhiteSpace(bannerText))
            {
                DrawTopBanner(g, screenSize.Width, bannerText);
            }
        }

        return canvas;
    }

    public void HideOverlay()
    {
        _autoHideTimer.Stop();
        _bannerHideTimer.Stop();
        _lastBlocks = null;
        if (Visible)
            Hide();
    }

    private static void ConfigureGraphics(Graphics g)
    {
        g.Clear(Color.Transparent);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
    }

    private static void DrawTranslationCard(
        Graphics g,
        TextBlockItem block,
        Size screenSize,
        int backgroundAlpha,
        float fontScale,
        bool autoMatchColors,
        string fontFamily,
        List<Rectangle> placedCards)
    {
        const int padX = 8;
        const int padY = 5;

        var baseFontSize = Math.Clamp(block.EstimatedFontHeight * 0.95f * fontScale, 12f, 36f);
        var maxBoxWidth = Math.Min(screenSize.Width - 24, Math.Max(block.Bounds.Width + 56, 180));

        Font? chosenFont = null;
        SizeF textSize = SizeF.Empty;

        using var sf = new StringFormat(StringFormatFlags.LineLimit)
        {
            Alignment = StringAlignment.Near,
            LineAlignment = StringAlignment.Center,
            Trimming = StringTrimming.EllipsisWord
        };

        for (float size = baseFontSize; size >= 11f; size -= 1.5f)
        {
            chosenFont?.Dispose();
            chosenFont = CreateFontSafe(fontFamily, size);

            var measured = g.MeasureString(block.TranslatedText, chosenFont, maxBoxWidth - padX * 2, sf);
            textSize = measured;

            if (measured.Height <= Math.Max(block.Bounds.Height * 1.4f, size * 2.5f))
                break;
        }

        chosenFont ??= CreateFontSafe(fontFamily, 12f);

        using (chosenFont)
        {
            // 원문 바운딩 박스를 여유 있게 덮어 원문 글자가 삐져나오지 않도록 마스킹
            var cardWidth = (int)Math.Ceiling(Math.Max(block.Bounds.Width + padX * 2 + 4, textSize.Width + padX * 2));
            var cardHeight = (int)Math.Ceiling(Math.Max(block.Bounds.Height + padY * 2 + 2, textSize.Height + padY * 2));

            cardWidth = Math.Min(cardWidth, screenSize.Width - 16);
            cardHeight = Math.Min(cardHeight, screenSize.Height - 16);

            var x = Math.Clamp(block.Bounds.Left - padX - 2, 8, Math.Max(8, screenSize.Width - cardWidth - 8));
            var y = Math.Clamp(block.Bounds.Top - padY - 1, 8, Math.Max(8, screenSize.Height - cardHeight - 8));

            var cardRect = new Rectangle(x, y, cardWidth, cardHeight);

            // 이미 배치된 번역 카드와 겹치면 살짝 아래로 밀어 카드 간 글자 겹침 방지
            for (int iter = 0; iter < 5; iter++)
            {
                bool shifted = false;
                foreach (var existing in placedCards)
                {
                    if (cardRect.IntersectsWith(existing))
                    {
                        var newY = existing.Bottom + 3;
                        if (newY + cardRect.Height <= screenSize.Height - 8)
                        {
                            cardRect.Y = newY;
                            shifted = true;
                        }
                    }
                }
                if (!shifted)
                    break;
            }

            placedCards.Add(cardRect);

            var textRect = new RectangleF(
                cardRect.X + padX,
                cardRect.Y + padY,
                cardRect.Width - padX * 2,
                cardRect.Height - padY * 2);

            var bgBase = autoMatchColors && block.SampledBackground.HasValue
                ? block.SampledBackground.Value
                : Color.FromArgb(255, 16, 19, 28);

            var fgBase = autoMatchColors && block.SampledForeground.HasValue
                ? block.SampledForeground.Value
                : Color.FromArgb(255, 255, 255, 255);

            var cardAlpha = (autoMatchColors && block.IsComplexBackground)
                ? Math.Min(backgroundAlpha, 232)
                : backgroundAlpha;

            using var path = CreateRoundedRect(cardRect, block.IsComplexBackground ? 7 : 5);
            using var bgBrush = new SolidBrush(Color.FromArgb(cardAlpha, bgBase.R, bgBase.G, bgBase.B));
            g.FillPath(bgBrush, path);

            // 자동 매칭 OFF일 때만 은은한 테두리 표시 (자동 매칭 ON일 땐 테두리 없이 자연스럽게 블렌딩)
            if (!autoMatchColors)
            {
                using var borderPen = new Pen(Color.FromArgb(Math.Min(255, backgroundAlpha), 70, 110, 185), 1.0f);
                g.DrawPath(borderPen, path);
            }

            // 어두운 배경 위 밝은 글씨에는 미세한 드롭 섀도우를 추가해 게임 자막처럼 선명하게 표현
            if (ColorSamplingService.IsDark(bgBase))
            {
                var shadowRect = new RectangleF(textRect.X + 1.2f, textRect.Y + 1.2f, textRect.Width, textRect.Height);
                using var shadowBrush = new SolidBrush(Color.FromArgb(165, 0, 0, 0));
                g.DrawString(block.TranslatedText, chosenFont, shadowBrush, shadowRect, sf);
            }

            using var textBrush = new SolidBrush(Color.FromArgb(255, fgBase.R, fgBase.G, fgBase.B));
            g.DrawString(block.TranslatedText, chosenFont, textBrush, textRect, sf);
        }
    }

    private static Font CreateFontSafe(string familyName, float sizePx)
    {
        try
        {
            return new Font(familyName, sizePx, FontStyle.Bold, GraphicsUnit.Pixel);
        }
        catch
        {
            return new Font("Malgun Gothic", sizePx, FontStyle.Bold, GraphicsUnit.Pixel);
        }
    }

    private static void DrawTopBanner(Graphics g, int screenWidth, string text, bool isError = false)
    {
        using var font = new Font("Malgun Gothic", 14f, FontStyle.Bold, GraphicsUnit.Pixel);
        var measured = g.MeasureString(text, font);

        var w = Math.Min(screenWidth - 24, (int)Math.Ceiling(measured.Width) + 32);
        var h = (int)Math.Ceiling(measured.Height) + 14;
        var x = Math.Max(12, (screenWidth - w) / 2);
        var y = 16;

        var rect = new Rectangle(x, y, w, h);
        using var path = CreateRoundedRect(rect, h / 2);
        using var bgBrush = new SolidBrush(isError
            ? Color.FromArgb(240, 72, 22, 26)
            : Color.FromArgb(235, 22, 26, 38));
        using var borderPen = new Pen(isError
            ? Color.FromArgb(245, 255, 110, 110)
            : Color.FromArgb(230, 88, 166, 255), 1.4f);
        using var textBrush = new SolidBrush(isError
            ? Color.FromArgb(255, 255, 230, 230)
            : Color.FromArgb(255, 235, 245, 255));
        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };

        g.FillPath(bgBrush, path);
        g.DrawPath(borderPen, path);
        g.DrawString(text, font, textBrush, rect, sf);
    }

    private static GraphicsPath CreateRoundedRect(Rectangle bounds, int radius)
    {
        var path = new GraphicsPath();
        var d = Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height));
        if (d <= 1)
        {
            path.AddRectangle(bounds);
            return path;
        }

        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private void ApplyLayeredBitmap(Bitmap bitmap, Rectangle monitorBounds)
    {
        IntPtr screenDc = GetDC(IntPtr.Zero);
        IntPtr memDc = CreateCompatibleDC(screenDc);
        IntPtr hBitmap = IntPtr.Zero;
        IntPtr oldBitmap = IntPtr.Zero;

        try
        {
            hBitmap = bitmap.GetHbitmap(Color.FromArgb(0));
            oldBitmap = SelectObject(memDc, hBitmap);

            var size = new NativeSize(bitmap.Width, bitmap.Height);
            var pointSource = new NativePoint(0, 0);
            var topPos = new NativePoint(monitorBounds.Left, monitorBounds.Top);
            var blend = new BlendFunction
            {
                BlendOp = AcSrcOver,
                BlendFlags = 0,
                SourceConstantAlpha = 255,
                AlphaFormat = AcSrcAlpha
            };

            UpdateLayeredWindow(Handle, screenDc, ref topPos, ref size, memDc, ref pointSource, 0, ref blend, UlwAlpha);
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, screenDc);
            if (hBitmap != IntPtr.Zero)
            {
                SelectObject(memDc, oldBitmap);
                DeleteObject(hBitmap);
            }
            DeleteDC(memDc);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _autoHideTimer.Dispose();
            _bannerHideTimer.Dispose();
        }
        base.Dispose(disposing);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
        public NativePoint(int x, int y) { X = x; Y = y; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeSize
    {
        public int Width;
        public int Height;
        public NativeSize(int width, int height) { Width = width; Height = height; }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct BlendFunction
    {
        public byte BlendOp;
        public byte BlendFlags;
        public byte SourceConstantAlpha;
        public byte AlphaFormat;
    }

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool UpdateLayeredWindow(
        IntPtr hwnd,
        IntPtr hdcDst,
        ref NativePoint pptDst,
        ref NativeSize psize,
        IntPtr hdcSrc,
        ref NativePoint pptSrc,
        int crKey,
        ref BlendFunction pblend,
        int dwFlags);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDc);

    [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr CreateCompatibleDC(IntPtr hDC);

    [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObject);

    [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool DeleteObject(IntPtr hObject);
}
