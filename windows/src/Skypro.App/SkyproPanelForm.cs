using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Forms;
using Skypro.Core;
using Skypro.Core.Common;

namespace Skypro.App
{
    // Light-mode anchored popover panel mirroring src/ui/SkyProViews.swift:
    //   - Width: 372px, rounded corners, exact Skypro palette
    //   - State A (Setup Gate): 3 prerequisites; switches hidden until ALL 3 pass
    //   - State B (Unlocked Dashboard): Mirror toggle, Kernel VHID toggle, live telemetry
    //   - Footer: Built-in Test / Close Test button + overflow menu
    public sealed class SkyproPanelForm : Form
    {
        public const string AppVersion = "0.1.0";
        private const int PanelWidth = 372;

        // Skypro Light-Mode Palette (matching SkyProViews.swift)
        private static readonly Color CanvasTop = Color.FromArgb(252, 253, 255);
        private static readonly Color CanvasBottom = Color.FromArgb(242, 247, 255);
        private static readonly Color CardFill = Color.White;
        private static readonly Color CardBorder = Color.FromArgb(222, 232, 245);
        private static readonly Color PanelBorder = Color.FromArgb(204, 219, 240);
        private static readonly Color InkPrimary = Color.FromArgb(20, 28, 46);
        private static readonly Color InkSecondary = Color.FromArgb(107, 120, 143);
        private static readonly Color InkTertiary = Color.FromArgb(143, 156, 176);
        private static readonly Color SkyBlue = Color.FromArgb(26, 117, 252);
        private static readonly Color Emerald = Color.FromArgb(13, 173, 115);
        private static readonly Color Amber = Color.FromArgb(194, 112, 15);
        private static readonly Color AmberBg = Color.FromArgb(252, 240, 217);

        private readonly CoreEngine _engine;
        private readonly Action _onToggleTester;
        private readonly Func<bool> _isTesterRunning;
        private readonly Action _onQuit;
        private readonly ContextMenuStrip _overflowMenu;

        private Label _subtitleLabel;
        private Label _statusPill;
        private Panel _bodyHost;
        private Button _testBtn;
        private Button _moreBtn;
        private Label _toastLabel;
        private Timer _toastTimer;
        private SkyproStatusSnapshot _lastSnap;
        private bool _lastBuiltReadyState;
        private bool _hasBuiltOnce;

        public SkyproPanelForm(
            CoreEngine engine,
            Action onToggleTester,
            Func<bool> isTesterRunning,
            Action onQuit)
        {
            _engine = engine;
            _onToggleTester = onToggleTester;
            _isTesterRunning = isTesterRunning;
            _onQuit = onQuit;
            _overflowMenu = BuildOverflowMenu();

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            DoubleBuffered = true;
            BackColor = CanvasTop;
            Width = PanelWidth;
            Height = 320;
            KeyPreview = true;

            BuildChrome();

            _toastTimer = new Timer();
            _toastTimer.Interval = 3200;
            _toastTimer.Tick += delegate
            {
                _toastTimer.Stop();
                if (_toastLabel != null)
                {
                    _toastLabel.Visible = false;
                    ResizeToContent();
                }
            };

            Deactivate += delegate { Hide(); };
            KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Escape)
                {
                    Hide();
                }
            };

