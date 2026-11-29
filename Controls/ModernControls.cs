using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace GameScreenTranslator.Controls;

/// <summary>
/// Windows 10/11 네이티브 다크 타이틀바 및 고급 다크 팔레트/커스텀 컨트롤 모음.
/// </summary>
public static class Theme
{
    // 과한 네온 AI 느낌을 뺀 절제된 그라파이트/슬레이트 팔레트 (Linear / Raycast 스타일)
    public static readonly Color Canvas = Color.FromArgb(17, 18, 21);          // #111215
    public static readonly Color Sidebar = Color.FromArgb(20, 22, 26);         // #14161A
    public static readonly Color Surface = Color.FromArgb(26, 28, 34);         // #1A1C22
    public static readonly Color SurfaceHover = Color.FromArgb(34, 37, 45);    // #22252D
    public static readonly Color InputBg = Color.FromArgb(19, 21, 26);         // #13151A
    public static readonly Color Border = Color.FromArgb(42, 46, 56);          // #2A2E38
    public static readonly Color BorderSubtle = Color.FromArgb(33, 36, 44);    // #21242C

    public static readonly Color TextPrimary = Color.FromArgb(238, 240, 244);  // #EEF0F4
    public static readonly Color TextSecondary = Color.FromArgb(148, 154, 168);// #949AA8
    public static readonly Color TextMuted = Color.FromArgb(104, 110, 124);    // #686E7C

    public static readonly Color Accent = Color.FromArgb(79, 129, 242);        // #4F81F2
    public static readonly Color AccentHover = Color.FromArgb(98, 145, 250);   // #6291FA
    public static readonly Color AccentPress = Color.FromArgb(63, 108, 214);   // #3F6CD6
    public static readonly Color Success = Color.FromArgb(82, 196, 138);       // #52C48A
    public static readonly Color Danger = Color.FromArgb(235, 96, 102);        // #EB6066

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public static void ApplyDarkTitleBar(IntPtr handle)
    {
        try
        {
            int useDark = 1;
            // Windows 11 / Windows 10 20H1+ (attr 20), 구버전 폴백 (attr 19)
            if (DwmSetWindowAttribute(handle, 20, ref useDark, sizeof(int)) != 0)
                DwmSetWindowAttribute(handle, 19, ref useDark, sizeof(int));
        }
        catch
        {
            // 지원하지 않는 구형 OS에서는 무시
        }
    }

    public static GraphicsPath RoundedRect(Rectangle bounds, int radius)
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
}

public sealed class CardPanel : Panel
{
    public int CornerRadius { get; set; } = 10;
    public Color FillColor { get; set; } = Theme.Surface;
    public Color BorderColor { get; set; } = Theme.Border;

    public CardPanel()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Surface;
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        var parentColor = Parent?.BackColor ?? Theme.Canvas;
        using var clearBrush = new SolidBrush(parentColor);
        e.Graphics.FillRectangle(clearBrush, ClientRectangle);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var rect = new Rectangle(0, 0, Width - 1, Height - 1);
        using var path = Theme.RoundedRect(rect, LogicalToDeviceUnits(CornerRadius));
        using var fill = new SolidBrush(FillColor);
        using var pen = new Pen(BorderColor, 1f);

        g.FillPath(fill, path);
        g.DrawPath(pen, path);
    }
}

public sealed class ModernButton : Control
{
    private bool _isHovered;
    private bool _isPressed;

    public bool IsPrimary { get; set; }
    public int CornerRadius { get; set; } = 8;

