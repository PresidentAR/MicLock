using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace MicLockSetup
{
    internal static class Program
    {
        public const string AppName = "MicLock";
        public const string AppVersion = "1.1.0";
        public const string Publisher = "President_AR";
        public const string ResourceName = "MicLock.exe";
        public const string UninstallRegPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\MicLock";
        public const string RunRegPath = @"Software\Microsoft\Windows\CurrentVersion\Run";

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [STAThread]
        private static int Main(string[] args)
        {
            try { SetProcessDPIAware(); } catch { }

            bool uninstallMode = false;
            bool silentMode = false;
            bool noLaunch = false;
            bool removeSettings = false;
            string customDir = null;

            if (args != null)
            {
                for (int i = 0; i < args.Length; i++)
                {
                    string a = args[i];
                    if (string.Equals(a, "--uninstall", StringComparison.OrdinalIgnoreCase))
                        uninstallMode = true;
                    else if (string.Equals(a, "--silent", StringComparison.OrdinalIgnoreCase))
                        silentMode = true;
                    else if (string.Equals(a, "--no-launch", StringComparison.OrdinalIgnoreCase))
                        noLaunch = true;
                    else if (string.Equals(a, "--remove-settings", StringComparison.OrdinalIgnoreCase))
                        removeSettings = true;
                    else if (string.Equals(a, "--dir", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                        customDir = args[++i];
                }
            }

            if (uninstallMode)
                return RunUninstall(silentMode, removeSettings);

            if (silentMode)
            {
                try
                {
                    string targetDir = string.IsNullOrWhiteSpace(customDir) ? InstallerEngine.DefaultInstallDir : customDir;
                    InstallerEngine.Install(targetDir, true, false, true, !noLaunch);
                    return 0;
                }
                catch
                {
                    return 1;
                }
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new SetupForm(customDir));
            return 0;
        }

        private static int RunUninstall(bool silent, bool removeSettings)
        {
            if (!silent)
            {
                var answer = MessageBox.Show(
                    "Remove " + AppName + " from this computer?\n\nThis stops MicLock and removes its shortcuts and startup entry.",
                    "Uninstall " + AppName,
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question);
                if (answer != DialogResult.Yes)
                    return 0;
            }

            try
            {
                InstallerEngine.Uninstall(removeSettings);
                if (!silent)
                {
                    MessageBox.Show(
                        AppName + " has been uninstalled.",
                        "Uninstall " + AppName,
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information);
                }
                return 0;
            }
            catch (Exception ex)
            {
                if (!silent)
                {
                    MessageBox.Show(
                        "Uninstall failed:\n" + ex.Message,
                        "Uninstall " + AppName,
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Error);
                }
                return 1;
            }
        }
    }

    internal static class InstallerEngine
    {
        public static string DefaultInstallDir
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Programs",
                    Program.AppName);
            }
        }

        public static string StartMenuShortcutPath
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.Programs),
                    Program.AppName + ".lnk");
            }
        }

        public static string DesktopShortcutPath
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                    Program.AppName + ".lnk");
            }
        }

        public static string GetInstalledLocation()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(Program.UninstallRegPath, false))
                {
                    if (key != null)
                    {
                        var loc = key.GetValue("InstallLocation") as string;
                        if (!string.IsNullOrWhiteSpace(loc)) return loc;
                    }
                }
            }
            catch { }
            return null;
        }

        public static void Install(string installDir, bool createStartMenu, bool createDesktop, bool startWithWindows, bool launchAfter)
        {
            StopRunningApp();
            Directory.CreateDirectory(installDir);

            string appExePath = Path.Combine(installDir, "MicLock.exe");
            string uninstallExePath = Path.Combine(installDir, "Uninstall.exe");

            using (var resStream = Assembly.GetExecutingAssembly().GetManifestResourceStream(Program.ResourceName))
            {
                if (resStream == null)
                    throw new InvalidOperationException("Embedded MicLock.exe payload is missing.");

                using (var outFile = File.Create(appExePath))
                    resStream.CopyTo(outFile);
            }

            string currentExe = Application.ExecutablePath;
            if (!string.Equals(Path.GetFullPath(currentExe), Path.GetFullPath(uninstallExePath), StringComparison.OrdinalIgnoreCase))
            {
                File.Copy(currentExe, uninstallExePath, true);
            }

            if (createStartMenu)
                CreateShortcut(StartMenuShortcutPath, appExePath, installDir, "Lock Windows microphone level and boost");
            else
                DeleteFileQuietly(StartMenuShortcutPath);

            if (createDesktop)
                CreateShortcut(DesktopShortcutPath, appExePath, installDir, "Lock Windows microphone level and boost");

            SetStartupEntry(startWithWindows, appExePath);
            RegisterUninstallEntry(installDir, appExePath, uninstallExePath);

            if (launchAfter)
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = appExePath,
                    WorkingDirectory = installDir,
                    UseShellExecute = true
                });
            }
        }

        public static void Uninstall(bool removeSettings)
        {
            StopRunningApp();

            string installDir = GetInstalledLocation();
            if (string.IsNullOrWhiteSpace(installDir))
                installDir = Path.GetDirectoryName(Application.ExecutablePath);

            DeleteFileQuietly(StartMenuShortcutPath);
            DeleteFileQuietly(DesktopShortcutPath);
            SetStartupEntry(false, null);

            try { Registry.CurrentUser.DeleteSubKeyTree(Program.UninstallRegPath, false); } catch { }

            if (removeSettings)
            {
                string appDataDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    Program.AppName);
                try { if (Directory.Exists(appDataDir)) Directory.Delete(appDataDir, true); } catch { }
            }

            if (!string.IsNullOrWhiteSpace(installDir) && Directory.Exists(installDir))
            {
                string appExe = Path.Combine(installDir, "MicLock.exe");
                CleanupApoIfInstalled(appExe);
                DeleteFileQuietly(appExe);

                string selfPath = Path.GetFullPath(Application.ExecutablePath);
                string fullInstallDir = Path.GetFullPath(installDir);
                if (selfPath.StartsWith(fullInstallDir, StringComparison.OrdinalIgnoreCase))
                {
                    // Running Uninstall.exe cannot delete its own file while open; defer folder cleanup.
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "cmd.exe",
                        Arguments = "/c ping 127.0.0.1 -n 2 >nul & rmdir /s /q \"" + fullInstallDir + "\"",
                        WindowStyle = ProcessWindowStyle.Hidden,
                        CreateNoWindow = true,
                        UseShellExecute = false
                    });
                }
                else
                {
                    try { Directory.Delete(fullInstallDir, true); } catch { }
                }
            }
        }

        private static void StopRunningApp()
        {
            try
            {
                var procs = Process.GetProcessesByName(Program.AppName);
                foreach (var p in procs)
                {
                    try
                    {
                        p.Kill();
                        p.WaitForExit(3000);
                    }
                    catch { }
                    finally
                    {
                        p.Dispose();
                    }
                }
            }
            catch { }
            Thread.Sleep(150);
        }

        private static void SetStartupEntry(bool enabled, string appExePath)
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(Program.RunRegPath, true))
                {
                    if (key == null) return;
                    if (enabled && !string.IsNullOrWhiteSpace(appExePath))
                        key.SetValue(Program.AppName, "\"" + appExePath + "\" --minimized");
                    else if (key.GetValue(Program.AppName) != null)
                        key.DeleteValue(Program.AppName, false);
                }
            }
            catch { }
        }

        private static void RegisterUninstallEntry(string installDir, string appExePath, string uninstallExePath)
        {
            int sizeKb = 256;
            try
            {
                long totalBytes = new FileInfo(appExePath).Length + new FileInfo(uninstallExePath).Length;
                sizeKb = Math.Max(64, (int)(totalBytes / 1024));
            }
            catch { }

            using (var key = Registry.CurrentUser.CreateSubKey(Program.UninstallRegPath))
            {
                if (key == null) return;
                key.SetValue("DisplayName", Program.AppName);
                key.SetValue("DisplayVersion", Program.AppVersion);
                key.SetValue("Publisher", Program.Publisher);
                key.SetValue("DisplayIcon", appExePath + ",0");
                key.SetValue("InstallLocation", installDir);
                key.SetValue("UninstallString", "\"" + uninstallExePath + "\" --uninstall");
                key.SetValue("QuietUninstallString", "\"" + uninstallExePath + "\" --uninstall --silent");
                key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                key.SetValue("EstimatedSize", sizeKb, RegistryValueKind.DWord);
                key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
            }
        }

        private static void CleanupApoIfInstalled(string appExePath)
        {
            if (string.IsNullOrWhiteSpace(appExePath) || !File.Exists(appExePath)) return;
            bool hasApo = false;
            try
            {
                using (var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\MicLock", false))
                    if (key != null) hasApo = true;
                if (!hasApo)
                {
                    using (var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Classes\CLSID\{B6E3A41F-9D2C-4E8B-8C71-5A3F19D2E401}", false))
                        if (key != null) hasApo = true;
                }
                if (!hasApo)
                {
                    string pfDll = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "MicLock", "MicLockApo.dll");
                    string pdDll = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "MicLock", "MicLockApo.dll");
                    hasApo = File.Exists(pfDll) || File.Exists(pdDll);
                }
            }
            catch { }

            if (!hasApo) return;
            try
            {
                using (var p = Process.Start(new ProcessStartInfo
                {
                    FileName = appExePath,
                    Arguments = "--apo-cleanup",
                    Verb = "runas",
                    UseShellExecute = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                }))
                {
                    if (p != null) p.WaitForExit();
                }
            }
            catch { }
        }

        private static void DeleteFileQuietly(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }

        private static void CreateShortcut(string lnkPath, string targetPath, string workingDir, string description)
        {
            string dir = Path.GetDirectoryName(lnkPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            var link = (IShellLinkW)new ShellLink();
            try
            {
                link.SetPath(targetPath);
                link.SetWorkingDirectory(workingDir);
                link.SetDescription(description);
                link.SetIconLocation(targetPath, 0);
                ((IPersistFile)link).Save(lnkPath, false);
            }
            finally
            {
                Marshal.ReleaseComObject(link);
            }
        }

        [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
        private class ShellLink { }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
        private interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, int fFlags);
            void GetIDList(out IntPtr ppidl);
            void SetIDList(IntPtr pidl);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
            void GetHotkey(out short pwHotkey);
            void SetHotkey(short wHotkey);
            void GetShowCmd(out int piShowCmd);
            void SetShowCmd(int iShowCmd);
            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, int dwReserved);
            void Resolve(IntPtr hwnd, int fFlags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
        }
    }

    internal sealed class SetupForm : Form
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
        private static readonly Color AccentRed = Color.FromArgb(220, 38, 38);

        private readonly float _dpiScale;
        private readonly Font _fontRegular;
        private readonly Font _fontTitle;
        private readonly Font _fontSub;
        private readonly Font _fontSection;
        private readonly Font _fontBold;
        private readonly Pen _borderPen;

        private TextBox _txtPath;
        private CheckBox _chkStartMenu;
        private CheckBox _chkDesktop;
        private CheckBox _chkStartup;
        private CheckBox _chkLaunch;
        private Label _lblStatus;
        private Button _btnInstall;
        private Button _btnUninstall;

        public SetupForm(string initialDir)
        {
            _dpiScale = DetectDpiScale();
            _fontRegular = new Font("Segoe UI", 9.5f);
            _fontTitle = new Font("Segoe UI Semibold", 15f, FontStyle.Bold);
            _fontSub = new Font("Segoe UI", 8.6f);
            _fontSection = new Font("Segoe UI Semibold", 8f, FontStyle.Bold);
            _fontBold = new Font("Segoe UI Semibold", 9.6f, FontStyle.Bold);
            _borderPen = new Pen(BorderCard, 1);

            string existingDir = InstallerEngine.GetInstalledLocation();
            string defaultDir = !string.IsNullOrWhiteSpace(initialDir)
                ? initialDir
                : (!string.IsNullOrWhiteSpace(existingDir) ? existingDir : InstallerEngine.DefaultInstallDir);

            BuildUi(defaultDir, !string.IsNullOrWhiteSpace(existingDir));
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

        private int S(int px) { return (int)Math.Round(px * _dpiScale); }

        private void BuildUi(string installDir, bool alreadyInstalled)
        {
            SuspendLayout();

            AutoScaleMode = AutoScaleMode.None;
            Text = Program.AppName + " Setup";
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

            try
            {
                var icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (icon != null) Icon = icon;
            }
            catch { }

            int contentW = S(440);
            var root = new TableLayoutPanel
            {
                ColumnCount = 1,
                RowCount = 5,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = BgWindow,
                Location = new Point(S(16), S(14)),
                MinimumSize = new Size(contentW, 0),
                MaximumSize = new Size(contentW, 0)
            };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, contentW));

            var header = new TableLayoutPanel
            {
                ColumnCount = 1,
                RowCount = 2,
                Dock = DockStyle.Fill,
                AutoSize = true,
                BackColor = BgWindow,
                Margin = new Padding(0, 0, 0, S(12))
            };
            header.Controls.Add(new Label
            {
                Text = Program.AppName + " Setup",
                Font = _fontTitle,
                ForeColor = TextPrimary,
                AutoSize = true,
                Margin = new Padding(0, 0, 0, S(2))
            }, 0, 0);
            header.Controls.Add(new Label
            {
                Text = "Version " + Program.AppVersion + " • Publisher: " + Program.Publisher + " • No admin rights required",
                Font = _fontSub,
                ForeColor = TextSecondary,
                AutoSize = true,
                Margin = new Padding(0)
            }, 0, 1);
            root.Controls.Add(header, 0, 0);

            var dirCard = CreateCard(contentW, 2, S(12));
            dirCard.Controls.Add(new Label
            {
                Text = "INSTALL LOCATION",
                Font = _fontSection,
                ForeColor = TextSecondary,
                AutoSize = true,
                Margin = new Padding(0, 0, 0, S(6))
            }, 0, 0);

            var pathRow = new TableLayoutPanel
            {
                ColumnCount = 2,
                RowCount = 1,
                Dock = DockStyle.Fill,
                AutoSize = true,
                BackColor = BgCard,
                Margin = new Padding(0)
            };
            pathRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            pathRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            _txtPath = new TextBox
            {
                Text = installDir,
                BackColor = BgInput,
                ForeColor = TextPrimary,
                BorderStyle = BorderStyle.FixedSingle,
                Dock = DockStyle.Fill,
                Margin = new Padding(0, S(2), S(8), 0)
            };
            pathRow.Controls.Add(_txtPath, 0, 0);

            var btnBrowse = CreateSecondaryButton("Browse...", S(84), S(28));
            btnBrowse.Font = _fontSub;
            btnBrowse.Click += delegate
            {
                using (var dlg = new FolderBrowserDialog())
                {
                    dlg.SelectedPath = _txtPath.Text;
                    if (dlg.ShowDialog(this) == DialogResult.OK)
                        _txtPath.Text = dlg.SelectedPath;
                }
            };
            pathRow.Controls.Add(btnBrowse, 1, 0);
            dirCard.Controls.Add(pathRow, 0, 1);
            root.Controls.Add(dirCard, 0, 1);

            var optCard = CreateCard(contentW, 5, S(12));
            optCard.Controls.Add(new Label
            {
                Text = "OPTIONS",
                Font = _fontSection,
                ForeColor = TextSecondary,
                AutoSize = true,
                Margin = new Padding(0, 0, 0, S(6))
            }, 0, 0);

            _chkStartMenu = CreateCheck("Create Start Menu shortcut", true);
            _chkDesktop = CreateCheck("Create Desktop shortcut", true);
            _chkStartup = CreateCheck("Start MicLock automatically with Windows", true);
            _chkLaunch = CreateCheck("Launch MicLock after installation", true);

            optCard.Controls.Add(_chkStartMenu, 0, 1);
            optCard.Controls.Add(_chkDesktop, 0, 2);
            optCard.Controls.Add(_chkStartup, 0, 3);
            optCard.Controls.Add(_chkLaunch, 0, 4);
            root.Controls.Add(optCard, 0, 2);

            _lblStatus = new Label
            {
                Text = alreadyInstalled
                    ? "MicLock is already installed. You can update or uninstall it below."
                    : "Ready to install MicLock for the current user.",
                Font = _fontSub,
                ForeColor = TextSecondary,
                AutoSize = true,
                MaximumSize = new Size(contentW, 0),
                Margin = new Padding(0, 0, 0, S(12))
            };
            root.Controls.Add(_lblStatus, 0, 3);

            var btnRow = new TableLayoutPanel
            {
                ColumnCount = 2,
                RowCount = 1,
                Dock = DockStyle.Fill,
                AutoSize = true,
                BackColor = BgWindow,
                Margin = new Padding(0)
            };
            btnRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            btnRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));

            _btnUninstall = CreateSecondaryButton("Uninstall", S(126), S(38));
            _btnUninstall.Anchor = AnchorStyles.Left;
            _btnUninstall.Visible = alreadyInstalled;
            _btnUninstall.Click += OnUninstallClick;
            btnRow.Controls.Add(_btnUninstall, 0, 0);

            _btnInstall = new Button
            {
                Text = alreadyInstalled ? "Update MicLock" : "Install MicLock",
                FlatStyle = FlatStyle.Flat,
                BackColor = AccentBlue,
                ForeColor = Color.White,
                Font = _fontBold,
                Size = new Size(S(164), S(38)),
                Anchor = AnchorStyles.Right,
                Margin = new Padding(0),
                Cursor = Cursors.Hand
            };
            _btnInstall.FlatAppearance.BorderSize = 0;
            _btnInstall.FlatAppearance.MouseOverBackColor = AccentBlueHover;
            _btnInstall.Click += OnInstallClick;
            btnRow.Controls.Add(_btnInstall, 1, 0);

            root.Controls.Add(btnRow, 0, 4);
            Controls.Add(root);
            AcceptButton = _btnInstall;
            Shown += delegate { _btnInstall.Focus(); };

            ResumeLayout(true);
        }

        private TableLayoutPanel CreateCard(int width, int rows, int bottomMargin)
        {
            var card = new TableLayoutPanel
            {
                ColumnCount = 1,
                RowCount = rows,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = BgCard,
                Padding = new Padding(S(14), S(12), S(14), S(12)),
                Margin = new Padding(0, 0, 0, bottomMargin),
                MinimumSize = new Size(width, 0),
                MaximumSize = new Size(width, 0)
            };
            card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            card.Paint += delegate(object s, PaintEventArgs e)
            {
                e.Graphics.DrawRectangle(_borderPen, 0, 0, card.Width - 1, card.Height - 1);
            };
            return card;
        }

        private CheckBox CreateCheck(string text, bool isChecked)
        {
            return new CheckBox
            {
                Text = text,
                ForeColor = TextPrimary,
                AutoSize = true,
                Checked = isChecked,
                Margin = new Padding(0, S(2), 0, S(4)),
                Cursor = Cursors.Hand
            };
        }

        private Button CreateSecondaryButton(string text, int w, int h)
        {
            var btn = new Button
            {
                Text = text,
                FlatStyle = FlatStyle.Flat,
                BackColor = BgInput,
                ForeColor = TextPrimary,
                Size = new Size(w, h),
                Margin = new Padding(0),
                Cursor = Cursors.Hand
            };
            btn.FlatAppearance.BorderColor = BorderCard;
            btn.FlatAppearance.BorderSize = 1;
            btn.FlatAppearance.MouseOverBackColor = Color.FromArgb(42, 47, 59);
            return btn;
        }

        private void OnInstallClick(object sender, EventArgs e)
        {
            string dir = (_txtPath.Text ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(dir))
            {
                _lblStatus.Text = "Please choose a valid installation folder.";
                _lblStatus.ForeColor = AccentRed;
                return;
            }

            _btnInstall.Enabled = false;
            _btnUninstall.Enabled = false;
            try
            {
                InstallerEngine.Install(dir, _chkStartMenu.Checked, _chkDesktop.Checked, _chkStartup.Checked, _chkLaunch.Checked);
                _lblStatus.Text = "Installed successfully to " + dir;
                _lblStatus.ForeColor = AccentGreen;
                _btnInstall.Text = "Close";
                _btnInstall.Enabled = true;
                _btnInstall.Click -= OnInstallClick;
                _btnInstall.Click += delegate { Close(); };
            }
            catch (Exception ex)
            {
                _lblStatus.Text = "Installation failed: " + ex.Message;
                _lblStatus.ForeColor = AccentRed;
                _btnInstall.Enabled = true;
                _btnUninstall.Enabled = true;
            }
        }

        private void OnUninstallClick(object sender, EventArgs e)
        {
            var confirm = MessageBox.Show(
                "Uninstall MicLock from this computer?",
                "Uninstall MicLock",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question);
            if (confirm != DialogResult.Yes) return;

            try
            {
                InstallerEngine.Uninstall(false);
                _lblStatus.Text = "MicLock has been uninstalled.";
                _lblStatus.ForeColor = AccentGreen;
                _btnUninstall.Visible = false;
                _btnInstall.Text = "Install MicLock";
            }
            catch (Exception ex)
            {
                _lblStatus.Text = "Uninstall failed: " + ex.Message;
                _lblStatus.ForeColor = AccentRed;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try
            {
                int useDark = 1;
                // 20 = DWMWA_USE_IMMERSIVE_DARK_MODE (Windows 10 2004+ / Windows 11)
                DwmSetWindowAttribute(Handle, 20, ref useDark, sizeof(int));
            }
            catch { }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_borderPen != null) _borderPen.Dispose();
                if (_fontRegular != null) _fontRegular.Dispose();
                if (_fontTitle != null) _fontTitle.Dispose();
                if (_fontSub != null) _fontSub.Dispose();
                if (_fontSection != null) _fontSection.Dispose();
                if (_fontBold != null) _fontBold.Dispose();
            }
            base.Dispose(disposing);
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
    }
}
