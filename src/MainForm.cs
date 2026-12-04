using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace MicLock
{
    public sealed class MainForm : Form
    {
        private static readonly Color BgWindow = Color.FromArgb(20, 22, 27);
        private static readonly Color BgCard = Color.FromArgb(30, 33, 41);
        private static readonly Color BorderCard = Color.FromArgb(52, 58, 72);
        private static readonly Color BgInput = Color.FromArgb(22, 25, 32);
        private static readonly Color TextPrimary = Color.FromArgb(243, 244, 246);
        private static readonly Color TextSecondary = Color.FromArgb(156, 163, 175);
        private static readonly Color TextMuted = Color.FromArgb(107, 114, 128);
        private static readonly Color AccentBlue = Color.FromArgb(37, 99, 235);
        private static readonly Color AccentBlueHover = Color.FromArgb(59, 130, 246);
        private static readonly Color AccentGreen = Color.FromArgb(34, 197, 94);
        private static readonly Color AccentAmber = Color.FromArgb(245, 158, 11);
        private static readonly Color AccentRed = Color.FromArgb(239, 68, 68);

        private readonly MicAudioController _audio;
        private readonly LiveMicMeter _meter;
        private readonly AppSettings _settings;
        private readonly EventWaitHandle _showSignal;
        private readonly bool _startMinimized;
        private readonly float _dpiScale;

        private readonly Font _fontRegular;
        private readonly Font _fontTitle;
        private readonly Font _fontSection;
        private readonly Font _fontSub;
        private readonly Font _fontSubItalic;
        private readonly Font _fontCheck;
        private readonly Font _fontSemibold;
        private readonly Font _fontBoldControl;
        private readonly Font _fontTrayBold;
        private readonly Pen _cardBorderPen;

        private Thread _signalThread;
        private System.Threading.Timer _watchdogTimer;
        private volatile bool _exiting;
        private volatile bool _hasUnsavedSliderEdit;
        private bool _updatingUi;
        private int _blockedCount;
        private long _lastEnforceTicks;
        private bool? _lastRenderedLockState;
        private string _lastTrayText;

        private Label _lblStatusBadge;
        private Label _lblBlockedCount;
        private ComboBox _cmbDevices;
        private Button _btnRefreshDevices;

        private TrackBar _trkMic;
        private NumericUpDown _numMic;
        private Button _btnMute;

        private Label _lblBoostValue;
        private TrackBar _trkBoost;
        private Label _lblBoostStepsHint;
        private Label _lblBoostUnavailable;
        private float[] _boostSteps = new float[0];

        private Panel _pnlHardwareAgc;
        private CheckBox _chkHardwareAgc;
        private CheckBox _chkLockHardwareAgc;

        private Label _lblSoftBoostBadge;
        private Label _lblSoftBoostValue;
        private Button _btnToggleApo;
        private TrackBar _trkSoftBoost;
        private CheckBox _chkSoftLimiter;
        private CheckBox _chkBypassOem;
        private LinkLabel _lnkEnhancementsWarn;
        private bool _apoActiveOnDevice;

        private VuMeterBar _vuMeter;
        private Label _lblMeterReadout;
        private Label _lblClipBadge;
        private Button _btnMicTest;

        private CheckBox _chkLockVolume;
        private CheckBox _chkLockBoost;
        private CheckBox _chkStartup;

        private Label _lblFeedback;
        private Button _btnSoundPanel;
        private Button _btnSave;

        private ContextMenuStrip _trayMenu;
        private NotifyIcon _trayIcon;
        private ToolStripMenuItem _trayToggleLock;
        private Icon _iconLocked;
        private Icon _iconPaused;

        public MainForm(bool startMinimized, EventWaitHandle showSignal)
        {
            _startMinimized = startMinimized;
            _showSignal = showSignal;
            _dpiScale = DetectDpiScale();
            _settings = AppSettings.Load();
            _audio = new MicAudioController();
            _meter = new LiveMicMeter();

            _fontRegular = new Font("Segoe UI", 9.2f, FontStyle.Regular);
            _fontTitle = new Font("Segoe UI Semibold", 14.5f, FontStyle.Bold);
            _fontSection = new Font("Segoe UI Semibold", 7.8f, FontStyle.Bold);
            _fontSub = new Font("Segoe UI", 8.2f, FontStyle.Regular);
            _fontSubItalic = new Font("Segoe UI", 8.2f, FontStyle.Italic);
            _fontCheck = new Font("Segoe UI", 8.8f, FontStyle.Regular);
            _fontSemibold = new Font("Segoe UI Semibold", 9.0f, FontStyle.Bold);
            _fontBoldControl = new Font("Segoe UI Semibold", 9.4f, FontStyle.Bold);
            _fontTrayBold = new Font("Segoe UI", 9f, FontStyle.Bold);
            _cardBorderPen = new Pen(BorderCard, 1);

            _iconLocked = CreateAppIcon(true);
            _iconPaused = CreateAppIcon(false);

            InitializeForm();
            InitializeTray();
            WireAudioEvents();
            LoadDevicesAndAttach(true);
            ApplyInitialLock();
            StartWatchdog();
            StartShowSignalListener();

            AppSettings.SetStartupEnabled(_settings.StartWithWindows, Application.ExecutablePath);
            if (_startMinimized) TrimWorkingSet();
        }

        private static float DetectDpiScale()
        {
            try
            {
                using (var g = Graphics.FromHwnd(IntPtr.Zero))
                {
                    if (g.DpiX > 0) return g.DpiX / 96f;
                }
            }
            catch { }
            return 1f;
        }

        private int S(int px)
        {
            return (int)Math.Round(px * _dpiScale);
        }

        private void InitializeForm()
        {
            SuspendLayout();

            AutoScaleMode = AutoScaleMode.None;
            Text = "MicLock — Recording Levels & Boost";
            Icon = _iconLocked;
            BackColor = BgWindow;
            ForeColor = TextPrimary;
            Font = _fontRegular;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            MinimizeBox = true;
            StartPosition = FormStartPosition.CenterScreen;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Padding = new Padding(S(12));
            KeyPreview = true;

            int contentW = S(490);

            var root = new TableLayoutPanel
            {
                ColumnCount = 1,
                RowCount = 8,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = BgWindow,
                Location = new Point(S(12), S(8)),
                Margin = new Padding(0),
                Padding = new Padding(0),
                MinimumSize = new Size(contentW, 0),
                MaximumSize = new Size(contentW, 0)
            };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, contentW));

            var headerPanel = new TableLayoutPanel
            {
                ColumnCount = 2,
                RowCount = 2,
                Dock = DockStyle.Fill,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = BgWindow,
                Margin = new Padding(0, 0, 0, S(5))
            };
            headerPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55f));
            headerPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45f));

            headerPanel.Controls.Add(new Label
            {
                Text = "MicLock",
                Font = _fontTitle,
                ForeColor = TextPrimary,
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(0)
            }, 0, 0);

            _lblStatusBadge = new Label
            {
                Text = "● Locked at 100%",
                Font = _fontSemibold,
                ForeColor = AccentGreen,
                AutoSize = true,
                Anchor = AnchorStyles.Right,
                TextAlign = ContentAlignment.MiddleRight,
                Margin = new Padding(0, S(4), 0, 0)
            };
            headerPanel.Controls.Add(_lblStatusBadge, 1, 0);

            _lblBlockedCount = new Label
            {
                Text = "Microphone • 0 external drops blocked",
                Font = _fontSub,
                ForeColor = TextSecondary,
                AutoSize = false,
                AutoEllipsis = true,
                Dock = DockStyle.Fill,
                Height = S(18),
                Margin = new Padding(0, S(1), 0, 0)
            };
            headerPanel.Controls.Add(_lblBlockedCount, 0, 1);
            headerPanel.SetColumnSpan(_lblBlockedCount, 2);
            root.Controls.Add(headerPanel, 0, 0);

            var deviceCard = CreateCardTable(contentW, 2, S(6));
            deviceCard.Controls.Add(CreateSectionTitle("RECORDING DEVICE"), 0, 0);

            var devRow = new TableLayoutPanel
            {
                ColumnCount = 2,
                RowCount = 1,
                Dock = DockStyle.Fill,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = BgCard,
                Margin = new Padding(0, S(4), 0, 0)
            };
            devRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            devRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            _cmbDevices = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                FlatStyle = FlatStyle.Flat,
                BackColor = BgInput,
                ForeColor = TextPrimary,
                Dock = DockStyle.Fill,
                Margin = new Padding(0, 0, S(8), 0)
            };
            _cmbDevices.SelectedIndexChanged += OnDeviceSelectionChanged;
            devRow.Controls.Add(_cmbDevices, 0, 0);

            _btnRefreshDevices = CreateSecondaryButton("Refresh", S(74), S(26), _fontSub);
            _btnRefreshDevices.Margin = new Padding(0);
            _btnRefreshDevices.Click += delegate { LoadDevicesAndAttach(false); };
            devRow.Controls.Add(_btnRefreshDevices, 1, 0);

            deviceCard.Controls.Add(devRow, 0, 1);
            root.Controls.Add(deviceCard, 0, 1);

            var levelsCard = CreateCardTable(contentW, 7, S(6));
            levelsCard.Controls.Add(CreateSectionTitle("HARDWARE RECORDING LEVELS"), 0, 0);

            var micHeader = new TableLayoutPanel
            {
                ColumnCount = 4,
                RowCount = 1,
                Dock = DockStyle.Fill,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = BgCard,
                Margin = new Padding(0, S(5), 0, S(2))
            };
            micHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            micHeader.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            micHeader.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            micHeader.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            micHeader.Controls.Add(new Label
            {
                Text = "Microphone",
                Font = _fontBoldControl,
                ForeColor = TextPrimary,
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(0, S(3), 0, 0)
            }, 0, 0);

            _numMic = new NumericUpDown
            {
                Minimum = 0,
                Maximum = 100,
                Value = 100,
                BackColor = BgInput,
                ForeColor = TextPrimary,
                BorderStyle = BorderStyle.FixedSingle,
                Font = _fontSemibold,
                TextAlign = HorizontalAlignment.Center,
                Width = S(60),
                Anchor = AnchorStyles.Right,
                Margin = new Padding(0, S(1), S(4), 0)
            };
            _numMic.ValueChanged += OnMicNumericChanged;
            micHeader.Controls.Add(_numMic, 1, 0);

            micHeader.Controls.Add(new Label
            {
                Text = "%",
                ForeColor = TextSecondary,
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(0, S(4), S(8), 0)
            }, 2, 0);

            _btnMute = CreateSecondaryButton("Mute", S(66), S(26), _fontSub);
            _btnMute.Margin = new Padding(0);
            _btnMute.Click += OnMuteToggleClick;
            micHeader.Controls.Add(_btnMute, 3, 0);
            levelsCard.Controls.Add(micHeader, 0, 1);

            // AutoSize = false prevents TrackBar from growing taller than its row at >100% DPI.
            _trkMic = new TrackBar
            {
                AutoSize = false,
                Minimum = 0,
                Maximum = 100,
                TickFrequency = 10,
                SmallChange = 1,
                LargeChange = 10,
                BackColor = BgCard,
                Dock = DockStyle.Fill,
                Height = S(24),
                Margin = new Padding(0, 0, 0, S(4))
            };
            _trkMic.Scroll += OnMicSliderScrolled;
            levelsCard.Controls.Add(_trkMic, 0, 2);

            var boostHeader = new TableLayoutPanel
            {
                ColumnCount = 2,
                RowCount = 1,
                Dock = DockStyle.Fill,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = BgCard,
                Margin = new Padding(0, S(2), 0, S(2))
            };
            boostHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 65f));
            boostHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 35f));

            boostHeader.Controls.Add(new Label
            {
                Text = "Hardware Boost",
                Font = _fontBoldControl,
                ForeColor = TextPrimary,
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(0)
            }, 0, 0);

            _lblBoostValue = new Label
            {
                Text = "+0.0 dB",
                Font = _fontBoldControl,
                ForeColor = AccentBlueHover,
                AutoSize = true,
                Anchor = AnchorStyles.Right,
                TextAlign = ContentAlignment.MiddleRight,
                Margin = new Padding(0)
            };
            boostHeader.Controls.Add(_lblBoostValue, 1, 0);
            levelsCard.Controls.Add(boostHeader, 0, 3);

            _trkBoost = new TrackBar
            {
                AutoSize = false,
                Minimum = 0,
                Maximum = 3,
                TickFrequency = 1,
                SmallChange = 1,
                LargeChange = 1,
                BackColor = BgCard,
                Dock = DockStyle.Fill,
                Height = S(24),
                Margin = new Padding(0)
            };
            _trkBoost.Scroll += OnBoostSliderScrolled;
            levelsCard.Controls.Add(_trkBoost, 0, 4);

            var boostFooter = new Panel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                BackColor = BgCard,
                Margin = new Padding(0, S(1), 0, 0)
            };

            _lblBoostStepsHint = new Label
            {
                Text = string.Empty,
                Font = _fontSub,
                ForeColor = TextSecondary,
                AutoSize = true,
                Location = new Point(0, 0)
            };
            boostFooter.Controls.Add(_lblBoostStepsHint);

            _lblBoostUnavailable = new Label
            {
                Text = "Not exposed by driver — use Universal Software Boost below.",
                Font = _fontSubItalic,
                ForeColor = TextSecondary,
                AutoSize = true,
                Location = new Point(0, 0),
                Visible = false
            };
            boostFooter.Controls.Add(_lblBoostUnavailable);
            levelsCard.Controls.Add(boostFooter, 0, 5);

            _pnlHardwareAgc = new TableLayoutPanel
            {
                ColumnCount = 2,
                RowCount = 1,
                Dock = DockStyle.Fill,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = BgCard,
                Margin = new Padding(0, S(4), 0, 0),
                Visible = false
            };
            ((TableLayoutPanel)_pnlHardwareAgc).ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55f));
            ((TableLayoutPanel)_pnlHardwareAgc).ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45f));

            _chkHardwareAgc = CreateStyledCheckBox("Hardware AGC Enabled", false);
            _chkHardwareAgc.CheckedChanged += OnHardwareAgcChanged;
            _pnlHardwareAgc.Controls.Add(_chkHardwareAgc);

            _chkLockHardwareAgc = CreateStyledCheckBox("Lock Hardware AGC", _settings.LockHardwareAgc);
            _chkLockHardwareAgc.CheckedChanged += OnOptionCheckboxChanged;
            _pnlHardwareAgc.Controls.Add(_chkLockHardwareAgc);
            levelsCard.Controls.Add(_pnlHardwareAgc, 0, 6);

            root.Controls.Add(levelsCard, 0, 2);

            var softCard = CreateCardTable(contentW, 5, S(6));
            var softTop = new TableLayoutPanel
            {
                ColumnCount = 2,
                RowCount = 1,
                Dock = DockStyle.Fill,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = BgCard,
                Margin = new Padding(0)
            };
            softTop.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60f));
            softTop.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40f));
            softTop.Controls.Add(CreateSectionTitle("UNIVERSAL SOFTWARE BOOST (APO)"), 0, 0);

            _lblSoftBoostBadge = new Label
            {
                Text = "○ Inactive",
                Font = _fontSub,
                ForeColor = TextSecondary,
                AutoSize = true,
                Anchor = AnchorStyles.Right,
                Margin = new Padding(0)
            };
            softTop.Controls.Add(_lblSoftBoostBadge, 1, 0);
            softCard.Controls.Add(softTop, 0, 0);

            var softRow = new TableLayoutPanel
            {
                ColumnCount = 3,
                RowCount = 1,
                Dock = DockStyle.Fill,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = BgCard,
                Margin = new Padding(0, S(5), 0, S(2))
            };
            softRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            softRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            softRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            softRow.Controls.Add(new Label
            {
                Text = "Software Gain (All Mics)",
                Font = _fontBoldControl,
                ForeColor = TextPrimary,
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(0, S(4), 0, 0)
            }, 0, 0);

            _lblSoftBoostValue = new Label
            {
                Text = "+0.0 dB",
                Font = _fontBoldControl,
                ForeColor = AccentGreen,
                AutoSize = true,
                Anchor = AnchorStyles.Right,
                Margin = new Padding(0, S(4), S(10), 0)
            };
            softRow.Controls.Add(_lblSoftBoostValue, 1, 0);

            _btnToggleApo = CreateSecondaryButton("Enable (Admin)", S(112), S(26), _fontSub);
            _btnToggleApo.Margin = new Padding(0);
            _btnToggleApo.Click += OnToggleApoClick;
            softRow.Controls.Add(_btnToggleApo, 2, 0);
            softCard.Controls.Add(softRow, 0, 1);

            _trkSoftBoost = new TrackBar
            {
                AutoSize = false,
                Minimum = 0,
                Maximum = 30,
                TickFrequency = 5,
                SmallChange = 1,
                LargeChange = 5,
                BackColor = BgCard,
                Dock = DockStyle.Fill,
                Height = S(24),
                Margin = new Padding(0)
            };
            _trkSoftBoost.Scroll += OnSoftBoostSliderScrolled;
            softCard.Controls.Add(_trkSoftBoost, 0, 2);

            var softOpts = new TableLayoutPanel
            {
                ColumnCount = 2,
                RowCount = 1,
                Dock = DockStyle.Fill,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = BgCard,
                Margin = new Padding(0, S(2), 0, 0)
            };
            softOpts.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 52f));
            softOpts.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 48f));

            _chkSoftLimiter = CreateStyledCheckBox("Soft Limiter (anti-clip)", _settings.SoftLimiterEnabled);
            _chkSoftLimiter.CheckedChanged += OnSoftLimiterChanged;
            softOpts.Controls.Add(_chkSoftLimiter, 0, 0);

            _chkBypassOem = CreateStyledCheckBox("Bypass OEM Effects (ZBook/B&&O)", false);
            _chkBypassOem.CheckedChanged += OnBypassOemChanged;
            softOpts.Controls.Add(_chkBypassOem, 1, 0);
            softCard.Controls.Add(softOpts, 0, 3);

            _lnkEnhancementsWarn = new LinkLabel
            {
                Text = "⚠ Windows Audio Enhancements are OFF — click to open Sound Settings and enable.",
                Font = _fontSub,
                LinkColor = AccentAmber,
                ActiveLinkColor = Color.White,
                AutoSize = true,
                Visible = false,
                Margin = new Padding(0, S(4), 0, 0)
            };
            _lnkEnhancementsWarn.LinkClicked += delegate { OpenWindowsRecordingPanel(); };
            softCard.Controls.Add(_lnkEnhancementsWarn, 0, 4);
            root.Controls.Add(softCard, 0, 3);

            var meterCard = CreateCardTable(contentW, 2, S(6));
            var meterTop = new TableLayoutPanel
            {
                ColumnCount = 3,
                RowCount = 1,
                Dock = DockStyle.Fill,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = BgCard,
                Margin = new Padding(0, 0, 0, S(5))
            };
            meterTop.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45f));
            meterTop.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45f));
            meterTop.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            meterTop.Controls.Add(CreateSectionTitle("LIVE MIC TEST (POST-BOOST)"), 0, 0);

            _lblMeterReadout = new Label
            {
                Text = "Idle  •  Peak: -- dB",
                Font = _fontSub,
                ForeColor = TextSecondary,
                AutoSize = true,
                Anchor = AnchorStyles.Right,
                Margin = new Padding(0, 0, S(6), 0)
            };
            meterTop.Controls.Add(_lblMeterReadout, 1, 0);

            _lblClipBadge = new Label
            {
                Text = "CLIP",
                Font = _fontSection,
                BackColor = AccentRed,
                ForeColor = Color.White,
                AutoSize = true,
                Padding = new Padding(S(4), S(1), S(4), S(1)),
                Visible = false,
                Margin = new Padding(0)
            };
            meterTop.Controls.Add(_lblClipBadge, 2, 0);
            meterCard.Controls.Add(meterTop, 0, 0);

            var meterRow = new TableLayoutPanel
            {
                ColumnCount = 2,
                RowCount = 1,
                Dock = DockStyle.Fill,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = BgCard,
                Margin = new Padding(0)
            };
            meterRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            meterRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            _vuMeter = new VuMeterBar
            {
                Dock = DockStyle.Fill,
                Height = S(26),
                Margin = new Padding(0, 0, S(8), 0)
            };
            meterRow.Controls.Add(_vuMeter, 0, 0);

            _btnMicTest = CreateSecondaryButton("Start Test", S(88), S(26), _fontSub);
            _btnMicTest.Margin = new Padding(0);
            _btnMicTest.Click += OnMicTestToggleClick;
            meterRow.Controls.Add(_btnMicTest, 1, 0);
            meterCard.Controls.Add(meterRow, 0, 1);
            root.Controls.Add(meterCard, 0, 4);

            var lockCard = CreateCardTable(contentW, 3, S(6));
            lockCard.Controls.Add(CreateSectionTitle("BACKGROUND LOCK"), 0, 0);

            var lockRow1 = new TableLayoutPanel
            {
                ColumnCount = 2,
                RowCount = 1,
                Dock = DockStyle.Fill,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = BgCard,
                Margin = new Padding(0, S(4), 0, S(2))
            };
            lockRow1.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 52f));
            lockRow1.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 48f));

            _chkLockVolume = CreateStyledCheckBox("Lock Mic volume (anti-AGC)", _settings.LockVolumeEnabled);
            _chkLockVolume.CheckedChanged += OnOptionCheckboxChanged;
            lockRow1.Controls.Add(_chkLockVolume, 0, 0);

            _chkLockBoost = CreateStyledCheckBox("Lock Hardware Boost (dB)", _settings.LockBoostEnabled);
            _chkLockBoost.CheckedChanged += OnOptionCheckboxChanged;
            lockRow1.Controls.Add(_chkLockBoost, 1, 0);
            lockCard.Controls.Add(lockRow1, 0, 1);

            _chkStartup = CreateStyledCheckBox("Start automatically in background with Windows", _settings.StartWithWindows);
            _chkStartup.Margin = new Padding(0, S(2), 0, 0);
            _chkStartup.CheckedChanged += OnOptionCheckboxChanged;
            lockCard.Controls.Add(_chkStartup, 0, 2);
            root.Controls.Add(lockCard, 0, 5);

            _lblFeedback = new Label
            {
                Text = "Closing this window keeps MicLock running silently in the system tray.",
                Font = _fontSub,
                ForeColor = TextSecondary,
                AutoSize = true,
                MaximumSize = new Size(contentW, 0),
                Margin = new Padding(0, 0, 0, S(6))
            };
            root.Controls.Add(_lblFeedback, 0, 6);

            var footerPanel = new TableLayoutPanel
            {
                ColumnCount = 2,
                RowCount = 2,
                Dock = DockStyle.Fill,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = BgWindow,
                Margin = new Padding(0)
            };
            footerPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            footerPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));

            _btnSoundPanel = CreateSecondaryButton("Windows Sound...", S(150), S(34), _fontRegular);
            _btnSoundPanel.Anchor = AnchorStyles.Left;
            _btnSoundPanel.Margin = new Padding(0);
            _btnSoundPanel.Click += delegate { OpenWindowsRecordingPanel(); };
            footerPanel.Controls.Add(_btnSoundPanel, 0, 0);

            _btnSave = new Button
            {
                Text = "Save && Lock",
                FlatStyle = FlatStyle.Flat,
                BackColor = AccentBlue,
                ForeColor = Color.White,
                Font = _fontBoldControl,
                Size = new Size(S(150), S(34)),
                Anchor = AnchorStyles.Right,
                Margin = new Padding(0),
                Cursor = Cursors.Hand
            };
            _btnSave.FlatAppearance.BorderSize = 0;
            _btnSave.FlatAppearance.MouseOverBackColor = AccentBlueHover;
            _btnSave.Click += OnSaveClick;
            footerPanel.Controls.Add(_btnSave, 1, 0);

            var lblVersion = new Label
            {
                Text = "MicLock v2.0.1 • by President_AR",
                Font = _fontSub,
                ForeColor = TextMuted,
                AutoSize = true,
                Anchor = AnchorStyles.Right,
                Margin = new Padding(0, S(6), 0, 0)
            };
            footerPanel.Controls.Add(lblVersion, 1, 1);

            root.Controls.Add(footerPanel, 0, 7);
            Controls.Add(root);
            AcceptButton = _btnSave;
            Shown += delegate { _btnSave.Focus(); };

            ResumeLayout(true);
        }

        private TableLayoutPanel CreateCardTable(int width, int rowCount, int bottomMargin)
        {
            var card = new TableLayoutPanel
            {
                ColumnCount = 1,
                RowCount = rowCount,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = BgCard,
                Padding = new Padding(S(11), S(6), S(11), S(6)),
                Margin = new Padding(0, 0, 0, bottomMargin),
                MinimumSize = new Size(width, 0),
                MaximumSize = new Size(width, 0)
            };
            card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            card.Paint += delegate(object sender, PaintEventArgs e)
            {
                e.Graphics.DrawRectangle(_cardBorderPen, 0, 0, card.Width - 1, card.Height - 1);
            };
            return card;
        }

        private Label CreateSectionTitle(string text)
        {
            return new Label
            {
                Text = text,
                Font = _fontSection,
                ForeColor = TextSecondary,
                AutoSize = true,
                Margin = new Padding(0)
            };
        }

        private CheckBox CreateStyledCheckBox(string text, bool isChecked)
        {
            return new CheckBox
            {
                Text = text,
                ForeColor = TextPrimary,
                Font = _fontCheck,
                AutoSize = true,
                Checked = isChecked,
                Cursor = Cursors.Hand
            };
        }

        private Button CreateSecondaryButton(string text, int width, int height, Font font)
        {
            var btn = new Button
            {
                Text = text,
                FlatStyle = FlatStyle.Flat,
                BackColor = BgInput,
                ForeColor = TextPrimary,
                Font = font,
                Size = new Size(width, height),
                Cursor = Cursors.Hand
            };
            btn.FlatAppearance.BorderColor = BorderCard;
            btn.FlatAppearance.BorderSize = 1;
            btn.FlatAppearance.MouseOverBackColor = Color.FromArgb(42, 47, 59);
            return btn;
        }

        private static void OpenWindowsRecordingPanel()
        {
            try { Process.Start("control.exe", "mmsys.cpl,,1"); } catch { }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            EnableDarkTitleBar(Handle);
        }

        protected override void SetVisibleCore(bool value)
        {
            // Force HWND creation while hidden so SafeUiInvoke (BeginInvoke) works before first Show().
            if (_startMinimized && !IsHandleCreated)
            {
                CreateHandle();
                value = false;
            }
            base.SetVisibleCore(value);
        }

        private void InitializeTray()
        {
            _trayMenu = new ContextMenuStrip();

            var itemOpen = new ToolStripMenuItem("Open MicLock") { Font = _fontTrayBold };
            itemOpen.Click += delegate { RestoreWindow(); };
            _trayMenu.Items.Add(itemOpen);
            _trayMenu.Items.Add(new ToolStripSeparator());

            _trayToggleLock = new ToolStripMenuItem("Background Lock Active")
            {
                CheckOnClick = true,
                Checked = _settings.LockVolumeEnabled
            };
            _trayToggleLock.Click += delegate
            {
                _settings.LockVolumeEnabled = _trayToggleLock.Checked;
                _settings.Save();
                _updatingUi = true;
                _chkLockVolume.Checked = _settings.LockVolumeEnabled;
                _updatingUi = false;
                if (_settings.LockVolumeEnabled)
                    EnforceLockedLevels(false);
                UpdateStatusIndicators();
            };
            _trayMenu.Items.Add(_trayToggleLock);

            AddQuickLockMenuItem("Quick Lock: 100%", 100);
            AddQuickLockMenuItem("Quick Lock: 90%", 90);
            AddQuickLockMenuItem("Quick Lock: 80%", 80);

            _trayMenu.Items.Add(new ToolStripSeparator());

            var itemSound = new ToolStripMenuItem("Windows Recording Settings...");
            itemSound.Click += delegate { OpenWindowsRecordingPanel(); };
            _trayMenu.Items.Add(itemSound);

            var itemExit = new ToolStripMenuItem("Exit MicLock");
            itemExit.Click += delegate
            {
                _exiting = true;
                Close();
            };
            _trayMenu.Items.Add(itemExit);

            _trayIcon = new NotifyIcon
            {
                Icon = _settings.LockVolumeEnabled ? _iconLocked : _iconPaused,
                Visible = true,
                ContextMenuStrip = _trayMenu,
                Text = "MicLock"
            };
            _trayIcon.MouseClick += delegate(object s, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left) RestoreWindow();
            };
            _trayIcon.DoubleClick += delegate { RestoreWindow(); };
        }

        private void AddQuickLockMenuItem(string label, int percent)
        {
            var item = new ToolStripMenuItem(label);
            item.Click += delegate { QuickSetTarget(percent); };
            _trayMenu.Items.Add(item);
        }

        private void SafeUiInvoke(Action action)
        {
            if (_exiting || IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke(action); } catch { }
        }

        private void WireAudioEvents()
        {
            _audio.ExternalVolumeChanged += delegate(int newPercent, bool muted, bool isFromSelf)
            {
                if (_exiting) return;
                // Core Audio forbids synchronous Set* calls inside OnNotify (driver deadlock risk).
                ThreadPool.QueueUserWorkItem(delegate
                {
                    if (_exiting) return;
                    if (!isFromSelf && _settings.LockVolumeEnabled && !_hasUnsavedSliderEdit)
                    {
                        if (Math.Abs(newPercent - _settings.TargetVolumePercent) >= 1)
                        {
                            _audio.SetVolumePercent(_settings.TargetVolumePercent);
                            SafeUiInvoke(RegisterBlockedExternalChange);
                            return;
                        }
                    }

                    if (!Visible) return;
                    SafeUiInvoke(delegate
                    {
                        if (_exiting) return;
                        if (!_hasUnsavedSliderEdit)
                        {
                            _updatingUi = true;
                            _trkMic.Value = newPercent;
                            _numMic.Value = newPercent;
                            UpdateMuteButton(muted);
                            _updatingUi = false;
                        }
                        else
                        {
                            UpdateMuteButton(muted);
                        }
                    });
                });
            };

            _audio.ExternalBoostChanged += delegate(float newDb, bool isFromSelf)
            {
                if (_exiting) return;
                ThreadPool.QueueUserWorkItem(delegate
                {
                    if (_exiting) return;
                    if (!isFromSelf && _settings.LockBoostEnabled && _settings.HasTargetBoostDb && !_hasUnsavedSliderEdit)
                    {
                        if (Math.Abs(newDb - _settings.TargetBoostDb) >= 0.5f)
                        {
                            _audio.SetBoostDb(_settings.TargetBoostDb);
                            SafeUiInvoke(RegisterBlockedExternalChange);
                            return;
                        }
                    }

                    if (!Visible || _hasUnsavedSliderEdit) return;
                    SafeUiInvoke(delegate
                    {
                        if (_exiting || _hasUnsavedSliderEdit) return;
                        SyncBoostControlsFromAudio();
                    });
                });
            };

            _audio.ExternalAgcChanged += delegate(bool enabled, bool isFromSelf)
            {
                if (_exiting) return;
                ThreadPool.QueueUserWorkItem(delegate
                {
                    if (_exiting) return;
                    if (!isFromSelf && _settings.LockHardwareAgc && !_hasUnsavedSliderEdit)
                    {
                        if (enabled != _settings.TargetHardwareAgcEnabled)
                        {
                            _audio.SetHardwareAgcEnabled(_settings.TargetHardwareAgcEnabled);
                            SafeUiInvoke(RegisterBlockedExternalChange);
                            return;
                        }
                    }

                    if (!Visible || _hasUnsavedSliderEdit) return;
                    SafeUiInvoke(delegate
                    {
                        if (_exiting || _hasUnsavedSliderEdit) return;
                        _updatingUi = true;
                        _chkHardwareAgc.Checked = enabled;
                        _updatingUi = false;
                    });
                });
            };

            _audio.DefaultDeviceChanged += delegate
            {
                if (_exiting) return;
                SafeUiInvoke(delegate
                {
                    if (_exiting) return;
                    if (string.IsNullOrWhiteSpace(_settings.DeviceId))
                    {
                        StopMicTest();
                        LoadDevicesAndAttach(false);
                        EnforceLockedLevels(false);
                    }
                });
            };

            _meter.SampleAvailable += delegate(LiveMicMeter.MicLevelSample sample)
            {
                if (_exiting || !Visible) return;
                SafeUiInvoke(delegate
                {
                    if (_exiting || !_meter.IsRunning) return;
                    _vuMeter.SetSample(sample.LevelDb, sample.PeakHoldDb, sample.IsClipping);
                    _lblMeterReadout.Text = "Level: " + sample.LevelDb.ToString("0.0") + " dB  •  Peak: " + sample.PeakHoldDb.ToString("0.0") + " dB";
                    _lblClipBadge.Visible = sample.IsClipping;
                });
            };

            _meter.CaptureStopped += delegate
            {
                if (_exiting) return;
                SafeUiInvoke(StopMicTest);
            };
        }

        private void LoadDevicesAndAttach(bool initialLoad)
        {
            _updatingUi = true;
            try
            {
                _cmbDevices.Items.Clear();
                _cmbDevices.Items.Add(new DeviceComboItem(string.Empty, "Default Recording Device"));

                var devices = _audio.GetCaptureDevices();
                int selectedIndex = 0;

                foreach (var dev in devices)
                {
                    int idx = _cmbDevices.Items.Add(new DeviceComboItem(dev.Id, dev.ToString()));
                    if (!string.IsNullOrWhiteSpace(_settings.DeviceId) &&
                        string.Equals(dev.Id, _settings.DeviceId, StringComparison.OrdinalIgnoreCase))
                    {
                        selectedIndex = idx;
                    }
                }

                _cmbDevices.SelectedIndex = selectedIndex;
                string targetDeviceId = ((DeviceComboItem)_cmbDevices.SelectedItem).DeviceId;
                _audio.AttachDevice(targetDeviceId);

                if (initialLoad && !_settings.HasTargetBoostDb && _audio.CurrentBoostInfo != null && _audio.CurrentBoostInfo.Available)
                {
                    _settings.TargetBoostDb = _audio.CurrentBoostInfo.CurrentDb;
                    _settings.HasTargetBoostDb = true;
                }

                SyncAllLevelControlsFromAudio();
                SyncSoftwareBoostUi();
                UpdateStatusIndicators();
            }
            finally
            {
                _updatingUi = false;
            }
        }

        private void ApplyInitialLock()
        {
            EnforceLockedLevels(false);
            if (_apoActiveOnDevice)
            {
                float savedDb; bool savedLim;
                _settings.GetSoftwareBoost(_audio.ActiveDeviceId, out savedDb, out savedLim);
                ApoManager.WriteLiveState(_audio.ActiveDeviceId, savedDb, savedLim);
            }

            _updatingUi = true;
            SyncAllLevelControlsFromAudio();
            SyncSoftwareBoostUi();
            _updatingUi = false;
            UpdateStatusIndicators();
        }

        private void SyncAllLevelControlsFromAudio()
        {
            int vol = _audio.GetVolumePercent();
            _trkMic.Value = vol;
            _numMic.Value = vol;
            UpdateMuteButton(_audio.GetMute());
            SyncBoostControlsFromAudio();

            bool hasAgc = _audio.HardwareAgcAvailable;
            _pnlHardwareAgc.Visible = hasAgc;
            if (hasAgc)
            {
                _chkHardwareAgc.Checked = _audio.GetHardwareAgcEnabled();
                _chkLockHardwareAgc.Checked = _settings.LockHardwareAgc;
            }
        }

        private void SyncSoftwareBoostUi()
        {
            var status = ApoManager.GetStatus(_audio.ActiveDeviceId);
            _apoActiveOnDevice = status.IsEnabled;

            float savedDb; bool savedLim;
            _settings.GetSoftwareBoost(_audio.ActiveDeviceId, out savedDb, out savedLim);

            int dbVal = Math.Max(0, Math.Min(30, (int)Math.Round(status.IsEnabled ? status.LiveGainDb : savedDb)));
            _trkSoftBoost.Value = dbVal;
            _trkSoftBoost.Enabled = status.IsEnabled;
            _chkSoftLimiter.Checked = status.IsEnabled ? status.SoftLimiterEnabled : savedLim;
            _chkBypassOem.Checked = status.IsBypassOemMode;
            _chkBypassOem.ForeColor = status.IsEnabled ? TextSecondary : TextPrimary;

            _lblSoftBoostValue.Text = FormatDb(dbVal);
            _lblSoftBoostValue.ForeColor = status.IsEnabled ? AccentGreen : TextSecondary;

            if (status.IsEnabled)
            {
                _lblSoftBoostBadge.Text = status.IsBypassOemMode
                    ? "● Active (OEM Bypassed)"
                    : "● Active (" + FormatDb(dbVal) + ")";
                _lblSoftBoostBadge.ForeColor = AccentGreen;
                _btnToggleApo.Text = "Disable";
            }
            else
            {
                _lblSoftBoostBadge.Text = "○ Not enabled on this mic";
                _lblSoftBoostBadge.ForeColor = TextSecondary;
                _btnToggleApo.Text = "Enable (Admin)";
            }

            bool enhDisabled = status.EnhancementsDisabled || !_audio.AreAudioEnhancementsEnabled();
            _lnkEnhancementsWarn.Visible = status.IsEnabled && enhDisabled;
        }

        private void SyncBoostControlsFromAudio()
        {
            var boost = _audio.CurrentBoostInfo;
            if (boost == null || !boost.Available)
            {
                _boostSteps = new float[0];
                _trkBoost.Visible = false;
                _lblBoostStepsHint.Visible = false;
                _lblBoostUnavailable.Visible = true;
                _lblBoostValue.Text = "N/A";
                _lblBoostValue.ForeColor = TextSecondary;
                return;
            }

            var steps = new List<float>();
            float step = boost.StepDb > 0.01f ? boost.StepDb : 10f;
            for (float v = boost.MinDb; v <= boost.MaxDb + 0.01f; v += step)
            {
                steps.Add((float)Math.Round(v, 2));
                if (steps.Count > 100) break;
            }
            if (steps.Count == 0) steps.Add(0f);

            _boostSteps = steps.ToArray();
            _trkBoost.Visible = true;
            _lblBoostUnavailable.Visible = false;
            _lblBoostStepsHint.Visible = true;
            _trkBoost.Minimum = 0;
            _trkBoost.Maximum = Math.Max(0, _boostSteps.Length - 1);

            var labels = new string[_boostSteps.Length];
            for (int i = 0; i < _boostSteps.Length; i++)
                labels[i] = FormatDbShort(_boostSteps[i]);
            _lblBoostStepsHint.Text = "Hardware steps: " + string.Join("  •  ", labels);

            float currentDb = _audio.GetBoostDb();
            int bestIdx = FindClosestBoostIndex(currentDb);
            _trkBoost.Value = bestIdx;
            _lblBoostValue.Text = FormatDb(_boostSteps[bestIdx]);
            _lblBoostValue.ForeColor = AccentBlueHover;
        }

        private int FindClosestBoostIndex(float db)
        {
            if (_boostSteps.Length == 0) return 0;
            int best = 0;
            float bestDiff = Math.Abs(_boostSteps[0] - db);
            for (int i = 1; i < _boostSteps.Length; i++)
            {
                float diff = Math.Abs(_boostSteps[i] - db);
                if (diff < bestDiff)
                {
                    bestDiff = diff;
                    best = i;
                }
            }
            return best;
        }

        private static string FormatDb(float db)
        {
            return (db > 0.01f ? "+" : "") + db.ToString("0.0") + " dB";
        }

        private static string FormatDbShort(float db)
        {
            return (db > 0.01f ? "+" : "") + db.ToString("0.#") + " dB";
        }

        private void UpdateMuteButton(bool muted)
        {
            _btnMute.Text = muted ? "Muted" : "Mute";
            _btnMute.BackColor = muted ? AccentRed : BgInput;
            _btnMute.ForeColor = muted ? Color.White : TextPrimary;
        }

        private void OnDeviceSelectionChanged(object sender, EventArgs e)
        {
            if (_updatingUi) return;
            var item = _cmbDevices.SelectedItem as DeviceComboItem;
            if (item == null) return;
            StopMicTest();
            _audio.AttachDevice(item.DeviceId);
            _updatingUi = true;
            SyncAllLevelControlsFromAudio();
            SyncSoftwareBoostUi();
            _updatingUi = false;
            MarkUnsaved();
        }

        private void OnMicSliderScrolled(object sender, EventArgs e)
        {
            if (_updatingUi) return;
            _updatingUi = true;
            _numMic.Value = _trkMic.Value;
            _updatingUi = false;
            _audio.SetVolumePercent(_trkMic.Value);
            MarkUnsaved();
        }

        private void OnMicNumericChanged(object sender, EventArgs e)
        {
            if (_updatingUi) return;
            int val = (int)_numMic.Value;
            _updatingUi = true;
            _trkMic.Value = val;
            _updatingUi = false;
            _audio.SetVolumePercent(val);
            MarkUnsaved();
        }

        private void OnBoostSliderScrolled(object sender, EventArgs e)
        {
            if (_updatingUi || _boostSteps.Length == 0) return;
            int idx = Math.Max(0, Math.Min(_boostSteps.Length - 1, _trkBoost.Value));
            float db = _boostSteps[idx];
            _lblBoostValue.Text = FormatDb(db);
            _audio.SetBoostDb(db);
            MarkUnsaved();
        }

        private void OnHardwareAgcChanged(object sender, EventArgs e)
        {
            if (_updatingUi || !_audio.HardwareAgcAvailable) return;
            _audio.SetHardwareAgcEnabled(_chkHardwareAgc.Checked);
            MarkUnsaved();
        }

        private void OnSoftBoostSliderScrolled(object sender, EventArgs e)
        {
            if (_updatingUi || !_apoActiveOnDevice) return;
            float db = _trkSoftBoost.Value;
            _lblSoftBoostValue.Text = FormatDb(db);
            ApoManager.WriteLiveState(_audio.ActiveDeviceId, db, _chkSoftLimiter.Checked);
            MarkUnsaved();
        }

        private void OnSoftLimiterChanged(object sender, EventArgs e)
        {
            if (_updatingUi) return;
            if (_apoActiveOnDevice)
                ApoManager.WriteLiveState(_audio.ActiveDeviceId, _trkSoftBoost.Value, _chkSoftLimiter.Checked);
            MarkUnsaved();
        }

        private void OnBypassOemChanged(object sender, EventArgs e)
        {
            if (_updatingUi || !_apoActiveOnDevice) return;
            _updatingUi = true;
            _chkBypassOem.Checked = !_chkBypassOem.Checked;
            _updatingUi = false;
            _lblFeedback.Text = "Disable and re-enable Software Boost to switch Bypass OEM Effects mode.";
            _lblFeedback.ForeColor = AccentAmber;
        }

        private void OnToggleApoClick(object sender, EventArgs e)
        {
            string devId = _audio.ActiveDeviceId;
            if (string.IsNullOrWhiteSpace(devId))
            {
                _lblFeedback.Text = "No active microphone selected.";
                _lblFeedback.ForeColor = AccentRed;
                return;
            }

            bool wasTesting = _meter.IsRunning;
            StopMicTest();

            _btnToggleApo.Enabled = false;
            _lblFeedback.Text = _apoActiveOnDevice
                ? "Disabling Software Boost APO and restarting Windows Audio..."
                : "Enabling Software Boost APO (requires Admin approval) and verifying load...";
            _lblFeedback.ForeColor = AccentAmber;
            Application.DoEvents();

            string err;
            int exitCode;
            if (_apoActiveOnDevice)
            {
                exitCode = ApoManager.RunElevatedAction("--apo-disable \"" + devId + "\"", out err);
            }
            else
            {
                string args = "--apo-enable \"" + devId + "\"" + (_chkBypassOem.Checked ? " --bypass-oem" : "");
                exitCode = ApoManager.RunElevatedAction(args, out err);
            }

            _btnToggleApo.Enabled = true;

            // Audiosrv restart invalidates previous Core Audio COM proxies; re-attach cleanly.
            LoadDevicesAndAttach(false);

            if (exitCode == 0)
            {
                if (_apoActiveOnDevice)
                {
                    float savedDb; bool savedLim;
                    _settings.GetSoftwareBoost(_audio.ActiveDeviceId, out savedDb, out savedLim);
                    ApoManager.WriteLiveState(_audio.ActiveDeviceId, savedDb, savedLim);
                    _updatingUi = true;
                    SyncSoftwareBoostUi();
                    _updatingUi = false;
                }
                _lblFeedback.Text = _apoActiveOnDevice
                    ? "Software Boost APO enabled & verified! Slide Software Gain and test live below."
                    : "Software Boost APO cleanly disabled and original audio settings restored.";
                _lblFeedback.ForeColor = AccentGreen;
            }
            else
            {
                _lblFeedback.Text = string.IsNullOrWhiteSpace(err) ? "Operation failed (exit code " + exitCode + ")." : err;
                _lblFeedback.ForeColor = AccentRed;
            }

            if (wasTesting) StartMicTest();
        }

        private void OnMicTestToggleClick(object sender, EventArgs e)
        {
            if (_meter.IsRunning) StopMicTest();
            else StartMicTest();
        }

        private void StartMicTest()
        {
            if (_meter.Start(_audio.ActiveDeviceId))
            {
                _btnMicTest.Text = "Stop Test";
                _btnMicTest.BackColor = AccentBlue;
                _btnMicTest.ForeColor = Color.White;
                _lblMeterReadout.Text = "Listening...";
            }
            else
            {
                _lblFeedback.Text = string.IsNullOrWhiteSpace(_meter.LastError)
                    ? "Could not open live microphone stream for testing."
                    : "Live test failed: " + _meter.LastError;
                _lblFeedback.ForeColor = AccentRed;
            }
        }

        private void StopMicTest()
        {
            _meter.Stop();
            _btnMicTest.Text = "Start Test";
            _btnMicTest.BackColor = BgInput;
            _btnMicTest.ForeColor = TextPrimary;
            _vuMeter.Reset();
            _lblMeterReadout.Text = "Idle  •  Peak: -- dB";
            _lblClipBadge.Visible = false;
        }

        private void OnMuteToggleClick(object sender, EventArgs e)
        {
            bool next = !_audio.GetMute();
            _audio.SetMute(next);
            UpdateMuteButton(next);
        }

        private void OnOptionCheckboxChanged(object sender, EventArgs e)
        {
            if (_updatingUi) return;
            MarkUnsaved();
        }

        private void MarkUnsaved()
        {
            _hasUnsavedSliderEdit = true;
            _lblFeedback.Text = "Previewing live — click Save & Lock to keep permanently.";
            _lblFeedback.ForeColor = AccentAmber;
        }

        private void OnSaveClick(object sender, EventArgs e)
        {
            var selectedDevice = _cmbDevices.SelectedItem as DeviceComboItem;
            _settings.DeviceId = selectedDevice != null ? selectedDevice.DeviceId : string.Empty;
            _settings.TargetVolumePercent = _trkMic.Value;
            _settings.LockVolumeEnabled = _chkLockVolume.Checked;
            _settings.LockBoostEnabled = _chkLockBoost.Checked;
            _settings.StartWithWindows = _chkStartup.Checked;
            _settings.SetSoftwareBoost(_audio.ActiveDeviceId, _trkSoftBoost.Value, _chkSoftLimiter.Checked);
            _settings.LockHardwareAgc = _chkLockHardwareAgc.Checked;
            _settings.TargetHardwareAgcEnabled = _chkHardwareAgc.Checked;

            if (_boostSteps.Length > 0)
            {
                int idx = Math.Max(0, Math.Min(_boostSteps.Length - 1, _trkBoost.Value));
                _settings.TargetBoostDb = _boostSteps[idx];
                _settings.HasTargetBoostDb = true;
            }

            _settings.Save();
            AppSettings.SetStartupEnabled(_settings.StartWithWindows, Application.ExecutablePath);
            _hasUnsavedSliderEdit = false;

            _audio.SetVolumePercent(_settings.TargetVolumePercent);
            if (_settings.HasTargetBoostDb && _audio.CurrentBoostInfo != null && _audio.CurrentBoostInfo.Available)
                _audio.SetBoostDb(_settings.TargetBoostDb);
            if (_audio.HardwareAgcAvailable)
                _audio.SetHardwareAgcEnabled(_settings.TargetHardwareAgcEnabled);
            if (_apoActiveOnDevice)
                ApoManager.WriteLiveState(_audio.ActiveDeviceId, _trkSoftBoost.Value, _chkSoftLimiter.Checked);

            _updatingUi = true;
            SyncSoftwareBoostUi();
            _updatingUi = false;
            UpdateStatusIndicators();

            string summary = _settings.TargetVolumePercent + "%";
            if (_settings.HasTargetBoostDb && _audio.CurrentBoostInfo != null && _audio.CurrentBoostInfo.Available)
                summary += " / HW " + FormatDb(_settings.TargetBoostDb);
            if (_apoActiveOnDevice && _trkSoftBoost.Value > 0)
                summary += " / SW " + FormatDb(_trkSoftBoost.Value);

            _lblFeedback.Text = _settings.LockVolumeEnabled
                ? "Saved! Locked at " + summary + "."
                : "Saved at " + summary + " (background lock paused).";
            _lblFeedback.ForeColor = AccentGreen;
        }

        private void QuickSetTarget(int percent)
        {
            _settings.TargetVolumePercent = percent;
            _settings.LockVolumeEnabled = true;
            _settings.Save();
            _hasUnsavedSliderEdit = false;

            _audio.SetVolumePercent(percent);

            _updatingUi = true;
            _trkMic.Value = percent;
            _numMic.Value = percent;
            _chkLockVolume.Checked = true;
            _updatingUi = false;

            UpdateStatusIndicators();
        }

        private void StartWatchdog()
        {
            // Runs directly on MTA ThreadPool threads: zero UI-thread wakeups or STA->MTA hops while idle.
            _watchdogTimer = new System.Threading.Timer(delegate
            {
                if (_exiting || _hasUnsavedSliderEdit) return;
                if (EnforceLockedLevels(false))
                    SafeUiInvoke(RegisterBlockedExternalChange);
            }, null, 2000, 2000);
        }

        private bool EnforceLockedLevels(bool countOnCurrentThread)
        {
            bool corrected = _audio.EnforceTargets(
                _settings.LockVolumeEnabled,
                _settings.TargetVolumePercent,
                _settings.LockBoostEnabled,
                _settings.HasTargetBoostDb,
                _settings.TargetBoostDb,
                _settings.LockHardwareAgc,
                _settings.TargetHardwareAgcEnabled);

            if (corrected && countOnCurrentThread)
                RegisterBlockedExternalChange();
            return corrected;
        }

        private void RegisterBlockedExternalChange()
        {
            long nowTicks = DateTime.UtcNow.Ticks;
            if (nowTicks - _lastEnforceTicks > TimeSpan.TicksPerMillisecond * 120)
            {
                _blockedCount++;
                _lastEnforceTicks = nowTicks;
            }
            UpdateStatusIndicators();
        }

        private void UpdateStatusIndicators()
        {
            bool locked = _settings.LockVolumeEnabled;
            _lblStatusBadge.Text = locked ? "● Locked at " + _settings.TargetVolumePercent + "%" : "● Lock Paused";
            _lblStatusBadge.ForeColor = locked ? AccentGreen : AccentAmber;

            if (_lastRenderedLockState != locked)
            {
                _lastRenderedLockState = locked;
                Icon targetIcon = locked ? _iconLocked : _iconPaused;
                _trayIcon.Icon = targetIcon;
                Icon = targetIcon;
            }

            if (_trayToggleLock != null)
                _trayToggleLock.Checked = locked;

            string dropsText = _blockedCount == 1
                ? "1 external drop blocked"
                : _blockedCount + " external drops blocked";
            string devName = string.IsNullOrWhiteSpace(_audio.ActiveDeviceName) ? "Microphone" : _audio.ActiveDeviceName;
            _lblBlockedCount.Text = devName + " • " + dropsText;

            string trayText = locked
                ? "MicLock — Locked at " + _settings.TargetVolumePercent + "%"
                : "MicLock — Paused";
            float curSwDb; bool curSwLim;
            _settings.GetSoftwareBoost(_audio.ActiveDeviceId, out curSwDb, out curSwLim);
            if (_apoActiveOnDevice && curSwDb > 0.01f)
                trayText += " (SW " + FormatDbShort(curSwDb) + ")";
            else if (_settings.HasTargetBoostDb && _audio.CurrentBoostInfo != null && _audio.CurrentBoostInfo.Available)
                trayText += " (" + FormatDbShort(_settings.TargetBoostDb) + ")";
            // WinForms NotifyIcon.Text throws ArgumentOutOfRangeException above 63 characters.
            if (trayText.Length > 63) trayText = trayText.Substring(0, 63);
            if (!string.Equals(_lastTrayText, trayText, StringComparison.Ordinal))
            {
                _lastTrayText = trayText;
                _trayIcon.Text = trayText;
            }
        }

        private void RestoreWindow()
        {
            if (!Visible) Show();
            if (WindowState == FormWindowState.Minimized)
                WindowState = FormWindowState.Normal;
            Activate();
            BringToFront();

            if (!_hasUnsavedSliderEdit)
            {
                _updatingUi = true;
                SyncAllLevelControlsFromAudio();
                SyncSoftwareBoostUi();
                _updatingUi = false;
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!_exiting && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                StopMicTest();
                if (_hasUnsavedSliderEdit)
                {
                    _hasUnsavedSliderEdit = false;
                    // Re-attach back to the saved device first in case the user previewed another mic.
                    LoadDevicesAndAttach(false);
                    EnforceLockedLevels(false);
                    if (_apoActiveOnDevice)
                    {
                        float savedDb; bool savedLim;
                        _settings.GetSoftwareBoost(_audio.ActiveDeviceId, out savedDb, out savedLim);
                        ApoManager.WriteLiveState(_audio.ActiveDeviceId, savedDb, savedLim);
                    }
                    _updatingUi = true;
                    SyncAllLevelControlsFromAudio();
                    SyncSoftwareBoostUi();
                    _updatingUi = false;
                    _lblFeedback.Text = "Unsaved changes discarded — locked level restored.";
                    _lblFeedback.ForeColor = TextSecondary;
                }
                Hide();
                TrimWorkingSet();
                return;
            }

            _exiting = true;
            StopMicTest();
            if (_watchdogTimer != null) _watchdogTimer.Dispose();
            if (_trayIcon != null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
            }
            if (_trayMenu != null) _trayMenu.Dispose();
            if (_meter != null) _meter.Dispose();
            if (_audio != null) _audio.Dispose();
            if (_showSignal != null)
            {
                try { _showSignal.Set(); } catch { }
            }
            base.OnFormClosing(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_iconLocked != null) _iconLocked.Dispose();
                if (_iconPaused != null) _iconPaused.Dispose();
                if (_cardBorderPen != null) _cardBorderPen.Dispose();
                if (_fontRegular != null) _fontRegular.Dispose();
                if (_fontTitle != null) _fontTitle.Dispose();
                if (_fontSection != null) _fontSection.Dispose();
                if (_fontSub != null) _fontSub.Dispose();
                if (_fontSubItalic != null) _fontSubItalic.Dispose();
                if (_fontCheck != null) _fontCheck.Dispose();
                if (_fontSemibold != null) _fontSemibold.Dispose();
                if (_fontBoldControl != null) _fontBoldControl.Dispose();
                if (_fontTrayBold != null) _fontTrayBold.Dispose();
            }
            base.Dispose(disposing);
        }

        private void StartShowSignalListener()
        {
            if (_showSignal == null) return;
            _signalThread = new Thread(delegate()
            {
                while (!_exiting)
                {
                    try
                    {
                        _showSignal.WaitOne();
                        if (_exiting) break;
                        SafeUiInvoke(RestoreWindow);
                    }
                    catch
                    {
                        break;
                    }
                }
            }) { IsBackground = true };
            _signalThread.Start();
        }

        private static Icon CreateAppIcon(bool active)
        {
            if (active)
            {
                try
                {
                    var embedded = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                    if (embedded != null) return embedded;
                }
                catch { }
            }

            using (var bmp = new Bitmap(64, 64))
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.Transparent);

                using (var bgPath = CreateRoundedRect(new RectangleF(2, 2, 60, 60), 14))
                using (var bgBrush = new LinearGradientBrush(
                    new PointF(32, 2), new PointF(32, 62),
                    Color.FromArgb(37, 45, 64), Color.FromArgb(18, 22, 31)))
                {
                    g.FillPath(bgBrush, bgPath);
                    using (var rim = new Pen(Color.FromArgb(46, 255, 255, 255), 1.5f))
                        g.DrawPath(rim, bgPath);
                }

                using (var micBrush = new SolidBrush(Color.White))
                using (var micPen = new Pen(Color.FromArgb(241, 245, 249), 3.6f))
                {
                    micPen.StartCap = LineCap.Round;
                    micPen.EndCap = LineCap.Round;
                    using (var cap = CreateRoundedRect(new RectangleF(23, 11, 14, 22), 7))
                        g.FillPath(micBrush, cap);
                    g.DrawArc(micPen, 19, 18, 22, 20, 8, 164);
                    g.DrawLine(micPen, 30, 39, 30, 48);
                    g.DrawLine(micPen, 22, 48, 38, 48);
                }

                Color badgeColor = active ? AccentGreen : AccentAmber;
                using (var ring = new SolidBrush(Color.FromArgb(18, 22, 31)))
                    g.FillEllipse(ring, 33, 33, 28, 28);
                using (var dot = new SolidBrush(badgeColor))
                    g.FillEllipse(dot, 36, 36, 22, 22);
                if (!active)
                {
                    using (var bar = new SolidBrush(Color.White))
                    {
                        g.FillRectangle(bar, 43, 42, 3, 10);
                        g.FillRectangle(bar, 48, 42, 3, 10);
                    }
                }

                IntPtr hIcon = bmp.GetHicon();
                try
                {
                    return (Icon)Icon.FromHandle(hIcon).Clone();
                }
                finally
                {
                    DestroyIcon(hIcon);
                }
            }
        }

        private static GraphicsPath CreateRoundedRect(RectangleF r, float radius)
        {
            float d = radius * 2f;
            var path = new GraphicsPath();
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        // Trims WinForms cold-start pages when minimized to tray so idle RAM stays minimal.
        private static void TrimWorkingSet()
        {
            try { SetProcessWorkingSetSize(GetCurrentProcess(), new IntPtr(-1), new IntPtr(-1)); } catch { }
        }

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll")]
        private static extern bool SetProcessWorkingSetSize(IntPtr hProcess, IntPtr dwMinimumWorkingSetSize, IntPtr dwMaximumWorkingSetSize);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern bool DestroyIcon(IntPtr handle);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        private static void EnableDarkTitleBar(IntPtr hwnd)
        {
            try
            {
                int useDark = 1;
                // 20 = DWMWA_USE_IMMERSIVE_DARK_MODE (Windows 10 2004+ / Windows 11)
                DwmSetWindowAttribute(hwnd, 20, ref useDark, sizeof(int));
            }
            catch { }
        }

        private sealed class DeviceComboItem
        {
            public string DeviceId { get; private set; }
            public string DisplayName { get; private set; }

            public DeviceComboItem(string id, string name)
            {
                DeviceId = id;
                DisplayName = name;
            }

            public override string ToString()
            {
                return DisplayName;
            }
        }

        private sealed class VuMeterBar : Control
        {
            private float _levelDb = -60f;
            private float _peakDb = -60f;
            private bool _clipping;

            public VuMeterBar()
            {
                DoubleBuffered = true;
                BackColor = BgInput;
            }

            public void SetSample(float levelDb, float peakDb, bool clipping)
            {
                _levelDb = levelDb;
                _peakDb = peakDb;
                _clipping = clipping;
                Invalidate();
            }

            public void Reset()
            {
                _levelDb = -60f;
                _peakDb = -60f;
                _clipping = false;
                Invalidate();
            }

            private static float DbToNorm(float db)
            {
                float n = (db + 60f) / 60f;
                if (n < 0f) return 0f;
                if (n > 1f) return 1f;
                return n;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                var g = e.Graphics;
                var rect = new Rectangle(0, 0, Width - 1, Height - 1);

                using (var bg = new SolidBrush(BgInput))
                    g.FillRectangle(bg, rect);

                int innerW = Math.Max(0, Width - 4);
                int innerH = Math.Max(0, Height - 4);
                int fillW = (int)Math.Round(innerW * DbToNorm(_levelDb));

                if (fillW > 0 && innerH > 0)
                {
                    int greenMax = (int)Math.Round(innerW * 0.80f); // -12 dB
                    int amberMax = (int)Math.Round(innerW * 0.95f); // -3 dB

                    int w1 = Math.Min(fillW, greenMax);
                    if (w1 > 0)
                    {
                        using (var b = new SolidBrush(AccentGreen))
                            g.FillRectangle(b, 2, 2, w1, innerH);
                    }
                    if (fillW > greenMax)
                    {
                        int w2 = Math.Min(fillW, amberMax) - greenMax;
                        if (w2 > 0)
                        {
                            using (var b = new SolidBrush(AccentAmber))
                                g.FillRectangle(b, 2 + greenMax, 2, w2, innerH);
                        }
                    }
                    if (fillW > amberMax)
                    {
                        int w3 = fillW - amberMax;
                        if (w3 > 0)
                        {
                            using (var b = new SolidBrush(AccentRed))
                                g.FillRectangle(b, 2 + amberMax, 2, w3, innerH);
                        }
                    }
                }

                // Subtle scale ticks at -30 dB, -12 dB, -3 dB
                using (var tickPen = new Pen(Color.FromArgb(65, 255, 255, 255), 1))
                {
                    foreach (float t in new[] { 0.50f, 0.80f, 0.95f })
                    {
                        int tx = 2 + (int)Math.Round(innerW * t);
                        g.DrawLine(tickPen, tx, 2, tx, Height - 3);
                    }
                }

                if (_peakDb > -59.5f)
                {
                    int px = 2 + (int)Math.Round(innerW * DbToNorm(_peakDb));
                    using (var peakPen = new Pen(_clipping ? AccentRed : Color.White, 2))
                        g.DrawLine(peakPen, px, 2, px, Height - 3);
                }

                using (var border = new Pen(_clipping ? AccentRed : BorderCard, 1))
                    g.DrawRectangle(border, rect);
            }
        }
    }
}
