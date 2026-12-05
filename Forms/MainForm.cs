using System.Diagnostics;
using System.Drawing;
using GameScreenTranslator.Controls;
using GameScreenTranslator.Models;
using GameScreenTranslator.Services;
using GameScreenTranslator.Services.Translation;

namespace GameScreenTranslator.Forms;

public sealed class MainForm : Form
{
    private const int HotkeyTranslateId = 1001;
    private const int HotkeyHideId = 1002;

    private readonly AppSettings _settings;
    private readonly WindowsOcrService _ocrService = new();
    private readonly RapidOcrService _rapidOcrService = new();
    private readonly GlossaryPackService _glossaryService = new();
    private readonly CachedTranslationService _translationService = new();
    private readonly TranslationOverlayForm _overlayForm = new();
    private GlobalHotkeyManager? _hotkeyManager;
    private NotifyIcon? _trayIcon;
    private Icon? _appIcon;
    private bool _isTranslating;
    private bool _isLoadingSettings;
    private bool _allowClose;

    // Navigation
    private SidebarNavButton _navGeneral = null!;
    private SidebarNavButton _navEngine = null!;
    private SidebarNavButton _navOverlay = null!;
    private Panel _pageGeneral = null!;
    private Panel _pageEngine = null!;
    private Panel _pageOverlay = null!;

    // Controls
    private ComboBox _cboCaptureMode = null!;
    private ComboBox _cboGlossaryPack = null!;
    private ModernButton _btnSyncGlossary = null!;
    private ModernButton _btnTranslateNow = null!;
    private ModernButton _btnHideOverlay = null!;

    private ComboBox _cboEngine = null!;
    private Label _lblEngineHint = null!;
    private TextBox _txtDeepLKey = null!;
    private TextBox _txtGeminiKey = null!;
    private TextBox _txtGeminiModel = null!;
    private ComboBox _cboOcrEngine = null!;
    private ComboBox _cboSourceLang = null!;
    private ModernToggle _tglOcrBoost = null!;

    private ModernSlider _sldOpacity = null!;
    private Label _lblOpacityVal = null!;
    private NumericUpDown _numFontScale = null!;
    private NumericUpDown _numAutoHide = null!;
    private ComboBox _cboFontFamily = null!;
    private Label _lblFontPreview = null!;
    private ModernToggle _tglAutoColor = null!;
    private ModernToggle _tglAutoHideBanner = null!;
    private TextBox _txtGlossary = null!;

    private Label _lblStatusDot = null!;
    private Label _lblStatus = null!;

    public MainForm()
    {
        _settings = SettingsService.Load();
        _appIcon = LoadAppIcon();
        Icon = _appIcon;
        InitializeUi();
        InitializeTrayIcon();
        LoadSettingsIntoControls();
        SwitchPage(0);
    }

    private int S(int logicalPx) => LogicalToDeviceUnits(logicalPx);

    private static Icon LoadAppIcon()
    {
        try
        {
            using var stream = typeof(MainForm).Assembly
                .GetManifestResourceStream("GameScreenTranslator.Assets.app.ico");
            if (stream is not null)
                return new Icon(stream);
        }
        catch
        {
            // fallback
        }

        return Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Theme.ApplyDarkTitleBar(Handle);

        _hotkeyManager?.Dispose();
        _hotkeyManager = new GlobalHotkeyManager(Handle);

        var ok1 = _hotkeyManager.Register(HotkeyTranslateId, GlobalHotkeyManager.KeyModifiers.Alt, Keys.T);
        var ok2 = _hotkeyManager.Register(HotkeyHideId, GlobalHotkeyManager.KeyModifiers.Alt, Keys.C);

        if (!ok1 || !ok2)
        {
            SetStatus("전역 단축키(Alt+T / Alt+C) 일부 등록 실패 — 다른 프로그램과 충돌 가능", isError: true);
        }
        else
        {
            SetStatus("준비 완료 · 게임 화면에서 Alt+T로 번역/숨기기 토글");
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == GlobalHotkeyManager.WmHotkey)
        {
            int id = m.WParam.ToInt32();
            if (id == HotkeyTranslateId)
            {
                if (_overlayForm.Visible && !_isTranslating)
                {
                    _overlayForm.HideOverlay();
                    SetStatus("오버레이 숨김 · Alt+T로 다시 번역");
                }
                else
                {
                    _ = TranslateActiveScreenAsync();
                }
                return;
            }
            if (id == HotkeyHideId)
            {
                _overlayForm.HideOverlay();
                SetStatus("오버레이 숨김 · Alt+T로 다시 번역");
                return;
            }
        }

        base.WndProc(ref m);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_allowClose && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            _trayIcon?.ShowBalloonTip(1500, "GameScreenTranslator", "트레이에서 실행 중입니다. 게임 중 Alt+T로 번역하세요.", ToolTipIcon.Info);
            return;
        }

