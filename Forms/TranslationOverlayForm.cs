using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using GameScreenTranslator.Models;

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

    public void ShowStatusBanner(Rectangle monitorBounds, string message)
    {
        _autoHideTimer.Stop();
        Bounds = monitorBounds;
        if (!Visible)
            Show();

        using var canvas = new Bitmap(monitorBounds.Width, monitorBounds.Height, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(canvas))
        {
            ConfigureGraphics(g);
            DrawTopBanner(g, monitorBounds.Width, message);
        }

        ApplyLayeredBitmap(canvas, monitorBounds);
    }

    public void ShowTranslations(
        Rectangle monitorBounds,
        IReadOnlyList<TextBlockItem> blocks,
        int backgroundAlpha,
        float fontScale,
        string? bannerText,
        int autoHideSeconds)
    {
        _autoHideTimer.Stop();
        Bounds = monitorBounds;
        if (!Visible)
            Show();

        using var canvas = new Bitmap(monitorBounds.Width, monitorBounds.Height, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(canvas))
        {
            ConfigureGraphics(g);

            var clampedAlpha = Math.Clamp(backgroundAlpha, 100, 250);

            foreach (var block in blocks)
            {
                if (string.IsNullOrWhiteSpace(block.TranslatedText))
                    continue;

                DrawTranslationCard(g, block, monitorBounds.Size, clampedAlpha, fontScale);
            }

            if (!string.IsNullOrWhiteSpace(bannerText))
            {
                DrawTopBanner(g, monitorBounds.Width, bannerText);
            }
        }

        ApplyLayeredBitmap(canvas, monitorBounds);

        if (autoHideSeconds > 0)
        {
            _autoHideTimer.Interval = autoHideSeconds * 1000;
            _autoHideTimer.Start();
        }
    }

    public void HideOverlay()
    {
        _autoHideTimer.Stop();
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
        float fontScale)
    {
        const int padX = 8;
        const int padY = 4;

        var baseFontSize = Math.Clamp(block.EstimatedFontHeight * 0.78f * fontScale, 11f, 34f);
        var maxBoxWidth = Math.Min(screenSize.Width - 24, Math.Max(block.Bounds.Width + 48, 180));

        Font? chosenFont = null;
        SizeF textSize = SizeF.Empty;

        using var sf = new StringFormat(StringFormatFlags.LineLimit)
        {
            Alignment = StringAlignment.Near,
            LineAlignment = StringAlignment.Center,
            Trimming = StringTrimming.EllipsisWord
        };

        // 폰트 크기를 점진적으로 조절해 원래 영역에 최대한 깔끔하게 맞춤
        for (float size = baseFontSize; size >= 10f; size -= 1.5f)
        {
            chosenFont?.Dispose();
            chosenFont = new Font("Malgun Gothic", size, FontStyle.Bold, GraphicsUnit.Pixel);

            var measured = g.MeasureString(block.TranslatedText, chosenFont, maxBoxWidth - padX * 2, sf);
            textSize = measured;

            if (measured.Height <= Math.Max(block.Bounds.Height * 1.45f, size * 2.6f))
                break;
        }

        chosenFont ??= new Font("Malgun Gothic", 12f, FontStyle.Bold, GraphicsUnit.Pixel);

        using (chosenFont)
        {
            var cardWidth = (int)Math.Ceiling(Math.Max(block.Bounds.Width + padX * 2, textSize.Width + padX * 2));
            var cardHeight = (int)Math.Ceiling(Math.Max(block.Bounds.Height + padY * 2, textSize.Height + padY * 2));

            cardWidth = Math.Min(cardWidth, screenSize.Width - 16);
            cardHeight = Math.Min(cardHeight, screenSize.Height - 16);

            var x = Math.Clamp(block.Bounds.Left - padX, 8, Math.Max(8, screenSize.Width - cardWidth - 8));
            var y = Math.Clamp(block.Bounds.Top - padY, 8, Math.Max(8, screenSize.Height - cardHeight - 8));

            var cardRect = new Rectangle(x, y, cardWidth, cardHeight);
            var textRect = new RectangleF(x + padX, y + padY, cardWidth - padX * 2, cardHeight - padY * 2);

            using var path = CreateRoundedRect(cardRect, 7);
            using var bgBrush = new SolidBrush(Color.FromArgb(backgroundAlpha, 16, 18, 26));
            using var borderPen = new Pen(Color.FromArgb(Math.Min(255, backgroundAlpha), 90, 140, 230), 1.2f);
            using var textBrush = new SolidBrush(Color.FromArgb(255, 248, 250, 252));

            g.FillPath(bgBrush, path);
            g.DrawPath(borderPen, path);
            g.DrawString(block.TranslatedText, chosenFont, textBrush, textRect, sf);
        }
    }

    private static void DrawTopBanner(Graphics g, int screenWidth, string text)
    {
        using var font = new Font("Malgun Gothic", 14f, FontStyle.Bold, GraphicsUnit.Pixel);
        var measured = g.MeasureString(text, font);

        var w = (int)Math.Ceiling(measured.Width) + 32;
        var h = (int)Math.Ceiling(measured.Height) + 14;
        var x = Math.Max(12, (screenWidth - w) / 2);
        var y = 16;

        var rect = new Rectangle(x, y, w, h);
        using var path = CreateRoundedRect(rect, h / 2);
        using var bgBrush = new SolidBrush(Color.FromArgb(225, 22, 26, 38));
        using var borderPen = new Pen(Color.FromArgb(230, 88, 166, 255), 1.4f);
        using var textBrush = new SolidBrush(Color.FromArgb(255, 235, 245, 255));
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
            _autoHideTimer.Dispose();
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
