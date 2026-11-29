using System.Drawing;
using System.Drawing.Drawing2D;

namespace GameScreenTranslator.Forms;

/// <summary>
/// 부분 번역 모드에서 마우스 드래그로 번역할 영역을 선택하는 전체 화면 스닙 오버레이 창.
/// ESC 또는 마우스 우클릭으로 취소할 수 있습니다.
/// </summary>
public sealed class RegionSelectForm : Form
{
    private readonly Bitmap _frozenScreen;
    private bool _isDragging;
    private Point _startPoint;
    private Rectangle _selectionRect;

    public Rectangle SelectedRegion { get; private set; }

    public RegionSelectForm(Bitmap frozenScreen, Rectangle monitorBounds)
    {
        _frozenScreen = frozenScreen;

        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        Bounds = monitorBounds;
        TopMost = true;
        ShowInTaskbar = false;
        DoubleBuffered = true;
        Cursor = Cursors.Cross;
        KeyPreview = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape)
        {
            DialogResult = DialogResult.Cancel;
            Close();
            return;
        }
        base.OnKeyDown(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Right)
        {
            DialogResult = DialogResult.Cancel;
            Close();
            return;
        }

        if (e.Button == MouseButtons.Left)
        {
            _isDragging = true;
            _startPoint = e.Location;
            _selectionRect = new Rectangle(e.Location, Size.Empty);
            Invalidate();
        }
        base.OnMouseDown(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_isDragging)
        {
            _selectionRect = NormalizeRect(_startPoint, e.Location);
            Invalidate();
        }
        base.OnMouseMove(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (_isDragging && e.Button == MouseButtons.Left)
        {
            _isDragging = false;
            _selectionRect = NormalizeRect(_startPoint, e.Location);

            if (_selectionRect.Width >= 12 && _selectionRect.Height >= 12)
            {
                SelectedRegion = _selectionRect;
                DialogResult = DialogResult.OK;
            }
            else
            {
                DialogResult = DialogResult.Cancel;
            }
            Close();
        }
        base.OnMouseUp(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.DrawImage(_frozenScreen, 0, 0, Width, Height);

        // 전체 화면을 어둡게 덮고 선택 영역만 원본 밝기로 노출
        using var dimBrush = new SolidBrush(Color.FromArgb(125, 10, 12, 18));
        if (_selectionRect.Width > 0 && _selectionRect.Height > 0)
        {
            using var region = new Region(ClientRectangle);
            region.Exclude(_selectionRect);
            g.FillRegion(dimBrush, region);

            using var pen = new Pen(Color.FromArgb(255, 88, 166, 255), 2f);
            g.DrawRectangle(pen, _selectionRect);

            var sizeLabel = $"{_selectionRect.Width} × {_selectionRect.Height}";
            using var font = new Font("Malgun Gothic", 12f, FontStyle.Bold, GraphicsUnit.Pixel);
            var sz = g.MeasureString(sizeLabel, font);
            var tagX = Math.Min(Width - (int)sz.Width - 16, _selectionRect.Left);
            var tagY = _selectionRect.Top >= 28 ? _selectionRect.Top - 26 : _selectionRect.Bottom + 6;
            var tagRect = new Rectangle(tagX, tagY, (int)sz.Width + 14, (int)sz.Height + 6);
            using var tagBg = new SolidBrush(Color.FromArgb(225, 22, 28, 42));
            g.FillRectangle(tagBg, tagRect);
            g.DrawString(sizeLabel, font, Brushes.White, tagX + 7, tagY + 3);
        }
        else
        {
            g.FillRectangle(dimBrush, ClientRectangle);
        }

        // 상단 조작 안내 배너
        const string guide = "번역할 영역을 마우스로 드래그하세요  (ESC 또는 우클릭: 취소)";
        using var guideFont = new Font("Malgun Gothic", 14f, FontStyle.Bold, GraphicsUnit.Pixel);
        var gm = g.MeasureString(guide, guideFont);
        var gw = (int)gm.Width + 32;
        var gh = (int)gm.Height + 14;
        var gx = (Width - gw) / 2;
        var gy = 18;

        using var bg = new SolidBrush(Color.FromArgb(230, 20, 25, 38));
        using var border = new Pen(Color.FromArgb(230, 88, 166, 255), 1.4f);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.FillRectangle(bg, gx, gy, gw, gh);
        g.DrawRectangle(border, gx, gy, gw, gh);
        g.DrawString(guide, guideFont, Brushes.White, gx + 16, gy + 7);
    }

    private static Rectangle NormalizeRect(Point a, Point b)
    {
        var x = Math.Min(a.X, b.X);
        var y = Math.Min(a.Y, b.Y);
        var w = Math.Abs(a.X - b.X);
        var h = Math.Abs(a.Y - b.Y);
        return new Rectangle(x, y, w, h);
    }
}
