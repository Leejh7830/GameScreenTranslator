using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace GameScreenTranslator.Services;

public sealed class ScreenCaptureResult : IDisposable
{
    public Bitmap Image { get; }
    public Rectangle MonitorBounds { get; }

    public ScreenCaptureResult(Bitmap image, Rectangle monitorBounds)
    {
        Image = image;
        MonitorBounds = monitorBounds;
    }

    public void Dispose() => Image.Dispose();
}

public static class ScreenCaptureService
{
    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    /// <summary>
    /// 현재 활성 창(게임 창)이 위치한 모니터 전체를 캡처합니다.
    /// </summary>
    public static ScreenCaptureResult CaptureActiveMonitor()
    {
        var fg = GetForegroundWindow();
        var screen = fg != IntPtr.Zero
            ? Screen.FromHandle(fg)
            : Screen.FromPoint(Cursor.Position);

        var bounds = screen.Bounds;
        var bitmap = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size, CopyPixelOperation.SourceCopy);
        }

        return new ScreenCaptureResult(bitmap, bounds);
    }
}