        SaveSettingsFromControls();
        _hotkeyManager?.Dispose();
        _overlayForm.Dispose();
        _rapidOcrService.Dispose();
        _trayIcon?.Dispose();
        _appIcon?.Dispose();
        base.OnFormClosing(e);
    }

    private void InitializeUi()
    {
        AutoScaleMode = AutoScaleMode.None;
        Text = "GameScreenTranslator";
        ClientSize = new Size(S(820), S(620));
        MinimumSize = new Size(S(760), S(580));
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Theme.Canvas;
        ForeColor = Theme.TextPrimary;
        Font = new Font("Malgun Gothic", 9.5f);

        var shell = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 2,
            BackColor = Theme.Canvas,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        shell.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(204)));
        shell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        shell.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        shell.RowStyles.Add(new RowStyle(SizeType.Absolute, S(40)));

        // 좌측 사이드바
        var sidebar = BuildSidebar();
        shell.Controls.Add(sidebar, 0, 0);

        // 우측 페이지 컨테이너
        var contentHost = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Theme.Canvas,
            Padding = new Padding(S(24), S(20), S(24), S(16))
        };

        _pageGeneral = BuildGeneralPage();
        _pageEngine = BuildEnginePage();
        _pageOverlay = BuildOverlayPage();

        contentHost.Controls.Add(_pageGeneral);
        contentHost.Controls.Add(_pageEngine);
        contentHost.Controls.Add(_pageOverlay);
        shell.Controls.Add(contentHost, 1, 0);

        // 하단 상태바
        var statusBar = BuildStatusBar();
        shell.Controls.Add(statusBar, 0, 1);
        shell.SetColumnSpan(statusBar, 2);

        Controls.Add(shell);
    }

    private Panel BuildSidebar()
    {
        var panel = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Theme.Sidebar,
            Padding = new Padding(S(14), S(18), S(14), S(14))
        };

        // 우측 1px 구분선
        panel.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.BorderSubtle, 1f);
            e.Graphics.DrawLine(pen, panel.Width - 1, 0, panel.Width - 1, panel.Height);
        };

        // 브랜드 헤더
        var brandBox = new Panel
        {
            Dock = DockStyle.Top,
            Height = S(54),
            BackColor = Theme.Sidebar,
            Padding = new Padding(S(4), 0, 0, S(10))
        };

        var picIcon = new PictureBox
        {
            Size = new Size(S(32), S(32)),
            Location = new Point(S(4), S(4)),
            SizeMode = PictureBoxSizeMode.Zoom,
            Image = _appIcon?.ToBitmap()
        };

        var lblBrand = new Label
        {
            Text = "GameScreen",
            Location = new Point(S(44), S(2)),
            AutoSize = true,
            Font = new Font("Malgun Gothic", 10.5f, FontStyle.Bold),
            ForeColor = Theme.TextPrimary
        };

        var lblSub = new Label
        {
            Text = "Translator",
            Location = new Point(S(44), S(22)),
            AutoSize = true,
            Font = new Font("Malgun Gothic", 8.5f),
            ForeColor = Theme.TextMuted
        };

        brandBox.Controls.Add(picIcon);
        brandBox.Controls.Add(lblBrand);
        brandBox.Controls.Add(lblSub);

        // 네비게이션 메뉴
        var navStack = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            Padding = new Padding(0, S(12), 0, 0),
            BackColor = Theme.Sidebar
        };

        _navGeneral = MakeNavButton("번역 · 제어", () => SwitchPage(0));
        _navEngine = MakeNavButton("엔진 · OCR", () => SwitchPage(1));
        _navOverlay = MakeNavButton("오버레이 · 용어집", () => SwitchPage(2));

        navStack.Controls.Add(_navGeneral);
        navStack.Controls.Add(_navEngine);
        navStack.Controls.Add(_navOverlay);

        // 하단 단축키 안내 카드
        var shortcutCard = new CardPanel
        {
            Dock = DockStyle.Bottom,
            Height = S(78),
            FillColor = Color.FromArgb(24, 27, 34),
            BorderColor = Theme.BorderSubtle,
            Padding = new Padding(S(12), S(10), S(12), S(10))
        };

        var lblScTitle = new Label
        {
            Text = "단축키",
            Dock = DockStyle.Top,
            Height = S(18),
            Font = new Font("Malgun Gothic", 8f, FontStyle.Bold),
            ForeColor = Theme.TextMuted
        };

        var lblScKeys = new Label
        {
            Text = "Alt + T   번역 / 숨김\nAlt + C   강제 숨김",
            Dock = DockStyle.Fill,
            Font = new Font("Malgun Gothic", 8.5f),
            ForeColor = Theme.TextSecondary,
            Padding = new Padding(0, S(4), 0, 0)
        };

        shortcutCard.Controls.Add(lblScKeys);
        shortcutCard.Controls.Add(lblScTitle);

        panel.Controls.Add(shortcutCard);
        panel.Controls.Add(navStack);
        panel.Controls.Add(brandBox);

        return panel;
    }

    private SidebarNavButton MakeNavButton(string text, Action onClick)
    {
        var btn = new SidebarNavButton
        {
            Text = text,
            Size = new Size(S(174), S(38)),
            Margin = new Padding(0, 0, 0, S(4))
        };
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private Panel BuildGeneralPage()
    {
        var page = MakePageContainer();
        var stack = MakePageStack();

        stack.Controls.Add(MakePageHeader("번역 · 제어", "게임 플레이 중 Alt+T 한 번으로 화면을 즉시 번역합니다."));

        // 카드 1: 빠른 실행 & 캡처 모드
        var cardMode = MakeCard();
        var gridMode = MakeCardGrid(2);
        gridMode.Controls.Add(MakeFieldLabel("Alt+T 동작 모드", "전체 화면 또는 드래그한 부분만 번역"), 0, 0);

        _cboCaptureMode = MakeDarkCombo();
        _cboCaptureMode.Items.AddRange(new object[]
        {
            "전체 화면 번역",
            "부분 드래그 번역 (영역 선택)"
        });
        _cboCaptureMode.SelectedIndexChanged += (_, _) => SaveSettingsFromControls();
        gridMode.Controls.Add(_cboCaptureMode, 1, 0);

        // 액션 버튼 줄
        var btnRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0, S(12), 0, 0)
        };
        btnRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58));
        btnRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));

        _btnTranslateNow = new ModernButton
        {
            Text = "지금 화면 번역  (Alt+T)",
            IsPrimary = true,
            Dock = DockStyle.Fill,
            Height = S(42),
            Margin = new Padding(0, 0, S(10), 0)
        };
        _btnTranslateNow.Click += async (_, _) => await TranslateActiveScreenAsync();

        _btnHideOverlay = new ModernButton
        {
            Text = "오버레이 숨기기  (Alt+C)",
            IsPrimary = false,
            Dock = DockStyle.Fill,
            Height = S(42),
            Margin = Padding.Empty
        };
        _btnHideOverlay.Click += (_, _) =>
        {
            _overlayForm.HideOverlay();
            SetStatus("오버레이 숨김");
        };

        btnRow.Controls.Add(_btnTranslateNow, 0, 0);
        btnRow.Controls.Add(_btnHideOverlay, 1, 0);
        gridMode.Controls.Add(btnRow, 0, 1);
        gridMode.SetColumnSpan(btnRow, 2);

        cardMode.Controls.Add(gridMode);
        stack.Controls.Add(cardMode);

        // 카드 2: GitHub 게임 용어집
        var cardGlossary = MakeCard();
        var gridGlossary = MakeCardGrid(2);

        gridGlossary.Controls.Add(MakeSectionTitle("게임 용어집 (GitHub 동기화)"), 0, 0);
        gridGlossary.SetColumnSpan(gridGlossary.Controls[^1], 2);

        var packRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0, S(8), 0, 0)
        };
        packRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 66));
        packRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 34));

        _cboGlossaryPack = MakeDarkCombo();
        _cboGlossaryPack.Margin = new Padding(0, S(3), S(10), S(3));
        _cboGlossaryPack.SelectedIndexChanged += (_, _) => SaveSettingsFromControls();

        _btnSyncGlossary = new ModernButton
        {
            Text = "GitHub 용어집 받기",
            IsPrimary = false,
            Dock = DockStyle.Fill,
            Height = S(34),
            Margin = Padding.Empty
        };
        _btnSyncGlossary.Click += async (_, _) => await SyncGlossariesFromGitHubAsync();

        packRow.Controls.Add(_cboGlossaryPack, 0, 0);
        packRow.Controls.Add(_btnSyncGlossary, 1, 0);
        gridGlossary.Controls.Add(packRow, 0, 1);
        gridGlossary.SetColumnSpan(packRow, 2);

        cardGlossary.Controls.Add(gridGlossary);
        stack.Controls.Add(cardGlossary);

        // 팁 안내 카드
        var tipCard = new CardPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            FillColor = Color.FromArgb(21, 24, 30),
            BorderColor = Theme.BorderSubtle,
            Padding = new Padding(S(16), S(12), S(16), S(12)),
            Margin = new Padding(0, S(4), 0, 0)
        };
        var lblTip = new Label
        {
            Text = "팁 · 스팀 게임은 '테두리 없는 창 모드(Borderless)'에서 가장 자연스럽게 표시됩니다.\n창을 닫으면 트레이로 내려가며 게임 중에도 Alt+T가 계속 동작합니다.",
            Dock = DockStyle.Fill,
            AutoSize = true,
            Font = new Font("Malgun Gothic", 8.5f),
            ForeColor = Theme.TextMuted
        };
        tipCard.Controls.Add(lblTip);
        stack.Controls.Add(tipCard);

        page.Controls.Add(stack);
        return page;
    }

    private Panel BuildEnginePage()
    {
        var page = MakePageContainer();
        var stack = MakePageStack();

        stack.Controls.Add(MakePageHeader("엔진 · OCR", "상위 엔진 한도 초과나 오류 시 무료 Google 번역으로 자동 전환됩니다."));

        // 카드 1: 번역 엔진 & API 키
        var cardEngine = MakeCard();
        var grid = MakeCardGrid(5);

        grid.Controls.Add(MakeFieldLabel("번역 엔진", "품질·속도에 맞춰 선택"), 0, 0);
        _cboEngine = MakeDarkCombo();
        _cboEngine.Items.AddRange(new object[]
        {
            "Google 번역 (무료 · 키 불필요 · 즉시 사용)",
            "DeepL API (추천 · 최고 품질 · 월 50만자 무료)",
            "Gemini API (게임 문맥 · 용어집 최강)"
        });
        _cboEngine.SelectedIndexChanged += (_, _) =>
        {
            UpdateApiFieldStates();
            SaveSettingsFromControls();
        };
        grid.Controls.Add(_cboEngine, 1, 0);

        _lblEngineHint = new Label
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            Font = new Font("Malgun Gothic", 8.5f),
            ForeColor = Theme.TextSecondary,
            Margin = new Padding(0, S(2), 0, S(10))
        };
        grid.Controls.Add(_lblEngineHint, 0, 1);
        grid.SetColumnSpan(_lblEngineHint, 2);

        grid.Controls.Add(MakeFieldLabel("DeepL API 키", "Free(:fx) / Pro 자동 판별"), 0, 2);
        _txtDeepLKey = MakeDarkTextBox(isPassword: true, placeholder: "예: xxxxxxxx-xxxx:fx");
        _txtDeepLKey.Leave += (_, _) => SaveSettingsFromControls();
        grid.Controls.Add(_txtDeepLKey, 1, 2);

        grid.Controls.Add(MakeFieldLabel("Gemini API 키", "Google AI Studio 키"), 0, 3);
        _txtGeminiKey = MakeDarkTextBox(isPassword: true, placeholder: "AIza...");
        _txtGeminiKey.Leave += (_, _) => SaveSettingsFromControls();
        grid.Controls.Add(_txtGeminiKey, 1, 3);

        grid.Controls.Add(MakeFieldLabel("Gemini 모델", "기본값: gemini-2.5-flash"), 0, 4);
        _txtGeminiModel = MakeDarkTextBox(isPassword: false, placeholder: "gemini-2.5-flash");
        _txtGeminiModel.Leave += (_, _) => SaveSettingsFromControls();
        grid.Controls.Add(_txtGeminiModel, 1, 4);

        cardEngine.Controls.Add(grid);
        stack.Controls.Add(cardEngine);

        // 카드 2: OCR 설정
        var cardOcr = MakeCard();
        var gridOcr = MakeCardGrid(3);

        gridOcr.Controls.Add(MakeFieldLabel("OCR 엔진", "도트·게임 폰트는 RapidOCR 추천"), 0, 0);
        _cboOcrEngine = MakeDarkCombo();
        _cboOcrEngine.Items.AddRange(new object[]
        {
            "RapidOCR (추천 · 도트/게임 폰트 고인식 · 영어)",
            "Windows 내장 OCR (초고속 · 일본어/중국어 지원)"
        });
        _cboOcrEngine.SelectedIndexChanged += (_, _) => SaveSettingsFromControls();
        gridOcr.Controls.Add(_cboOcrEngine, 1, 0);

        gridOcr.Controls.Add(MakeFieldLabel("게임 원문 언어", "일본어/중국어는 Windows OCR 자동 사용"), 0, 1);
        _cboSourceLang = MakeDarkCombo();
        foreach (var lang in WindowsOcrService.GetAvailableLanguages())
            _cboSourceLang.Items.Add(lang);
        _cboSourceLang.SelectedIndexChanged += (_, _) => SaveSettingsFromControls();
        gridOcr.Controls.Add(_cboSourceLang, 1, 1);

        gridOcr.Controls.Add(MakeFieldLabel("OCR 인식률 부스터", "Windows OCR 사용 시 2배 확대 + 대비 강화"), 0, 2);
        _tglOcrBoost = MakeToggle();
        _tglOcrBoost.CheckedChanged += (_, _) => SaveSettingsFromControls();
        gridOcr.Controls.Add(_tglOcrBoost, 1, 2);

        cardOcr.Controls.Add(gridOcr);
        stack.Controls.Add(cardOcr);

        page.Controls.Add(stack);
        return page;
    }

    private Panel BuildOverlayPage()
    {
        var page = MakePageContainer();
        var stack = MakePageStack();

        stack.Controls.Add(MakePageHeader("오버레이 · 용어집", "게임 화면에 자연스럽게 녹아들도록 색상·폰트·배너를 조정합니다."));

        // 카드 1: 표시 스타일
        var cardStyle = MakeCard();
        var gridStyle = MakeCardGrid(5);

        gridStyle.Controls.Add(MakeFieldLabel("배경 불투명도", "100% 권장 (원문 겹침 방지)"), 0, 0);
        var sliderRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0, S(4), 0, S(4))
        };
        sliderRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        sliderRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(50)));

        _sldOpacity = new ModernSlider { Dock = DockStyle.Fill, Minimum = 180, Maximum = 255, Height = S(28) };
        _lblOpacityVal = new Label
        {
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleRight,
            ForeColor = Theme.TextPrimary,
            Font = new Font("Malgun Gothic", 9f, FontStyle.Bold)
        };
        _sldOpacity.ValueChanged += (_, _) =>
        {
            _lblOpacityVal.Text = $"{(int)Math.Round(_sldOpacity.Value / 255.0 * 100)}%";
            SaveSettingsFromControls();
        };
        sliderRow.Controls.Add(_sldOpacity, 0, 0);
        sliderRow.Controls.Add(_lblOpacityVal, 1, 0);
        gridStyle.Controls.Add(sliderRow, 1, 0);

        gridStyle.Controls.Add(MakeFieldLabel("한글 폰트", "게임 분위기에 맞는 서체 선택"), 0, 1);
        var fontRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0, S(6), 0, S(4))
        };
        fontRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 46));
        fontRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 54));

        _cboFontFamily = MakeDarkCombo();
        _cboFontFamily.Margin = new Padding(0, S(2), S(10), S(2));
        _cboFontFamily.Items.AddRange(new object[] { "Malgun Gothic", "Batang", "Gungsuh", "Gulim", "Dotum" });
        _cboFontFamily.SelectedIndexChanged += (_, _) =>
        {
            UpdateFontPreview();
            SaveSettingsFromControls();
        };

        _lblFontPreview = new Label
        {
            Text = "퀘스트: 왕의 그림자",
            Dock = DockStyle.Fill,
            Height = S(30),
            TextAlign = ContentAlignment.MiddleCenter,
            BackColor = Theme.InputBg,
            ForeColor = Theme.TextPrimary,
            BorderStyle = BorderStyle.FixedSingle,
            Margin = new Padding(0, S(2), 0, S(2)),
            AutoEllipsis = true
        };

        fontRow.Controls.Add(_cboFontFamily, 0, 0);
        fontRow.Controls.Add(_lblFontPreview, 1, 0);
        gridStyle.Controls.Add(fontRow, 1, 1);

        gridStyle.Controls.Add(MakeFieldLabel("글자 배율 / 자동숨김", "자동숨김 0초 = Alt+T 수동 토글"), 0, 2);
        var numRow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            WrapContents = false,
            Margin = new Padding(0, S(4), 0, S(4))
        };
        _numFontScale = MakeDarkNumeric(0.70m, 1.60m, 1.00m, 0.05m, 2, S(86));
        _numFontScale.ValueChanged += (_, _) => SaveSettingsFromControls();

        var lblSec = new Label
        {
            Text = "자동 숨김(초):",
            AutoSize = true,
            ForeColor = Theme.TextSecondary,
            Margin = new Padding(S(16), S(5), S(6), 0)
        };
        _numAutoHide = MakeDarkNumeric(0, 60, 0, 1, 0, S(72));
        _numAutoHide.ValueChanged += (_, _) => SaveSettingsFromControls();

        numRow.Controls.Add(_numFontScale);
        numRow.Controls.Add(lblSec);
        numRow.Controls.Add(_numAutoHide);
        gridStyle.Controls.Add(numRow, 1, 2);

        gridStyle.Controls.Add(MakeFieldLabel("원본 색상 자동 매칭", "게임 배경·글자색을 그대로 추출해 적용"), 0, 3);
        _tglAutoColor = MakeToggle();
        _tglAutoColor.CheckedChanged += (_, _) => SaveSettingsFromControls();
        gridStyle.Controls.Add(_tglAutoColor, 1, 3);

        gridStyle.Controls.Add(MakeFieldLabel("상단 배너 자동 숨김", "번역 완료 2.5초 후 상단 배너만 제거"), 0, 4);
        _tglAutoHideBanner = MakeToggle();
        _tglAutoHideBanner.CheckedChanged += (_, _) => SaveSettingsFromControls();
        gridStyle.Controls.Add(_tglAutoHideBanner, 1, 4);

        cardStyle.Controls.Add(gridStyle);
        stack.Controls.Add(cardStyle);

        // 카드 2: 개인 추가 용어집
        var cardManual = MakeCard();
        var gridManual = MakeCardGrid(2);
        gridManual.Controls.Add(MakeSectionTitle("추가 용어집 (선택 · 한 줄에 원문=번역)"), 0, 0);
        gridManual.SetColumnSpan(gridManual.Controls[^1], 2);

        _txtGlossary = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            Height = S(86),
            ScrollBars = ScrollBars.Vertical,
            BackColor = Theme.InputBg,
            ForeColor = Theme.TextPrimary,
            BorderStyle = BorderStyle.FixedSingle,
            Margin = new Padding(0, S(8), 0, 0),
            PlaceholderText = "Bonfire=화톳불\nEstus Flask=에스트 병"
        };
        _txtGlossary.Leave += (_, _) => SaveSettingsFromControls();
        gridManual.Controls.Add(_txtGlossary, 0, 1);
        gridManual.SetColumnSpan(_txtGlossary, 2);

        cardManual.Controls.Add(gridManual);
        stack.Controls.Add(cardManual);

        page.Controls.Add(stack);
        return page;
    }

    private Panel BuildStatusBar()
    {
        var bar = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(14, 15, 18),
            Padding = new Padding(S(14), 0, S(14), 0)
        };
        bar.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.BorderSubtle, 1f);
            e.Graphics.DrawLine(pen, 0, 0, bar.Width, 0);
        };

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 1,
            BackColor = Color.Transparent
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(18)));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(96)));

        _lblStatusDot = new Label
        {
            Text = "●",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = Theme.Success,
            Font = new Font("Malgun Gothic", 8f)
        };

        _lblStatus = new Label
        {
            Text = "준비 완료",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = Theme.TextSecondary,
            Font = new Font("Malgun Gothic", 8.5f),
            AutoEllipsis = true
        };

        var btnCache = new ModernButton
        {
            Text = "캐시 비우기",
            Dock = DockStyle.Fill,
            Font = new Font("Malgun Gothic", 8.2f),
            Margin = new Padding(S(6), S(6), 0, S(6)),
            CornerRadius = 6
        };
        btnCache.Click += (_, _) =>
        {
            _translationService.ClearCache();
            SetStatus("번역 캐시를 비웠습니다.");
        };

        layout.Controls.Add(_lblStatusDot, 0, 0);
        layout.Controls.Add(_lblStatus, 1, 0);
        layout.Controls.Add(btnCache, 2, 0);
        bar.Controls.Add(layout);

        return bar;
    }

    private void SwitchPage(int index)
    {
        _pageGeneral.Visible = index == 0;
        _pageEngine.Visible = index == 1;
        _pageOverlay.Visible = index == 2;

        _navGeneral.Selected = index == 0;
        _navEngine.Selected = index == 1;
        _navOverlay.Selected = index == 2;
    }

    private Panel MakePageContainer() => new()
    {
        Dock = DockStyle.Fill,
        BackColor = Theme.Canvas,
        AutoScroll = true,
        Visible = false
    };

    private TableLayoutPanel MakePageStack()
    {
        var stack = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 1,
            BackColor = Theme.Canvas,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        stack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        return stack;
    }

    private Panel MakePageHeader(string title, string subtitle)
    {
        var p = new Panel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            BackColor = Theme.Canvas,
            Margin = new Padding(0, 0, 0, S(14))
        };

        var lblTitle = new Label
        {
            Text = title,
            Dock = DockStyle.Top,
            AutoSize = true,
            Font = new Font("Malgun Gothic", 14f, FontStyle.Bold),
            ForeColor = Theme.TextPrimary
        };

        var lblSub = new Label
        {
            Text = subtitle,
            Dock = DockStyle.Top,
            AutoSize = true,
            Font = new Font("Malgun Gothic", 8.8f),
            ForeColor = Theme.TextMuted,
            Padding = new Padding(0, S(3), 0, 0)
        };

        p.Controls.Add(lblSub);
        p.Controls.Add(lblTitle);
        return p;
    }

    private CardPanel MakeCard() => new()
    {
        Dock = DockStyle.Top,
        AutoSize = true,
        Padding = new Padding(S(18), S(14), S(18), S(14)),
        Margin = new Padding(0, 0, 0, S(12))
    };

    private TableLayoutPanel MakeCardGrid(int rows)
    {
        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 2,
            RowCount = rows,
            BackColor = Theme.Surface,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(215)));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < rows; i++)
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        return grid;
    }

    private Panel MakeFieldLabel(string title, string desc)
    {
        var p = new Panel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            BackColor = Theme.Surface,
            Margin = new Padding(0, S(6), S(12), S(6))
        };

        var l1 = new Label
        {
            Text = title,
            Dock = DockStyle.Top,
            AutoSize = true,
            Font = new Font("Malgun Gothic", 9.2f, FontStyle.Bold),
            ForeColor = Theme.TextPrimary
        };
        var l2 = new Label
        {
            Text = desc,
            Dock = DockStyle.Top,
            AutoSize = true,
            Font = new Font("Malgun Gothic", 8f),
            ForeColor = Theme.TextMuted,
            Padding = new Padding(0, S(2), 0, 0)
        };

        p.Controls.Add(l2);
        p.Controls.Add(l1);
        return p;
    }

    private Label MakeSectionTitle(string text) => new()
    {
        Text = text,
        Dock = DockStyle.Fill,
        AutoSize = true,
        Font = new Font("Malgun Gothic", 9.5f, FontStyle.Bold),
        ForeColor = Theme.TextPrimary,
        Margin = new Padding(0, 0, 0, S(2))
    };

    private DarkComboBox MakeDarkCombo() => new()
    {
        Dock = DockStyle.Fill,
        ItemHeight = S(24),
        Margin = new Padding(0, S(8), 0, S(6))
    };

    private TextBox MakeDarkTextBox(bool isPassword, string placeholder) => new()
    {
        Dock = DockStyle.Fill,
        UseSystemPasswordChar = isPassword,
        BackColor = Theme.InputBg,
        ForeColor = Theme.TextPrimary,
        BorderStyle = BorderStyle.FixedSingle,
        PlaceholderText = placeholder,
        Margin = new Padding(0, S(8), 0, S(6))
    };

    private ModernToggle MakeToggle() => new()
    {
        Dock = DockStyle.Fill,
        Height = S(32),
        Margin = new Padding(0, S(6), 0, S(6))
    };

    private NumericUpDown MakeDarkNumeric(decimal min, decimal max, decimal val, decimal inc, int decimals, int width) => new()
    {
        Minimum = min,
        Maximum = max,
        Value = val,
        Increment = inc,
        DecimalPlaces = decimals,
        Width = width,
        BackColor = Theme.InputBg,
        ForeColor = Theme.TextPrimary,
        BorderStyle = BorderStyle.FixedSingle
    };

    private void InitializeTrayIcon()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("설정 창 열기", null, (_, _) => ShowMainWindow());
        menu.Items.Add("화면 번역 / 숨김 (Alt+T)", null, async (_, _) => await TranslateActiveScreenAsync());
        menu.Items.Add("오버레이 숨기기 (Alt+C)", null, (_, _) => _overlayForm.HideOverlay());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("완전 종료", null, (_, _) =>
        {
            _allowClose = true;
            Close();
        });

        _trayIcon = new NotifyIcon
        {
            Icon = _appIcon ?? SystemIcons.Application,
            Text = "GameScreenTranslator (Alt+T 번역/숨김)",
            ContextMenuStrip = menu,
            Visible = true
        };
        _trayIcon.DoubleClick += (_, _) => ShowMainWindow();
    }

    private void ShowMainWindow()
    {
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
    }

    private void LoadSettingsIntoControls()
    {
        _isLoadingSettings = true;
        try
        {
            _cboCaptureMode.SelectedIndex = (int)_settings.CaptureMode;
            _tglAutoHideBanner.Checked = _settings.AutoHideTopBanner;
            _cboEngine.SelectedIndex = (int)_settings.Engine;
            _cboOcrEngine.SelectedIndex = (int)_settings.OcrEngine;
            _txtDeepLKey.Text = _settings.DeepLApiKey;
            _txtGeminiKey.Text = _settings.GeminiApiKey;
            _txtGeminiModel.Text = string.IsNullOrWhiteSpace(_settings.GeminiModel)
                ? "gemini-2.5-flash"
                : _settings.GeminiModel;

            if (_cboSourceLang.Items.Count > 0)
            {
                var matched = _cboSourceLang.Items
                    .OfType<OcrLanguageOption>()
                    .FirstOrDefault(x => x.LanguageTag.Equals(_settings.SourceLanguageTag, StringComparison.OrdinalIgnoreCase))
                    ?? _cboSourceLang.Items
                        .OfType<OcrLanguageOption>()
                        .FirstOrDefault(x => x.LanguageTag.StartsWith("en", StringComparison.OrdinalIgnoreCase))
                    ?? (OcrLanguageOption)_cboSourceLang.Items[0]!;

                _cboSourceLang.SelectedItem = matched;
            }

            var alpha = _settings.OverlayBackgroundAlpha < 180 ? 255 : _settings.OverlayBackgroundAlpha;
            _sldOpacity.Value = Math.Clamp(alpha, _sldOpacity.Minimum, _sldOpacity.Maximum);
            _lblOpacityVal.Text = $"{(int)Math.Round(_sldOpacity.Value / 255.0 * 100)}%";
            _numFontScale.Value = Math.Clamp((decimal)_settings.FontScale, _numFontScale.Minimum, _numFontScale.Maximum);
            _numAutoHide.Value = Math.Clamp(_settings.AutoHideSeconds, (int)_numAutoHide.Minimum, (int)_numAutoHide.Maximum);
            _tglOcrBoost.Checked = _settings.EnableOcrBoost;

            var fontIdx = _cboFontFamily.Items.IndexOf(_settings.OverlayFontFamily);
            _cboFontFamily.SelectedIndex = fontIdx >= 0 ? fontIdx : 0;
            UpdateFontPreview();
            _tglAutoColor.Checked = _settings.AutoMatchColors;
            RefreshGlossaryDropdown(_settings.SelectedGlossaryFile);
            _txtGlossary.Text = _settings.GlossaryText;

            UpdateApiFieldStates();
        }
        finally
        {
            _isLoadingSettings = false;
        }
    }

    private void SaveSettingsFromControls()
    {
        if (_isLoadingSettings)
            return;

        _settings.CaptureMode = (CaptureModeType)Math.Max(0, _cboCaptureMode.SelectedIndex);
        _settings.AutoHideTopBanner = _tglAutoHideBanner.Checked;
        _settings.Engine = (TranslationEngineType)Math.Max(0, _cboEngine.SelectedIndex);
        _settings.OcrEngine = (OcrEngineType)Math.Max(0, _cboOcrEngine.SelectedIndex);
        _settings.DeepLApiKey = _txtDeepLKey.Text.Trim();
        _settings.GeminiApiKey = _txtGeminiKey.Text.Trim();
        _settings.GeminiModel = string.IsNullOrWhiteSpace(_txtGeminiModel.Text)
            ? "gemini-2.5-flash"
            : _txtGeminiModel.Text.Trim();

        if (_cboSourceLang.SelectedItem is OcrLanguageOption langOpt)
            _settings.SourceLanguageTag = langOpt.LanguageTag;

        _settings.OverlayBackgroundAlpha = _sldOpacity.Value;
        _settings.FontScale = (float)_numFontScale.Value;
        _settings.AutoHideSeconds = (int)_numAutoHide.Value;
        _settings.EnableOcrBoost = _tglOcrBoost.Checked;
        _settings.OverlayFontFamily = _cboFontFamily.SelectedItem?.ToString() ?? "Malgun Gothic";
        _settings.AutoMatchColors = _tglAutoColor.Checked;
        if (_cboGlossaryPack.SelectedItem is GlossaryPack pack)
            _settings.SelectedGlossaryFile = pack.FileName;
        _settings.GlossaryText = _txtGlossary.Text;

        SettingsService.Save(_settings);
    }

    private void UpdateFontPreview()
    {
        if (_lblFontPreview is null)
            return;

        var family = _cboFontFamily.SelectedItem?.ToString() ?? "Malgun Gothic";
        var oldFont = _lblFontPreview.Font;
        try
        {
            _lblFontPreview.Font = new Font(family, 10f, FontStyle.Bold);
        }
        catch
        {
            _lblFontPreview.Font = new Font("Malgun Gothic", 10f, FontStyle.Bold);
        }

        if (oldFont is not null && !ReferenceEquals(oldFont, Font))
            oldFont.Dispose();
    }

    private void UpdateApiFieldStates()
    {
        var engine = (TranslationEngineType)Math.Max(0, _cboEngine.SelectedIndex);
        _txtDeepLKey.Enabled = engine == TranslationEngineType.DeepL;
        _txtGeminiKey.Enabled = engine == TranslationEngineType.Gemini;
        _txtGeminiModel.Enabled = engine == TranslationEngineType.Gemini;

        _lblEngineHint.Text = engine switch
        {
            TranslationEngineType.DeepL => "품질 ★★★★☆ · 0.4~0.9초 · 월 50만자 무료 (한도 초과·오류 시 무료 번역 자동 교체)",
            TranslationEngineType.Gemini => "품질 ★★★★★ · 1~2.5초 · 게임 문맥·용어집 최강 (한도 초과·오류 시 자동 교체)",
            _ => "품질 ★★★☆☆ · 0.3~0.7초 · API 키 없이 무료로 즉시 사용 가능"
        };
    }

    private void RefreshGlossaryDropdown(string? selectedFileName)
    {
        var prevLoading = _isLoadingSettings;
        _isLoadingSettings = true;
        try
        {
            var packs = _glossaryService.LoadLocalPacks();
            _cboGlossaryPack.Items.Clear();
            foreach (var p in packs)
                _cboGlossaryPack.Items.Add(p);

            var matched = packs.FirstOrDefault(p =>
                !string.IsNullOrEmpty(selectedFileName)
                && p.FileName.Equals(selectedFileName, StringComparison.OrdinalIgnoreCase))
                ?? packs[0];

            _cboGlossaryPack.SelectedItem = matched;
        }
        finally
        {
            _isLoadingSettings = prevLoading;
        }
    }

    private async Task SyncGlossariesFromGitHubAsync()
    {
        _btnSyncGlossary.Enabled = false;
        var prevText = _btnSyncGlossary.Text;
        _btnSyncGlossary.Text = "받는 중...";
        SetStatus($"GitHub({_settings.GlossaryRepo})에서 용어집 동기화 중...");

        try
        {
            var count = await _glossaryService.DownloadFromGitHubAsync(_settings.GlossaryRepo);
            RefreshGlossaryDropdown(_settings.SelectedGlossaryFile);
            SaveSettingsFromControls();
            SetStatus(count > 0
                ? $"GitHub 용어집 {count}개 동기화 완료 · 드롭다운에서 게임을 선택하세요."
                : "GitHub glossaries 폴더에 등록된 .json 파일이 없습니다.");
        }
        catch (Exception ex)
        {
            SetStatus($"용어집 다운로드 실패: {ex.Message}", isError: true);
        }
        finally
        {
            _btnSyncGlossary.Text = prevText;
            _btnSyncGlossary.Enabled = true;
        }
    }

    private async Task TranslateActiveScreenAsync()
    {
        if (_isTranslating)
            return;

        _isTranslating = true;
        SaveSettingsFromControls();

        var sw = Stopwatch.StartNew();
        Rectangle capturedBounds = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);

        try
        {
            _overlayForm.HideOverlay();
            await Task.Delay(35);

            using var capture = ScreenCaptureService.CaptureActiveMonitor();
            capturedBounds = capture.MonitorBounds;

            Bitmap? regionBitmap = null;
            Point offset = Point.Empty;

            if (_settings.CaptureMode == CaptureModeType.RegionDrag)
            {
                using var selector = new RegionSelectForm(capture.Image, capture.MonitorBounds);
                if (selector.ShowDialog() != DialogResult.OK)
                {
                    SetStatus("부분 영역 선택을 취소했습니다.");
                    return;
                }

                regionBitmap = ScreenCaptureService.CropRegion(capture.Image, selector.SelectedRegion);
                offset = selector.SelectedRegion.Location;
                sw.Restart();
            }

            try
            {
                var targetImage = regionBitmap ?? capture.Image;

                _overlayForm.ShowStatusBanner(capture.MonitorBounds, "화면 글자 인식 및 번역 중...");
                bool useRapidOcr = _settings.OcrEngine == OcrEngineType.RapidOcr
                                   && RapidOcrService.SupportsLanguage(_settings.SourceLanguageTag);
                SetStatus(useRapidOcr
                    ? "화면 캡처 완료 · RapidOCR 인식 중..."
                    : "화면 캡처 완료 · Windows OCR 인식 중...");

                var blocks = useRapidOcr
                    ? await _rapidOcrService.RecognizeBlocksAsync(targetImage)
                    : await _ocrService.RecognizeBlocksAsync(
                        targetImage,
                        _settings.SourceLanguageTag,
                        _settings.EnableOcrBoost);

                if (blocks.Count == 0)
                {
                    _overlayForm.ShowStatusBanner(capture.MonitorBounds, "번역할 외국어 텍스트를 찾지 못했습니다. (Alt+T 숨기기)", isError: false, autoHideSeconds: 4);
                    SetStatus("인식된 외국어 텍스트가 없습니다. OCR 언어를 확인해 주세요.");
                    return;
                }

                if (_settings.AutoMatchColors)
                {
                    ColorSamplingService.SampleBlockColors(targetImage, blocks);
                }

                if (!offset.IsEmpty)
                {
                    foreach (var b in blocks)
                    {
                        b.Bounds = new Rectangle(
                            b.Bounds.X + offset.X,
                            b.Bounds.Y + offset.Y,
                            b.Bounds.Width,
                            b.Bounds.Height);
                    }
                }

                var packTerms = _glossaryService.LoadTermsForFile(_settings.SelectedGlossaryFile);

                SetStatus($"{blocks.Count}개 영역 인식 완료 · 번역 중...");
                var runInfo = await _translationService.TranslateBlocksAsync(blocks, _settings, packTerms);

                sw.Stop();
                var banner = runInfo.UsedFallback && !string.IsNullOrWhiteSpace(runInfo.FallbackNotice)
                    ? $"{runInfo.FallbackNotice} ({blocks.Count}개 · {sw.Elapsed.TotalSeconds:0.0}초)  |  Alt+T 숨기기"
                    : $"번역 완료 [{runInfo.UsedEngineName}] ({blocks.Count}개 · {sw.Elapsed.TotalSeconds:0.0}초)  |  Alt+T 숨기기";

                _overlayForm.ShowTranslations(
                    capture.MonitorBounds,
                    blocks,
                    _settings.OverlayBackgroundAlpha,
                    _settings.FontScale,
                    _settings.AutoMatchColors,
                    _settings.OverlayFontFamily,
                    banner,
                    _settings.AutoHideTopBanner,
                    _settings.AutoHideSeconds);

                var statusPrefix = runInfo.UsedFallback && !string.IsNullOrWhiteSpace(runInfo.FallbackNotice)
                    ? $"자동 교체 ({runInfo.FallbackNotice})"
                    : $"완료 [{runInfo.UsedEngineName}]";
                SetStatus($"{statusPrefix} · {blocks.Count}개 영역 ({sw.Elapsed.TotalSeconds:0.0}초, 캐시 {_translationService.CacheCount}건)");
            }
            finally
            {
                regionBitmap?.Dispose();
            }
        }
        catch (Exception ex)
        {
            _overlayForm.ShowStatusBanner(capturedBounds, $"번역 실패: {ex.Message}", isError: true, autoHideSeconds: 6);
            SetStatus($"오류: {ex.Message}", isError: true);
        }
        finally
        {
            _isTranslating = false;
        }
    }

    private void SetStatus(string text, bool isError = false)
    {
        if (InvokeRequired)
        {
            BeginInvoke(() => SetStatus(text, isError));
            return;
        }

        _lblStatus.Text = text;
        _lblStatusDot.ForeColor = isError ? Theme.Danger : Theme.Success;
        _lblStatus.ForeColor = isError ? Theme.Danger : Theme.TextSecondary;
    }
}
