using System.Diagnostics;
using System.Drawing;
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
    private readonly GlossaryPackService _glossaryService = new();
    private readonly CachedTranslationService _translationService = new();
    private readonly TranslationOverlayForm _overlayForm = new();
    private GlobalHotkeyManager? _hotkeyManager;
    private NotifyIcon? _trayIcon;
    private Icon? _appIcon;
    private bool _isTranslating;
    private bool _isLoadingSettings;
    private bool _allowClose;

    private ComboBox _cboCaptureMode = null!;
    private CheckBox _chkAutoHideBanner = null!;
    private ComboBox _cboEngine = null!;
    private Label _lblEngineHint = null!;
    private TextBox _txtDeepLKey = null!;
    private TextBox _txtGeminiKey = null!;
    private TextBox _txtGeminiModel = null!;
    private ComboBox _cboSourceLang = null!;
    private CheckBox _chkOcrBoost = null!;
    private TrackBar _trkOpacity = null!;
    private Label _lblOpacityVal = null!;
    private NumericUpDown _numFontScale = null!;
    private NumericUpDown _numAutoHide = null!;
    private ComboBox _cboFontFamily = null!;
    private CheckBox _chkAutoColor = null!;
    private ComboBox _cboGlossaryPack = null!;
    private Button _btnSyncGlossary = null!;
    private TextBox _txtGlossary = null!;
    private Label _lblStatus = null!;
    private Button _btnTranslateNow = null!;
    private Button _btnHideOverlay = null!;

    public MainForm()
    {
        _settings = SettingsService.Load();
        _appIcon = LoadAppIcon();
        Icon = _appIcon;
        InitializeUi();
        InitializeTrayIcon();
        LoadSettingsIntoControls();
    }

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
            // fallback below
        }

        return Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        _hotkeyManager?.Dispose();
        _hotkeyManager = new GlobalHotkeyManager(Handle);

        var ok1 = _hotkeyManager.Register(HotkeyTranslateId, GlobalHotkeyManager.KeyModifiers.Alt, Keys.T);
        var ok2 = _hotkeyManager.Register(HotkeyHideId, GlobalHotkeyManager.KeyModifiers.Alt, Keys.C);

        if (!ok1 || !ok2)
        {
            SetStatus("일부 전역 단축키(Alt+T / Alt+C) 등록에 실패했습니다. 다른 프로그램과 충돌할 수 있습니다.", isError: true);
        }
        else
        {
            SetStatus("대기 중 — 게임 화면에서 Alt+T (번역 표시 / 숨기기 토글)");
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
                    SetStatus("오버레이를 숨겼습니다. (Alt+T로 다시 번역)");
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
                SetStatus("오버레이를 숨겼습니다. (Alt+T로 다시 번역)");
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
        _trayIcon?.Dispose();
        _appIcon?.Dispose();
        base.OnFormClosing(e);
    }

    private int S(int logicalPx) => LogicalToDeviceUnits(logicalPx);

    private void InitializeUi()
    {
        AutoScaleMode = AutoScaleMode.None; // 수동 LogicalToDeviceUnits(DeviceDpi)로 정밀 스케일링
        Text = "GameScreenTranslator — 스팀 게임 전체화면 번역기";
        ClientSize = new Size(S(760), S(780));
        MinimumSize = new Size(S(700), S(720));
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(24, 26, 33);
        ForeColor = Color.FromArgb(238, 242, 248);
        Font = new Font("Malgun Gothic", 9.5f);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(S(20), S(16), S(20), S(16)),
            ColumnCount = 2,
            RowCount = 14
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(175)));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));      // 0: 헤더
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));      // 1: Alt+T 번역 모드 & 배너 숨김
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));      // 2: 엔진
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));      // 3: DeepL
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));      // 4: Gemini Key
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));      // 5: Gemini Model
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));      // 6: OCR 언어 & OCR 부스터
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));      // 7: 투명도
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));      // 8: 배율/자동숨김
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));      // 9: 폰트 & 원본색 매칭
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));      // 10: GitHub 게임 용어집
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));  // 11: 수동 추가 용어집
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));      // 12: 액션 버튼
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));      // 13: 상태바

        // 0: 헤더
        var header = new Label
        {
            Text = "단축키:  Alt + T  (화면 번역 ↔ 숨기기 토글)   |   Alt + C (강제 숨기기)",
            Dock = DockStyle.Fill,
            MinimumSize = new Size(0, S(38)),
            Padding = new Padding(S(10), S(8), S(10), S(8)),
            TextAlign = ContentAlignment.MiddleCenter,
            BackColor = Color.FromArgb(35, 44, 66),
            ForeColor = Color.FromArgb(148, 200, 255),
            Font = new Font("Malgun Gothic", 9.5f, FontStyle.Bold),
            Margin = new Padding(0, 0, 0, S(12))
        };
        root.Controls.Add(header, 0, 0);
        root.SetColumnSpan(header, 2);

        // 1: Alt+T 번역 모드 & 상단 배너 자동 숨김
        root.Controls.Add(MakeLabel("Alt+T 번역 모드"), 0, 1);
        var modePanel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0, S(5), 0, S(5))
        };
        modePanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        modePanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));

        _cboCaptureMode = new ComboBox
        {
            Dock = DockStyle.Fill,
            DropDownStyle = ComboBoxStyle.DropDownList,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(36, 39, 49),
            ForeColor = Color.White,
            Margin = new Padding(0, 0, S(12), 0)
        };
        _cboCaptureMode.Items.AddRange(new object[]
        {
            "전체 화면 번역",
            "부분 드래그 번역 (영역 선택)"
        });
        _cboCaptureMode.SelectedIndexChanged += (_, _) => SaveSettingsFromControls();

        _chkAutoHideBanner = new CheckBox
        {
            Text = "상단 배너 자동 숨김 (2.5초)",
            Dock = DockStyle.Fill,
            AutoSize = true,
            ForeColor = Color.FromArgb(215, 226, 244),
            Margin = new Padding(0, S(3), 0, 0)
        };
        _chkAutoHideBanner.CheckedChanged += (_, _) => SaveSettingsFromControls();

        modePanel.Controls.Add(_cboCaptureMode, 0, 0);
        modePanel.Controls.Add(_chkAutoHideBanner, 1, 0);
        root.Controls.Add(modePanel, 1, 1);

        // 2: 번역 엔진 + 자동 폴백 한 줄 설명
        root.Controls.Add(MakeLabel("번역 엔진", topAligned: true), 0, 2);
        var enginePanel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 1,
            RowCount = 2,
            Margin = new Padding(0, S(5), 0, S(4))
        };
        enginePanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        enginePanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        enginePanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        _cboEngine = new ComboBox
        {
            Dock = DockStyle.Fill,
            DropDownStyle = ComboBoxStyle.DropDownList,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(36, 39, 49),
            ForeColor = Color.White,
            Margin = new Padding(0)
        };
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

        _lblEngineHint = new Label
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ForeColor = Color.FromArgb(145, 165, 198),
            Font = new Font("Malgun Gothic", 8.5f),
            Margin = new Padding(2, S(4), 0, 0)
        };

        enginePanel.Controls.Add(_cboEngine, 0, 0);
        enginePanel.Controls.Add(_lblEngineHint, 0, 1);
        root.Controls.Add(enginePanel, 1, 2);

        // 3: DeepL Key
        root.Controls.Add(MakeLabel("DeepL API 키"), 0, 3);
        _txtDeepLKey = MakeTextBox(isPassword: true, placeholder: "DeepL Free/Pro API 키 (예: xxxxxxxx:fx)");
        _txtDeepLKey.Leave += (_, _) => SaveSettingsFromControls();
        root.Controls.Add(_txtDeepLKey, 1, 3);

        // 4: Gemini Key
        root.Controls.Add(MakeLabel("Gemini API 키"), 0, 4);
        _txtGeminiKey = MakeTextBox(isPassword: true, placeholder: "Google AI Studio API 키");
        _txtGeminiKey.Leave += (_, _) => SaveSettingsFromControls();
        root.Controls.Add(_txtGeminiKey, 1, 4);

        // 5: Gemini Model
        root.Controls.Add(MakeLabel("Gemini 모델"), 0, 5);
        _txtGeminiModel = MakeTextBox(isPassword: false, placeholder: "gemini-2.5-flash");
        _txtGeminiModel.Leave += (_, _) => SaveSettingsFromControls();
        root.Controls.Add(_txtGeminiModel, 1, 5);

        // 6: OCR 원문 언어 & 인식률 부스터
        root.Controls.Add(MakeLabel("게임 원문 언어 (OCR)"), 0, 6);
        var ocrPanel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0, S(5), 0, S(5))
        };
        ocrPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        ocrPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));

        _cboSourceLang = new ComboBox
        {
            Dock = DockStyle.Fill,
            DropDownStyle = ComboBoxStyle.DropDownList,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(36, 39, 49),
            ForeColor = Color.White,
            Margin = new Padding(0, 0, S(12), 0)
        };
        foreach (var lang in WindowsOcrService.GetAvailableLanguages())
        {
            _cboSourceLang.Items.Add(lang);
        }
        _cboSourceLang.SelectedIndexChanged += (_, _) => SaveSettingsFromControls();

        _chkOcrBoost = new CheckBox
        {
            Text = "OCR 인식률 부스터 (2배·대비)",
            Dock = DockStyle.Fill,
            AutoSize = true,
            ForeColor = Color.FromArgb(215, 226, 244),
            Margin = new Padding(0, S(3), 0, 0)
        };
        _chkOcrBoost.CheckedChanged += (_, _) => SaveSettingsFromControls();

        ocrPanel.Controls.Add(_cboSourceLang, 0, 0);
        ocrPanel.Controls.Add(_chkOcrBoost, 1, 0);
        root.Controls.Add(ocrPanel, 1, 6);

        // 7: 배경 불투명도
        root.Controls.Add(MakeLabel("오버레이 배경 진하기"), 0, 7);
        var opacityPanel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0, S(4), 0, S(4))
        };
        opacityPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        opacityPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(60)));
        _trkOpacity = new TrackBar
        {
            Dock = DockStyle.Fill,
            Minimum = 180,
            Maximum = 255,
            TickFrequency = 15,
            AutoSize = false,
            Height = S(32)
        };
        _lblOpacityVal = new Label
        {
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleRight,
            ForeColor = Color.FromArgb(200, 215, 240)
        };
        _trkOpacity.ValueChanged += (_, _) =>
        {
            _lblOpacityVal.Text = $"{(int)(_trkOpacity.Value / 255.0 * 100)}%";
            SaveSettingsFromControls();
        };
        opacityPanel.Controls.Add(_trkOpacity, 0, 0);
        opacityPanel.Controls.Add(_lblOpacityVal, 1, 0);
        root.Controls.Add(opacityPanel, 1, 7);

        // 8: 글자 배율 & 자동 숨김
        root.Controls.Add(MakeLabel("글자 배율 / 자동숨김"), 0, 8);
        var tunePanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            WrapContents = false,
            Margin = new Padding(0, S(5), 0, S(5))
        };
        _numFontScale = new NumericUpDown
        {
            DecimalPlaces = 2,
            Increment = 0.05m,
            Minimum = 0.70m,
            Maximum = 1.60m,
            Value = 1.00m,
            Width = S(90),
            BackColor = Color.FromArgb(36, 39, 49),
            ForeColor = Color.White,
            BorderStyle = BorderStyle.FixedSingle
        };
        _numFontScale.ValueChanged += (_, _) => SaveSettingsFromControls();

        var lblAutoHide = new Label
        {
            Text = "자동 숨김 (초, 0=수동):",
            AutoSize = true,
            Margin = new Padding(S(18), S(5), S(8), 0),
            ForeColor = Color.FromArgb(210, 218, 232)
        };
        _numAutoHide = new NumericUpDown
        {
            Minimum = 0,
            Maximum = 60,
            Value = 0,
            Width = S(75),
            BackColor = Color.FromArgb(36, 39, 49),
            ForeColor = Color.White,
            BorderStyle = BorderStyle.FixedSingle
        };
        _numAutoHide.ValueChanged += (_, _) => SaveSettingsFromControls();

        tunePanel.Controls.Add(_numFontScale);
        tunePanel.Controls.Add(lblAutoHide);
        tunePanel.Controls.Add(_numAutoHide);
        root.Controls.Add(tunePanel, 1, 8);

        // 9: 오버레이 폰트 & 원본색 자동 매칭
        root.Controls.Add(MakeLabel("폰트 / 색상 매칭"), 0, 9);
        var stylePanel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0, S(5), 0, S(5))
        };
        stylePanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 48));
        stylePanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 52));

        _cboFontFamily = new ComboBox
        {
            Dock = DockStyle.Fill,
            DropDownStyle = ComboBoxStyle.DropDownList,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(36, 39, 49),
            ForeColor = Color.White,
            Margin = new Padding(0, 0, S(12), 0)
        };
        _cboFontFamily.Items.AddRange(new object[]
        {
            "Malgun Gothic",
            "Batang",
            "Gungsuh",
            "Gulim",
            "Dotum"
        });
        _cboFontFamily.SelectedIndexChanged += (_, _) => SaveSettingsFromControls();

        _chkAutoColor = new CheckBox
        {
            Text = "원본 배경·글자색 자동 매칭",
            Dock = DockStyle.Fill,
            AutoSize = true,
            ForeColor = Color.FromArgb(215, 226, 244),
            Margin = new Padding(0, S(3), 0, 0)
        };
        _chkAutoColor.CheckedChanged += (_, _) => SaveSettingsFromControls();

        stylePanel.Controls.Add(_cboFontFamily, 0, 0);
        stylePanel.Controls.Add(_chkAutoColor, 1, 0);
        root.Controls.Add(stylePanel, 1, 9);

        // 10: GitHub 게임 용어집 선택 + 원클릭 다운로드
        root.Controls.Add(MakeLabel("게임 용어집 (GitHub)"), 0, 10);
        var packPanel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0, S(5), 0, S(5))
        };
        packPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 65));
        packPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 35));

        _cboGlossaryPack = new ComboBox
        {
            Dock = DockStyle.Fill,
            DropDownStyle = ComboBoxStyle.DropDownList,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(36, 39, 49),
            ForeColor = Color.White,
            Margin = new Padding(0, 0, S(10), 0)
        };
        _cboGlossaryPack.SelectedIndexChanged += (_, _) => SaveSettingsFromControls();

        _btnSyncGlossary = new Button
        {
            Text = "GitHub 용어집 받기",
            Dock = DockStyle.Fill,
            Height = S(30),
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(46, 92, 168),
            ForeColor = Color.White,
            Margin = new Padding(0)
        };
        _btnSyncGlossary.FlatAppearance.BorderSize = 0;
        _btnSyncGlossary.Click += async (_, _) => await SyncGlossariesFromGitHubAsync();

        packPanel.Controls.Add(_cboGlossaryPack, 0, 0);
        packPanel.Controls.Add(_btnSyncGlossary, 1, 0);
        root.Controls.Add(packPanel, 1, 10);

        // 11: 수동 추가 용어집
        root.Controls.Add(MakeLabel("추가 용어집 (선택)\n(한 줄에 원문=번역)", topAligned: true), 0, 11);
        _txtGlossary = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            MinimumSize = new Size(0, S(86)),
            ScrollBars = ScrollBars.Vertical,
            BackColor = Color.FromArgb(36, 39, 49),
            ForeColor = Color.White,
            BorderStyle = BorderStyle.FixedSingle,
            Margin = new Padding(0, S(6), 0, S(8)),
            PlaceholderText = "예시:\nBonfire=화톳불\nEstus Flask=에스트 병"
        };
        _txtGlossary.Leave += (_, _) => SaveSettingsFromControls();
        root.Controls.Add(_txtGlossary, 1, 11);

        // 12: 액션 버튼 (비율 기반 3열 배치로 글자 잘림 방지)
        var btnPanel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 3,
            RowCount = 1,
            Margin = new Padding(0, S(6), 0, S(8))
        };
        btnPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40));
        btnPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 38));
        btnPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 22));

        _btnTranslateNow = new Button
        {
            Text = "지금 화면 번역 (Alt+T)",
            Dock = DockStyle.Fill,
            Height = S(40),
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(47, 118, 232),
            ForeColor = Color.White,
            Font = new Font("Malgun Gothic", 9.5f, FontStyle.Bold),
            Margin = new Padding(0, 0, S(8), 0)
        };
        _btnTranslateNow.FlatAppearance.BorderSize = 0;
        _btnTranslateNow.Click += async (_, _) => await TranslateActiveScreenAsync();

        _btnHideOverlay = new Button
        {
            Text = "오버레이 숨기기 (Alt+C)",
            Dock = DockStyle.Fill,
            Height = S(40),
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(56, 61, 76),
            ForeColor = Color.White,
            Margin = new Padding(0, 0, S(8), 0)
        };
        _btnHideOverlay.FlatAppearance.BorderSize = 0;
        _btnHideOverlay.Click += (_, _) =>
        {
            _overlayForm.HideOverlay();
            SetStatus("오버레이를 숨겼습니다.");
        };

        var btnClearCache = new Button
        {
            Text = "캐시 비우기",
            Dock = DockStyle.Fill,
            Height = S(40),
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(46, 50, 62),
            ForeColor = Color.Gainsboro,
            Margin = new Padding(0)
        };
        btnClearCache.FlatAppearance.BorderSize = 0;
        btnClearCache.Click += (_, _) =>
        {
            _translationService.ClearCache();
            SetStatus("번역 캐시를 비웠습니다.");
        };

        btnPanel.Controls.Add(_btnTranslateNow, 0, 0);
        btnPanel.Controls.Add(_btnHideOverlay, 1, 0);
        btnPanel.Controls.Add(btnClearCache, 2, 0);
        root.Controls.Add(btnPanel, 0, 12);
        root.SetColumnSpan(btnPanel, 2);

        // 13: 상태바
        _lblStatus = new Label
        {
            Dock = DockStyle.Fill,
            AutoSize = false,
            Height = S(44),
            BackColor = Color.FromArgb(18, 20, 26),
            ForeColor = Color.FromArgb(170, 220, 180),
            Padding = new Padding(S(10), S(6), S(10), S(6)),
            TextAlign = ContentAlignment.MiddleLeft
        };
        root.Controls.Add(_lblStatus, 0, 13);
        root.SetColumnSpan(_lblStatus, 2);

        Controls.Add(root);
    }

    private void InitializeTrayIcon()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("설정 창 열기", null, (_, _) => ShowMainWindow());
        menu.Items.Add("화면 번역 (Alt+T)", null, async (_, _) => await TranslateActiveScreenAsync());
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
            Text = "GameScreenTranslator (Alt+T 번역 / Alt+C 숨기기)",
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
            _chkAutoHideBanner.Checked = _settings.AutoHideTopBanner;
            _cboEngine.SelectedIndex = (int)_settings.Engine;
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

            // 이전 버전 버그로 180 미만(예: 43%)으로 저장된 경우 100%(255)로 자동 교정
            var alpha = _settings.OverlayBackgroundAlpha < 180 ? 255 : _settings.OverlayBackgroundAlpha;
            _trkOpacity.Value = Math.Clamp(alpha, _trkOpacity.Minimum, _trkOpacity.Maximum);
            _lblOpacityVal.Text = $"{(int)Math.Round(_trkOpacity.Value / 255.0 * 100)}%";
            _numFontScale.Value = Math.Clamp((decimal)_settings.FontScale, _numFontScale.Minimum, _numFontScale.Maximum);
            _numAutoHide.Value = Math.Clamp(_settings.AutoHideSeconds, (int)_numAutoHide.Minimum, (int)_numAutoHide.Maximum);
            _chkOcrBoost.Checked = _settings.EnableOcrBoost;
            var fontIdx = _cboFontFamily.Items.IndexOf(_settings.OverlayFontFamily);
            _cboFontFamily.SelectedIndex = fontIdx >= 0 ? fontIdx : 0;
            _chkAutoColor.Checked = _settings.AutoMatchColors;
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
        _settings.AutoHideTopBanner = _chkAutoHideBanner.Checked;
        _settings.Engine = (TranslationEngineType)Math.Max(0, _cboEngine.SelectedIndex);
        _settings.DeepLApiKey = _txtDeepLKey.Text.Trim();
        _settings.GeminiApiKey = _txtGeminiKey.Text.Trim();
        _settings.GeminiModel = string.IsNullOrWhiteSpace(_txtGeminiModel.Text)
            ? "gemini-2.5-flash"
            : _txtGeminiModel.Text.Trim();

        if (_cboSourceLang.SelectedItem is OcrLanguageOption langOpt)
            _settings.SourceLanguageTag = langOpt.LanguageTag;

        _settings.OverlayBackgroundAlpha = _trkOpacity.Value;
        _settings.FontScale = (float)_numFontScale.Value;
        _settings.AutoHideSeconds = (int)_numAutoHide.Value;
        _settings.EnableOcrBoost = _chkOcrBoost.Checked;
        _settings.OverlayFontFamily = _cboFontFamily.SelectedItem?.ToString() ?? "Malgun Gothic";
        _settings.AutoMatchColors = _chkAutoColor.Checked;
        if (_cboGlossaryPack.SelectedItem is GlossaryPack pack)
            _settings.SelectedGlossaryFile = pack.FileName;
        _settings.GlossaryText = _txtGlossary.Text;

        SettingsService.Save(_settings);
    }

    private void UpdateApiFieldStates()
    {
        var engine = (TranslationEngineType)Math.Max(0, _cboEngine.SelectedIndex);
        _txtDeepLKey.Enabled = engine == TranslationEngineType.DeepL;
        _txtGeminiKey.Enabled = engine == TranslationEngineType.Gemini;
        _txtGeminiModel.Enabled = engine == TranslationEngineType.Gemini;

        _lblEngineHint.Text = engine switch
        {
            TranslationEngineType.DeepL => "품질 ★★★★☆ · 속도 0.4~0.9초 · 월 50만자 무료 (한도 초과/오류 시 무료 번역으로 자동 교체)",
            TranslationEngineType.Gemini => "품질 ★★★★★ · 속도 1~2.5초 · 게임 말투/용어집 최강 (한도 초과/오류 시 자동 교체)",
            _ => "품질 ★★★☆☆ · 속도 0.3~0.7초 · API 키 없이 무료로 바로 사용 가능"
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
        SetStatus($"GitHub({_settings.GlossaryRepo})에서 용어집 목록을 가져오는 중...");

        try
        {
            var count = await _glossaryService.DownloadFromGitHubAsync(_settings.GlossaryRepo);
            RefreshGlossaryDropdown(_settings.SelectedGlossaryFile);
            SaveSettingsFromControls();
            SetStatus(count > 0
                ? $"GitHub 용어집 {count}개를 성공적으로 받았습니다! 드롭다운에서 게임을 선택하세요."
                : "GitHub glossaries 폴더에 등록된 .json 용어집이 없습니다.");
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
            // 기존 오버레이가 캡처에 찍히지 않도록 먼저 숨김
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
                sw.Restart(); // 드래그 대기 시간은 번역 소요 시간에서 제외
            }

            try
            {
                var targetImage = regionBitmap ?? capture.Image;

                _overlayForm.ShowStatusBanner(capture.MonitorBounds, "화면 글자 인식 및 번역 중...");
                SetStatus("화면 캡처 완료 — OCR 인식 중...");

                var blocks = await _ocrService.RecognizeBlocksAsync(
                    targetImage,
                    _settings.SourceLanguageTag,
                    _settings.EnableOcrBoost);
                if (blocks.Count == 0)
                {
                    _overlayForm.ShowStatusBanner(capture.MonitorBounds, "번역할 외국어 텍스트를 찾지 못했습니다. (Alt+T 숨기기)", isError: false, autoHideSeconds: 4);
                    SetStatus("인식된 외국어 텍스트가 없습니다. OCR 언어 설정을 확인해 주세요.");
                    return;
                }

                // 캡처된 대상 이미지에서 각 영역의 실제 배경색/글자색을 초고속 추출 (수 ms)
                if (_settings.AutoMatchColors)
                {
                    ColorSamplingService.SampleBlockColors(targetImage, blocks);
                }

                // 부분 드래그 모드인 경우 전체 모니터 좌표계로 오프셋 보정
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

                SetStatus($"{blocks.Count}개 영역 인식 완료 — 번역 중...");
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
                    ? $"자동 교체됨 ({runInfo.FallbackNotice})"
                    : $"완료 [{runInfo.UsedEngineName}]";
                SetStatus($"{statusPrefix}: {blocks.Count}개 영역 ({sw.Elapsed.TotalSeconds:0.0}초, 캐시 {_translationService.CacheCount}건)");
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
        _lblStatus.ForeColor = isError
            ? Color.FromArgb(255, 130, 130)
            : Color.FromArgb(170, 225, 185);
    }

    private Label MakeLabel(string text, bool topAligned = false) => new()
    {
        Text = text,
        Dock = DockStyle.Fill,
        AutoSize = true,
        TextAlign = topAligned ? ContentAlignment.TopLeft : ContentAlignment.MiddleLeft,
        ForeColor = Color.FromArgb(210, 218, 232),
        Margin = new Padding(0, topAligned ? S(8) : S(6), S(10), S(6))
    };

    private TextBox MakeTextBox(bool isPassword, string placeholder) => new()
    {
        Dock = DockStyle.Fill,
        UseSystemPasswordChar = isPassword,
        BackColor = Color.FromArgb(36, 39, 49),
        ForeColor = Color.White,
        BorderStyle = BorderStyle.FixedSingle,
        PlaceholderText = placeholder,
        Margin = new Padding(0, S(5), 0, S(5))
    };
}