    public ModernButton()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Cursor = Cursors.Hand;
        ForeColor = Theme.TextPrimary;
        Font = new Font("Malgun Gothic", 9.5f, FontStyle.Bold);
    }

    protected override void OnMouseEnter(EventArgs e) { _isHovered = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _isHovered = false; _isPressed = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { _isPressed = true; Invalidate(); } base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { _isPressed = false; Invalidate(); base.OnMouseUp(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var parentBg = Parent?.BackColor ?? Theme.Surface;
        g.Clear(parentBg);

        Color bg;
        Color border;
        Color fg;

        if (!Enabled)
        {
            bg = Color.FromArgb(30, 32, 38);
            border = Theme.BorderSubtle;
            fg = Theme.TextMuted;
        }
        else if (IsPrimary)
        {
            bg = _isPressed ? Theme.AccentPress : (_isHovered ? Theme.AccentHover : Theme.Accent);
            border = bg;
            fg = Color.White;
        }
        else
        {
            bg = _isPressed ? Color.FromArgb(40, 44, 54) : (_isHovered ? Theme.SurfaceHover : Color.FromArgb(30, 33, 41));
            border = _isHovered ? Color.FromArgb(62, 68, 82) : Theme.Border;
            fg = Theme.TextPrimary;
        }

        var rect = new Rectangle(0, 0, Width - 1, Height - 1);
        using var path = Theme.RoundedRect(rect, LogicalToDeviceUnits(CornerRadius));
        using var fill = new SolidBrush(bg);
        using var pen = new Pen(border, 1f);

        g.FillPath(fill, path);
        g.DrawPath(pen, path);

        TextRenderer.DrawText(
            g,
            Text,
            Font,
            ClientRectangle,
            fg,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
    }
}

public sealed class ModernToggle : Control
{
    private bool _checked;
    private bool _isHovered;

    public event EventHandler? CheckedChanged;

    public bool Checked
    {
        get => _checked;
        set
        {
            if (_checked == value) return;
            _checked = value;
            Invalidate();
            CheckedChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public ModernToggle()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Cursor = Cursors.Hand;
        Size = new Size(44, 24);
    }

    protected override void OnMouseEnter(EventArgs e) { _isHovered = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _isHovered = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnClick(EventArgs e)
    {
        Checked = !Checked;
        base.OnClick(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? Theme.Surface);

        var w = LogicalToDeviceUnits(42);
        var h = LogicalToDeviceUnits(22);
        var x = Math.Max(0, Width - w - 1);
        var y = (Height - h) / 2;

        var trackRect = new Rectangle(x, y, w, h);
        var trackColor = _checked
            ? (_isHovered ? Theme.AccentHover : Theme.Accent)
            : (_isHovered ? Color.FromArgb(62, 66, 78) : Color.FromArgb(48, 52, 62));

        using var path = Theme.RoundedRect(trackRect, h / 2);
        using var trackBrush = new SolidBrush(trackColor);
        g.FillPath(trackBrush, path);

        var knobPad = LogicalToDeviceUnits(3);
        var knobSize = h - knobPad * 2;
        var knobX = _checked ? (x + w - knobSize - knobPad) : (x + knobPad);
        var knobY = y + knobPad;

        using var knobBrush = new SolidBrush(Color.White);
        g.FillEllipse(knobBrush, knobX, knobY, knobSize, knobSize);
    }
}

public sealed class ModernSlider : Control
{
    private int _minimum = 180;
    private int _maximum = 255;
    private int _value = 255;
    private bool _dragging;

    public event EventHandler? ValueChanged;

    public int Minimum { get => _minimum; set { _minimum = value; Invalidate(); } }
    public int Maximum { get => _maximum; set { _maximum = value; Invalidate(); } }

    public int Value
    {
        get => _value;
        set
        {
            var clamped = Math.Clamp(value, _minimum, _maximum);
            if (_value == clamped) return;
            _value = clamped;
            Invalidate();
            ValueChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public ModernSlider()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Cursor = Cursors.Hand;
        Height = 28;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            _dragging = true;
            UpdateValueFromMouse(e.X);
        }
        base.OnMouseDown(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_dragging)
            UpdateValueFromMouse(e.X);
        base.OnMouseMove(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        _dragging = false;
        base.OnMouseUp(e);
    }

    private void UpdateValueFromMouse(int mouseX)
    {
        var pad = LogicalToDeviceUnits(9);
        var usable = Math.Max(1, Width - pad * 2);
        var ratio = Math.Clamp((mouseX - pad) / (double)usable, 0.0, 1.0);
        Value = _minimum + (int)Math.Round(ratio * (_maximum - _minimum));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? Theme.Surface);

        var pad = LogicalToDeviceUnits(9);
        var trackH = LogicalToDeviceUnits(5);
        var trackY = (Height - trackH) / 2;
        var trackW = Math.Max(1, Width - pad * 2);

        var ratio = _maximum > _minimum ? (_value - _minimum) / (double)(_maximum - _minimum) : 0.0;
        var fillW = (int)Math.Round(trackW * ratio);

        using var bgPath = Theme.RoundedRect(new Rectangle(pad, trackY, trackW, trackH), trackH / 2);
        using var bgBrush = new SolidBrush(Color.FromArgb(46, 50, 62));
        g.FillPath(bgBrush, bgPath);

        if (fillW > 2)
        {
            using var fillPath = Theme.RoundedRect(new Rectangle(pad, trackY, fillW, trackH), trackH / 2);
            using var fillBrush = new SolidBrush(Theme.Accent);
            g.FillPath(fillBrush, fillPath);
        }

        var thumbSize = LogicalToDeviceUnits(15);
        var thumbX = pad + fillW - thumbSize / 2;
        var thumbY = (Height - thumbSize) / 2;

        using var thumbBrush = new SolidBrush(Color.White);
        using var thumbRing = new Pen(Theme.Accent, 2f);
        g.FillEllipse(thumbBrush, thumbX, thumbY, thumbSize, thumbSize);
        g.DrawEllipse(thumbRing, thumbX, thumbY, thumbSize, thumbSize);
    }
}

public sealed class SidebarNavButton : Control
{
    private bool _selected;
    private bool _hovered;

    public bool Selected
    {
        get => _selected;
        set { _selected = value; Invalidate(); }
    }

    public SidebarNavButton()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Cursor = Cursors.Hand;
        Font = new Font("Malgun Gothic", 9.5f, FontStyle.Bold);
    }

    protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hovered = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? Theme.Sidebar);

        if (_selected || _hovered)
        {
            var bg = _selected ? Color.FromArgb(31, 35, 45) : Color.FromArgb(25, 28, 35);
            using var path = Theme.RoundedRect(new Rectangle(0, 0, Width - 1, Height - 1), LogicalToDeviceUnits(8));
            using var brush = new SolidBrush(bg);
            g.FillPath(brush, path);
        }

        if (_selected)
        {
            var barH = LogicalToDeviceUnits(18);
            var barY = (Height - barH) / 2;
            using var barPath = Theme.RoundedRect(new Rectangle(LogicalToDeviceUnits(4), barY, LogicalToDeviceUnits(3), barH), 2);
            using var barBrush = new SolidBrush(Theme.Accent);
            g.FillPath(barBrush, barPath);
        }

        var textRect = new Rectangle(LogicalToDeviceUnits(16), 0, Width - LogicalToDeviceUnits(22), Height);
        var fg = _selected ? Theme.TextPrimary : (_hovered ? Color.FromArgb(205, 210, 222) : Theme.TextSecondary);
        TextRenderer.DrawText(g, Text, Font, textRect, fg, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
    }
}

/// <summary>
/// Windows 기본 흰색 콤보박스 외곽을 다크 테마로 완전히 덮어쓰는 커스텀 ComboBox.
/// </summary>
public sealed class DarkComboBox : ComboBox
{
    private const int WmPaint = 0x000F;

    public DarkComboBox()
    {
        DropDownStyle = ComboBoxStyle.DropDownList;
        FlatStyle = FlatStyle.Flat;
        DrawMode = DrawMode.OwnerDrawFixed;
        BackColor = Theme.InputBg;
        ForeColor = Theme.TextPrimary;
        ItemHeight = 24;
    }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        if (e.Index < 0)
            return;

        var isSelected = (e.State & DrawItemState.Selected) == DrawItemState.Selected;
        var bg = isSelected ? Theme.SurfaceHover : Theme.InputBg;
        var fg = Theme.TextPrimary;

        using var bgBrush = new SolidBrush(bg);
        e.Graphics.FillRectangle(bgBrush, e.Bounds);

        var text = GetItemText(Items[e.Index]) ?? string.Empty;
        var textRect = new Rectangle(e.Bounds.X + 8, e.Bounds.Y, e.Bounds.Width - 16, e.Bounds.Height);
        TextRenderer.DrawText(e.Graphics, text, Font, textRect, fg, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
    }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);

        if (m.Msg == WmPaint)
        {
            using var g = Graphics.FromHwnd(Handle);
            g.SmoothingMode = SmoothingMode.AntiAlias;

            var rect = new Rectangle(0, 0, Width - 1, Height - 1);
            using var bgBrush = new SolidBrush(Enabled ? Theme.InputBg : Color.FromArgb(24, 26, 32));
            using var borderPen = new Pen(Focused ? Theme.Accent : Theme.Border, 1f);

            g.FillRectangle(bgBrush, rect);
            g.DrawRectangle(borderPen, rect);

            var text = SelectedIndex >= 0 ? (GetItemText(Items[SelectedIndex]) ?? string.Empty) : string.Empty;
            var arrowAreaW = LogicalToDeviceUnits(28);
            var textRect = new Rectangle(LogicalToDeviceUnits(10), 0, Math.Max(1, Width - arrowAreaW - LogicalToDeviceUnits(12)), Height);
            TextRenderer.DrawText(
                g,
                text,
                Font,
                textRect,
                Enabled ? Theme.TextPrimary : Theme.TextMuted,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);

            // 미니멀 쉐브론(∨) 화살표
            var cx = Width - arrowAreaW / 2;
            var cy = Height / 2;
            var arm = LogicalToDeviceUnits(4);
            using var arrowPen = new Pen(Theme.TextSecondary, 1.5f);
            g.DrawLine(arrowPen, cx - arm, cy - arm / 2, cx, cy + arm / 2);
            g.DrawLine(arrowPen, cx, cy + arm / 2, cx + arm, cy - arm / 2);
        }
    }
}
