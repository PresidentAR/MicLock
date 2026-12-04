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
        private static readonly Color AccentBlue = Color.FromArgb(37, 99, 235);
        private static readonly Color AccentBlueHover = Color.FromArgb(59, 130, 246);
        private static readonly Color AccentGreen = Color.FromArgb(34, 197, 94);
        private static readonly Color AccentAmber = Color.FromArgb(245, 158, 11);
        private static readonly Color AccentRed = Color.FromArgb(239, 68, 68);

        private readonly MicAudioController _audio;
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

            _fontRegular = new Font("Segoe UI", 9.5f, FontStyle.Regular);
            _fontTitle = new Font("Segoe UI Semibold", 15f, FontStyle.Bold);
            _fontSection = new Font("Segoe UI Semibold", 8f, FontStyle.Bold);
            _fontSub = new Font("Segoe UI", 8.5f, FontStyle.Regular);
            _fontSubItalic = new Font("Segoe UI", 8.5f, FontStyle.Italic);
            _fontCheck = new Font("Segoe UI", 9.2f, FontStyle.Regular);
            _fontSemibold = new Font("Segoe UI Semibold", 9.5f, FontStyle.Bold);
            _fontBoldControl = new Font("Segoe UI Semibold", 9.8f, FontStyle.Bold);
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
            Text = "MicLock — Recording Levels";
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
            Padding = new Padding(S(16));
            KeyPreview = true;

            int contentW = S(440);

            var root = new TableLayoutPanel
            {
                ColumnCount = 1,
                RowCount = 6,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = BgWindow,
                Location = new Point(S(16), S(14)),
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
                Margin = new Padding(0, 0, 0, S(12))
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
                Margin = new Padding(0, 0, 0, S(2))
            }, 0, 0);

            _lblStatusBadge = new Label
            {
                Text = "● Locked at 100%",
                Font = _fontSemibold,
                ForeColor = AccentGreen,
                AutoSize = true,
                Anchor = AnchorStyles.Right,
                TextAlign = ContentAlignment.MiddleRight,
                Margin = new Padding(0, S(4), 0, S(2))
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
                Height = S(20),
                Margin = new Padding(0, S(2), 0, 0)
            };
            headerPanel.Controls.Add(_lblBlockedCount, 0, 1);
            headerPanel.SetColumnSpan(_lblBlockedCount, 2);
            root.Controls.Add(headerPanel, 0, 0);

            var deviceCard = CreateCardTable(contentW, 2, S(12));
            deviceCard.Controls.Add(CreateSectionTitle("RECORDING DEVICE"), 0, 0);

            var devRow = new TableLayoutPanel
            {
                ColumnCount = 2,
                RowCount = 1,
                Dock = DockStyle.Fill,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = BgCard,
                Margin = new Padding(0, S(6), 0, 0)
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

            _btnRefreshDevices = CreateSecondaryButton("Refresh", S(74), S(28), _fontSub);
            _btnRefreshDevices.Margin = new Padding(0);
            _btnRefreshDevices.Click += delegate { LoadDevicesAndAttach(false); };
            devRow.Controls.Add(_btnRefreshDevices, 1, 0);

            deviceCard.Controls.Add(devRow, 0, 1);
            root.Controls.Add(deviceCard, 0, 1);

            var levelsCard = CreateCardTable(contentW, 6, S(12));
            levelsCard.Controls.Add(CreateSectionTitle("RECORDING LEVELS"), 0, 0);

            var micHeader = new TableLayoutPanel
            {
                ColumnCount = 4,
                RowCount = 1,
                Dock = DockStyle.Fill,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = BgCard,
                Margin = new Padding(0, S(8), 0, S(4))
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
                Margin = new Padding(0, S(4), 0, 0)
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
                Width = S(64),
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
                Margin = new Padding(0, S(5), S(10), 0)
            }, 2, 0);

            _btnMute = CreateSecondaryButton("Mute", S(68), S(28), _fontSub);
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
                Height = S(34),
                Margin = new Padding(0, 0, 0, S(10))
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
                Margin = new Padding(0, S(4), 0, S(4))
            };
            boostHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 65f));
            boostHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 35f));

            boostHeader.Controls.Add(new Label
            {
                Text = "Microphone Boost",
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
                Height = S(34),
                Margin = new Padding(0)
            };
            _trkBoost.Scroll += OnBoostSliderScrolled;
            levelsCard.Controls.Add(_trkBoost, 0, 4);

            var boostFooter = new Panel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                BackColor = BgCard,
                Margin = new Padding(0, S(2), 0, 0)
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
                Text = "Not exposed by this microphone's driver",
                Font = _fontSubItalic,
                ForeColor = TextSecondary,
                AutoSize = true,
                Location = new Point(0, 0),
                Visible = false
            };
            boostFooter.Controls.Add(_lblBoostUnavailable);
            levelsCard.Controls.Add(boostFooter, 0, 5);
            root.Controls.Add(levelsCard, 0, 2);

            var lockCard = CreateCardTable(contentW, 4, S(12));
            lockCard.Controls.Add(CreateSectionTitle("BACKGROUND LOCK"), 0, 0);

            _chkLockVolume = CreateStyledCheckBox("Lock Microphone volume in background (blocks auto-drop)", _settings.LockVolumeEnabled);
            _chkLockVolume.Margin = new Padding(0, S(8), 0, S(4));
            _chkLockVolume.CheckedChanged += OnOptionCheckboxChanged;
            lockCard.Controls.Add(_chkLockVolume, 0, 1);

            _chkLockBoost = CreateStyledCheckBox("Also lock Microphone Boost (dB) in background", _settings.LockBoostEnabled);
            _chkLockBoost.Margin = new Padding(0, S(2), 0, S(4));
            _chkLockBoost.CheckedChanged += OnOptionCheckboxChanged;
            lockCard.Controls.Add(_chkLockBoost, 0, 2);

            _chkStartup = CreateStyledCheckBox("Start automatically in background with Windows", _settings.StartWithWindows);
            _chkStartup.Margin = new Padding(0, S(2), 0, 0);
            _chkStartup.CheckedChanged += OnOptionCheckboxChanged;
            lockCard.Controls.Add(_chkStartup, 0, 3);
            root.Controls.Add(lockCard, 0, 3);

            _lblFeedback = new Label
            {
                Text = "Closing this window keeps MicLock running silently in the system tray.",
                Font = _fontSub,
                ForeColor = TextSecondary,
                AutoSize = true,
                MaximumSize = new Size(contentW, 0),
                Margin = new Padding(0, 0, 0, S(12))
            };
            root.Controls.Add(_lblFeedback, 0, 4);

            var btnRow = new TableLayoutPanel
            {
                ColumnCount = 2,
                RowCount = 1,
                Dock = DockStyle.Fill,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = BgWindow,
                Margin = new Padding(0)
            };
            btnRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            btnRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));

            _btnSoundPanel = CreateSecondaryButton("Windows Sound...", S(156), S(38), _fontRegular);
            _btnSoundPanel.Anchor = AnchorStyles.Left;
            _btnSoundPanel.Margin = new Padding(0);
            _btnSoundPanel.Click += delegate { OpenWindowsRecordingPanel(); };
            btnRow.Controls.Add(_btnSoundPanel, 0, 0);

            _btnSave = new Button
            {
                Text = "Save && Lock",
                FlatStyle = FlatStyle.Flat,
                BackColor = AccentBlue,
                ForeColor = Color.White,
                Font = _fontBoldControl,
                Size = new Size(S(156), S(38)),
                Anchor = AnchorStyles.Right,
                Margin = new Padding(0),
                Cursor = Cursors.Hand
            };
            _btnSave.FlatAppearance.BorderSize = 0;
            _btnSave.FlatAppearance.MouseOverBackColor = AccentBlueHover;
            _btnSave.Click += OnSaveClick;
            btnRow.Controls.Add(_btnSave, 1, 0);

            var lblVersion = new Label
            {
                Text = "MicLock v1.0.0 • by President_AR",
                Font = _fontSub,
                ForeColor = Color.FromArgb(107, 114, 128),
                AutoSize = true,
                Anchor = AnchorStyles.Right,
                Margin = new Padding(0, S(8), 0, 0)
            };

            root.RowCount = 7;
            root.Controls.Add(btnRow, 0, 5);
            root.Controls.Add(lblVersion, 0, 6);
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
                Padding = new Padding(S(14), S(12), S(14), S(12)),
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

            _audio.DefaultDeviceChanged += delegate
            {
                if (_exiting) return;
                SafeUiInvoke(delegate
                {
                    if (_exiting) return;
                    if (string.IsNullOrWhiteSpace(_settings.DeviceId))
                    {
                        LoadDevicesAndAttach(false);
                        EnforceLockedLevels(false);
                    }
                });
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
            _updatingUi = true;
            SyncAllLevelControlsFromAudio();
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
            _audio.AttachDevice(item.DeviceId);
            _updatingUi = true;
            SyncAllLevelControlsFromAudio();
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

            UpdateStatusIndicators();
            string boostSummary = _settings.HasTargetBoostDb ? (" / Boost " + FormatDb(_settings.TargetBoostDb)) : string.Empty;
            _lblFeedback.Text = _settings.LockVolumeEnabled
                ? "Saved! Locked at " + _settings.TargetVolumePercent + "%" + boostSummary + "."
                : "Saved at " + _settings.TargetVolumePercent + "%" + boostSummary + " (background lock paused).";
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
                _settings.TargetBoostDb);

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
            if (_settings.HasTargetBoostDb && _audio.CurrentBoostInfo != null && _audio.CurrentBoostInfo.Available)
                trayText += " (" + FormatDb(_settings.TargetBoostDb) + ")";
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
                _updatingUi = false;
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!_exiting && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                if (_hasUnsavedSliderEdit)
                {
                    _hasUnsavedSliderEdit = false;
                    EnforceLockedLevels(false);
                    _updatingUi = true;
                    SyncAllLevelControlsFromAudio();
                    _updatingUi = false;
                    _lblFeedback.Text = "Unsaved changes discarded — locked level restored.";
                    _lblFeedback.ForeColor = TextSecondary;
                }
                Hide();
                TrimWorkingSet();
                return;
            }

            _exiting = true;
            if (_watchdogTimer != null) _watchdogTimer.Dispose();
            if (_trayIcon != null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
            }
            if (_trayMenu != null) _trayMenu.Dispose();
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
    }
}