            Localization.Shared.Changed += delegate
            {
                if (IsHandleCreated)
                {
                    BeginInvoke(new Action(delegate { RefreshState(_lastSnap, true); }));
                }
            };
        }

        private void BuildChrome()
        {
            // Header
            Label logo = new Label();
            logo.Text = "S";
            logo.Font = new Font("Segoe UI", 14f, FontStyle.Bold);
            logo.ForeColor = Color.White;
            logo.BackColor = SkyBlue;
            logo.TextAlign = ContentAlignment.MiddleCenter;
            logo.Bounds = new Rectangle(14, 14, 34, 34);
            Controls.Add(logo);

            Label title = new Label();
            title.Text = "Skypro";
            title.Font = new Font("Segoe UI", 12f, FontStyle.Bold);
            title.ForeColor = InkPrimary;
            title.BackColor = Color.Transparent;
            title.AutoSize = true;
            title.Location = new Point(56, 12);
            Controls.Add(title);

            Label ver = new Label();
            ver.Text = "v" + AppVersion;
            ver.Font = new Font("Consolas", 8.5f, FontStyle.Bold);
            ver.ForeColor = InkTertiary;
            ver.BackColor = Color.Transparent;
            ver.AutoSize = true;
            ver.Location = new Point(120, 17);
            Controls.Add(ver);

            _subtitleLabel = new Label();
            _subtitleLabel.Font = new Font("Segoe UI", 8.5f);
            _subtitleLabel.ForeColor = InkSecondary;
            _subtitleLabel.BackColor = Color.Transparent;
            _subtitleLabel.AutoSize = false;
            _subtitleLabel.Bounds = new Rectangle(56, 33, 210, 18);
            Controls.Add(_subtitleLabel);

            _statusPill = new Label();
            _statusPill.Font = new Font("Segoe UI", 8.5f, FontStyle.Bold);
            _statusPill.TextAlign = ContentAlignment.MiddleCenter;
            _statusPill.Bounds = new Rectangle(PanelWidth - 88, 19, 74, 24);
            Controls.Add(_statusPill);

            // Dynamic body container
            _bodyHost = new Panel();
            _bodyHost.BackColor = Color.Transparent;
            _bodyHost.Bounds = new Rectangle(14, 58, PanelWidth - 28, 180);
            Controls.Add(_bodyHost);

            // Optional toast banner
            _toastLabel = new Label();
            _toastLabel.Visible = false;
            _toastLabel.Font = new Font("Segoe UI", 8.5f);
            _toastLabel.ForeColor = InkPrimary;
            _toastLabel.BackColor = Color.FromArgb(232, 241, 255);
            _toastLabel.TextAlign = ContentAlignment.MiddleLeft;
            _toastLabel.Padding = new Padding(8, 0, 8, 0);
            _toastLabel.Bounds = new Rectangle(14, 246, PanelWidth - 28, 28);
            Controls.Add(_toastLabel);

            // Footer buttons
            _testBtn = new Button();
            _testBtn.FlatStyle = FlatStyle.Flat;
            _testBtn.FlatAppearance.BorderColor = CardBorder;
            _testBtn.BackColor = Color.White;
            _testBtn.ForeColor = InkPrimary;
            _testBtn.Font = new Font("Segoe UI", 9f, FontStyle.Bold);
            _testBtn.Cursor = Cursors.Hand;
            _testBtn.Bounds = new Rectangle(14, 280, PanelWidth - 70, 32);
            _testBtn.Click += delegate
            {
                if (_onToggleTester != null) _onToggleTester();
                UpdateFooterLabels();
            };
            Controls.Add(_testBtn);

            _moreBtn = new Button();
            _moreBtn.Text = "...";
            _moreBtn.FlatStyle = FlatStyle.Flat;
            _moreBtn.FlatAppearance.BorderColor = CardBorder;
            _moreBtn.BackColor = Color.White;
            _moreBtn.ForeColor = InkPrimary;
            _moreBtn.Font = new Font("Segoe UI", 9f, FontStyle.Bold);
            _moreBtn.Cursor = Cursors.Hand;
            _moreBtn.Bounds = new Rectangle(PanelWidth - 50, 280, 36, 32);
            _moreBtn.Click += delegate
            {
                _overflowMenu.Show(_moreBtn, new Point(0, _moreBtn.Height));
            };
            Controls.Add(_moreBtn);
        }

        private ContextMenuStrip BuildOverflowMenu()
        {
            ContextMenuStrip menu = new ContextMenuStrip();

            ToolStripMenuItem langAuto = new ToolStripMenuItem("Language: Auto");
            langAuto.Click += delegate { Localization.Shared.SetLanguage(AppLanguageSetting.Auto, true); };
            ToolStripMenuItem langZh = new ToolStripMenuItem("语言: 简体中文");
            langZh.Click += delegate { Localization.Shared.SetLanguage(AppLanguageSetting.Zh, true); };
            ToolStripMenuItem langEn = new ToolStripMenuItem("Language: English");
            langEn.Click += delegate { Localization.Shared.SetLanguage(AppLanguageSetting.En, true); };

            ToolStripMenuItem openLog = new ToolStripMenuItem("Open Log Folder / 打开日志目录");
            openLog.Click += delegate
            {
                try
                {
                    string dir = Path.GetDirectoryName(_engine.LogFilePath);
                    if (!string.IsNullOrEmpty(dir))
                    {
                        if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                        Process.Start("explorer.exe", dir);
                    }
                }
                catch (Exception ex)
                {
                    ShowToast(ex.Message);
                }
            };

            ToolStripMenuItem copyPipe = new ToolStripMenuItem("Copy Control Pipe / 复制控制管道");
            copyPipe.Click += delegate
            {
                try
                {
                    Clipboard.SetText(_engine.ControlPipeName);
                    ShowToast(Localization.Shared.S("已复制控制管道路径", "Copied control pipe path"));
                }
                catch (Exception ex)
                {
                    ShowToast(ex.Message);
                }
            };

            ToolStripMenuItem uninstall = new ToolStripMenuItem("Uninstall Kernel VHID Driver… / 卸载内核驱动…");
            uninstall.Click += delegate { RunElevatedDriverScript("uninstall_vhid.ps1", true); };

            ToolStripMenuItem quit = new ToolStripMenuItem("Quit Skypro / 退出");
            quit.Click += delegate { if (_onQuit != null) _onQuit(); };

            menu.Items.Add(langAuto);
            menu.Items.Add(langZh);
            menu.Items.Add(langEn);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(copyPipe);
            menu.Items.Add(openLog);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(uninstall);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(quit);
            return menu;
        }

        public void RefreshState(SkyproStatusSnapshot snap, bool forceRebuild)
        {
            _lastSnap = snap;
            Localization l = Localization.Shared;

            _subtitleLabel.Text = snap.AllPrerequisitesReady
                ? l.S("底层镜像 · 内核虚拟 HID", "Window Mirror · Kernel HID")
                : l.S("完成准入校验后自动解锁开关", "Complete setup to unlock switches");

            _statusPill.Text = snap.AllPrerequisitesReady ? l.S("已就绪", "Ready") : l.S("未就绪", "Setup");
            _statusPill.ForeColor = snap.AllPrerequisitesReady ? Emerald : Amber;
            _statusPill.BackColor = snap.AllPrerequisitesReady ? Color.FromArgb(227, 247, 239) : AmberBg;

            if (!_hasBuiltOnce || forceRebuild || _lastBuiltReadyState != snap.AllPrerequisitesReady)
            {
                _hasBuiltOnce = true;
                _lastBuiltReadyState = snap.AllPrerequisitesReady;
                RebuildBody(snap);
            }
            UpdateFooterLabels();
            ResizeToContent();
        }

        private void RebuildBody(SkyproStatusSnapshot snap)
        {
            _bodyHost.SuspendLayout();
            while (_bodyHost.Controls.Count > 0)
            {
                Control c = _bodyHost.Controls[0];
                _bodyHost.Controls.RemoveAt(0);
                c.Dispose();
            }

            if (snap.AllPrerequisitesReady)
            {
                BuildUnlockedDashboard(snap);
            }
            else
            {
                BuildSetupGate(snap);
            }
            _bodyHost.ResumeLayout(true);
        }

        private void BuildSetupGate(SkyproStatusSnapshot snap)
        {
            Localization l = Localization.Shared;
            int w = _bodyHost.Width;
            int y = 0;

            Panel card = CreateCardPanel(0, 0, w, 206);
            card.Controls.Add(BuildPrerequisiteRow(
                y, w,
                l.S("窗口捕获接口", "Capture API"),
                snap.CaptureApiReady
                    ? l.S("已就绪 (Win10 2004+)", "Ready (Win10 2004+)")
                    : l.S("需要 Windows 10 2004 或更高版本", "Requires Windows 10 2004+"),
                snap.CaptureApiReady,
                null,
                null));
            y += 64;
            card.Controls.Add(CreateDivider(y, w));
            y += 1;

            card.Controls.Add(BuildPrerequisiteRow(
                y, w,
                l.S("低级输入钩子", "Input Hooks"),
                snap.InputHooksReady
                    ? l.S("WH_MOUSE_LL + WH_KEYBOARD_LL 已就绪", "WH_MOUSE_LL + WH_KEYBOARD_LL active")
                    : l.S("安装失败，请点击重试", "Failed to install, retry"),
                snap.InputHooksReady,
                l.S("重试", "Retry"),
                delegate { _engine.ProbeVhidNow(); RefreshState(_engine.PollSnapshot(), true); }));
            y += 64;
            card.Controls.Add(CreateDivider(y, w));
            y += 1;

            card.Controls.Add(BuildPrerequisiteRow(
                y, w,
                l.S("内核虚拟 HID 驱动", "Kernel Virtual HID"),
                snap.VhidReady
                    ? l.S("已就绪 (" + snap.BackendName + ")", "Ready (" + snap.BackendName + ")")
                    : l.S("需安装签名 Interception 或 VHF 驱动", "Install signed Interception or VHF"),
                snap.VhidReady,
                l.S("一键安装", "Install"),
                delegate { RunElevatedDriverScript("install_vhid.ps1", false); }));

            _bodyHost.Controls.Add(card);

            Label note = new Label();
            note.Text = l.S(
                "注：严格遵循「零进程注入 / 无 Hook」，Windows 内核阻止跨进程抓取 WDA_EXCLUDEFROMCAPTURE 窗口像素。",
                "Note: Zero injection. Windows DWM blocks cross-process capture of WDA_EXCLUDEFROMCAPTURE frames.");
            note.Font = new Font("Segoe UI", 8f);
            note.ForeColor = InkSecondary;
            note.Bounds = new Rectangle(2, 212, w - 4, 34);
            _bodyHost.Controls.Add(note);
            _bodyHost.Height = 248;
        }

        private Panel BuildPrerequisiteRow(int y, int width, string title, string subtitle, bool ready, string btnText, Action onAction)
        {
            Panel row = new Panel();
            row.Bounds = new Rectangle(0, y, width, 64);
            row.BackColor = Color.Transparent;

            Label dot = new Label();
            dot.Bounds = new Rectangle(12, 26, 10, 10);
            dot.BackColor = ready ? Emerald : Amber;
            row.Controls.Add(dot);

            Label t = new Label();
            t.Text = title;
            t.Font = new Font("Segoe UI", 9.5f, FontStyle.Bold);
            t.ForeColor = InkPrimary;
            t.Bounds = new Rectangle(30, 12, width - 130, 20);
            row.Controls.Add(t);

            Label sub = new Label();
            sub.Text = subtitle;
            sub.Font = new Font("Segoe UI", 8f);
            sub.ForeColor = ready ? Emerald : InkSecondary;
            sub.Bounds = new Rectangle(30, 33, width - 125, 22);
            row.Controls.Add(sub);

            if (!ready && !string.IsNullOrEmpty(btnText) && onAction != null)
            {
                Button b = new Button();
                b.Text = btnText;
                b.FlatStyle = FlatStyle.Flat;
                b.FlatAppearance.BorderColor = SkyBlue;
                b.BackColor = SkyBlue;
                b.ForeColor = Color.White;
                b.Font = new Font("Segoe UI", 8f, FontStyle.Bold);
                b.Cursor = Cursors.Hand;
                b.Bounds = new Rectangle(width - 84, 18, 72, 28);
                b.Click += delegate { onAction(); };
                row.Controls.Add(b);
            }
            return row;
        }

        private void BuildUnlockedDashboard(SkyproStatusSnapshot snap)
        {
            Localization l = Localization.Shared;
            int w = _bodyHost.Width;
            Panel card = CreateCardPanel(0, 0, w, 134);

            card.Controls.Add(BuildSwitchRow(
                0, w,
                l.S("防截屏窗口镜像", "Anti-Capture Mirror"),
                l.S("受保护窗口: " + snap.ProtectedWindows + "  镜像: " + snap.MirrorWindows,
                    "Protected: " + snap.ProtectedWindows + "  Mirrors: " + snap.MirrorWindows),
                snap.MirrorEnabled,
                delegate
                {
                    _engine.SetMirrorEnabled(!_engine.PollSnapshot().MirrorEnabled);
                    RefreshState(_engine.PollSnapshot(), true);
                }));

            card.Controls.Add(CreateDivider(66, w));

            card.Controls.Add(BuildSwitchRow(
                67, w,
                l.S("内核虚拟 HID 输入", "Kernel Virtual HID"),
                l.S("后端: " + snap.BackendName + "  转发: " + snap.VhidRelayCount,
                    "Backend: " + snap.BackendName + "  Relayed: " + snap.VhidRelayCount),
                snap.VhidInputEnabled,
                delegate
                {
                    bool next = !_engine.PollSnapshot().VhidInputEnabled;
                    _engine.SetInputMode(next ? "vhid" : "off");
                    RefreshState(_engine.PollSnapshot(), true);
                }));

            _bodyHost.Controls.Add(card);

            Label stats = new Label();
            stats.Text = l.S(
                "帧数: " + snap.CapturedFrames + " · DWM跨进程屏蔽: " + snap.CrossProcessWdaBlockedCount + " · Unicode直通: " + snap.UnicodePassthroughCount,
                "Frames: " + snap.CapturedFrames + " · DWM blocked: " + snap.CrossProcessWdaBlockedCount + " · Unicode pass: " + snap.UnicodePassthroughCount);
            stats.Font = new Font("Consolas", 7.8f);
            stats.ForeColor = InkSecondary;
            stats.Bounds = new Rectangle(4, 142, w - 8, 20);
            _bodyHost.Controls.Add(stats);
            _bodyHost.Height = 166;
        }

        private Panel BuildSwitchRow(int y, int width, string title, string subtitle, bool on, Action onToggle)
        {
            Panel row = new Panel();
            row.Bounds = new Rectangle(0, y, width, 66);

            Label t = new Label();
            t.Text = title;
            t.Font = new Font("Segoe UI", 9.5f, FontStyle.Bold);
            t.ForeColor = InkPrimary;
            t.Bounds = new Rectangle(14, 13, width - 104, 20);
            row.Controls.Add(t);

            Label sub = new Label();
            sub.Text = subtitle;
            sub.Font = new Font("Segoe UI", 8f);
            sub.ForeColor = InkSecondary;
            sub.Bounds = new Rectangle(14, 34, width - 104, 18);
            row.Controls.Add(sub);

            Button toggle = new Button();
            toggle.Text = on ? Localization.Shared.S("已开启", "ON") : Localization.Shared.S("已暂停", "OFF");
            toggle.FlatStyle = FlatStyle.Flat;
            toggle.FlatAppearance.BorderColor = on ? Emerald : CardBorder;
            toggle.BackColor = on ? Emerald : Color.FromArgb(240, 244, 250);
            toggle.ForeColor = on ? Color.White : InkSecondary;
            toggle.Font = new Font("Segoe UI", 8.2f, FontStyle.Bold);
            toggle.Cursor = Cursors.Hand;
            toggle.Bounds = new Rectangle(width - 80, 19, 66, 28);
            toggle.Click += delegate { onToggle(); };
            row.Controls.Add(toggle);

            return row;
        }

        private static Panel CreateCardPanel(int x, int y, int w, int h)
        {
            Panel p = new Panel();
            p.BackColor = CardFill;
            p.Bounds = new Rectangle(x, y, w, h);
            p.BorderStyle = BorderStyle.FixedSingle;
            return p;
        }

        private static Label CreateDivider(int y, int width)
        {
            Label d = new Label();
            d.BackColor = CardBorder;
            d.Bounds = new Rectangle(12, y, width - 24, 1);
            return d;
        }

        private void UpdateFooterLabels()
        {
            bool running = _isTesterRunning != null && _isTesterRunning();
            _testBtn.Text = running
                ? Localization.Shared.S("关闭测试", "Close Test")
                : Localization.Shared.S("测试", "Test");
        }

        private void ResizeToContent()
        {
            int y = _bodyHost.Bottom + 8;
            if (_toastLabel.Visible)
            {
                _toastLabel.Top = y;
                y += _toastLabel.Height + 8;
            }
            _testBtn.Top = y;
            _moreBtn.Top = y;
            Height = y + _testBtn.Height + 13;
        }

        private void ShowToast(string message)
        {
            _toastLabel.Text = message;
            _toastLabel.Visible = true;
            ResizeToContent();
            _toastTimer.Stop();
            _toastTimer.Start();
        }

        private void RunElevatedDriverScript(string scriptName, bool lockBeforeUninstall)
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string scriptPath = Path.Combine(baseDir, "scripts", scriptName);
            if (!File.Exists(scriptPath))
            {
                scriptPath = Path.Combine(baseDir, "..", "scripts", scriptName);
            }
            if (!File.Exists(scriptPath))
            {
                ShowToast(Localization.Shared.S("未找到脚本: ", "Script not found: ") + scriptName);
                return;
            }

            if (lockBeforeUninstall)
            {
                _engine.ForceLockAndClearMirrors();
                RefreshState(_engine.PollSnapshot(), true);
            }

            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = "powershell.exe";
                psi.Arguments = "-ExecutionPolicy Bypass -File \"" + scriptPath + "\"";
                psi.Verb = "runas";
                psi.UseShellExecute = true;
                Process.Start(psi);
                ShowToast(Localization.Shared.S("已在管理员终端启动 " + scriptName, "Launched " + scriptName + " elevated"));
            }
            catch (Exception ex)
            {
                if (lockBeforeUninstall)
                {
                    _engine.ReleaseForceLock();
                    RefreshState(_engine.PollSnapshot(), true);
                }
                ShowToast(ex.Message);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            using (LinearGradientBrush bg = new LinearGradientBrush(ClientRectangle, CanvasTop, CanvasBottom, LinearGradientMode.Vertical))
            {
                e.Graphics.FillRectangle(bg, ClientRectangle);
            }
            using (Pen border = new Pen(PanelBorder, 1f))
            {
                e.Graphics.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _toastTimer.Dispose();
                _overflowMenu.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
