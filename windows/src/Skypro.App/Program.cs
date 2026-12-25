using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using Skypro.Core;
using Skypro.Core.Common;

namespace Skypro.App
{
    public static class Program
    {
        private static Mutex _singleInstanceMutex;

        [STAThread]
        public static int Main(string[] args)
        {
            bool createdNew;
            _singleInstanceMutex = new Mutex(true, @"Local\SkyproWindowsInstance", out createdNew);
            if (!createdNew)
            {
                return 0;
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            bool showSmokeOnly = false;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--smoke-check")
                {
                    showSmokeOnly = true;
                }
            }

            using (CoreEngine engine = new CoreEngine())
            {
                engine.Start();
                if (showSmokeOnly)
                {
                    SkyproStatusSnapshot s = engine.PollSnapshot();
                    Console.WriteLine("pipe=" + s.ControlPipeName + " ready=" + s.AllPrerequisitesReady + " hooks=" + s.InputHooksReady);
                    engine.Stop();
                    return 0;
                }

                using (SkyproTrayContext ctx = new SkyproTrayContext(engine))
                {
                    Application.Run(ctx);
                }
                engine.Stop();
            }

            if (_singleInstanceMutex != null)
            {
                _singleInstanceMutex.ReleaseMutex();
                _singleInstanceMutex.Dispose();
                _singleInstanceMutex = null;
            }
            return 0;
        }

        private sealed class SkyproTrayContext : ApplicationContext
        {
            private readonly CoreEngine _engine;
            private readonly NotifyIcon _trayIcon;
            private readonly ContextMenuStrip _trayMenu;
            private readonly ToolStripMenuItem _toggleAllItem;
            private readonly SkyproPanelForm _panel;
            private readonly System.Windows.Forms.Timer _pollTimer;
            private Process _testerProcess;
            private Icon _currentIcon;
            private int _lastIconActiveCount = -1;

            public SkyproTrayContext(CoreEngine engine)
            {
                _engine = engine;

                _trayMenu = new ContextMenuStrip();
                ToolStripMenuItem openItem = new ToolStripMenuItem("Open Skypro / 打开面板");
                openItem.Click += delegate { TogglePanel(true); };

                _toggleAllItem = new ToolStripMenuItem("Enable All / 全部开启");
                _toggleAllItem.Click += delegate { ToggleAllProtection(); };

                ToolStripMenuItem quitItem = new ToolStripMenuItem("Quit / 退出");
                quitItem.Click += delegate { ExitApp(); };

                _trayMenu.Items.Add(openItem);
                _trayMenu.Items.Add(_toggleAllItem);
                _trayMenu.Items.Add(new ToolStripSeparator());
                _trayMenu.Items.Add(quitItem);

                _trayIcon = new NotifyIcon();
                _trayIcon.Text = "Skypro";
                _trayIcon.Visible = true;
                _trayIcon.ContextMenuStrip = _trayMenu;
                _trayIcon.MouseClick += delegate(object sender, MouseEventArgs e)
                {
                    if (e.Button == MouseButtons.Left)
                    {
                        TogglePanel(!_panel.Visible);
                    }
                };

                _panel = new SkyproPanelForm(_engine, ToggleTester, IsTesterRunning, ExitApp);

                _pollTimer = new System.Windows.Forms.Timer();
                _pollTimer.Interval = 1200;
                _pollTimer.Tick += delegate { RefreshUi(); };
                _pollTimer.Start();

                RefreshUi();
            }

            private void RefreshUi()
            {
                SkyproStatusSnapshot snap = _engine.PollSnapshot();
                int activeCount = 0;
                if (snap.AllPrerequisitesReady)
                {
                    if (snap.MirrorEnabled) activeCount++;
                    if (snap.VhidInputEnabled) activeCount++;
                }

                if (_lastIconActiveCount != activeCount)
                {
                    _lastIconActiveCount = activeCount;
                    Icon next = TrayIconRenderer.CreatePaperPlaneIcon(activeCount, true);
                    Icon old = _currentIcon;
                    _currentIcon = next;
                    _trayIcon.Icon = next;
                    if (old != null) old.Dispose();
                }

                Localization l = Localization.Shared;
                if (snap.AllPrerequisitesReady && snap.MirrorEnabled && snap.VhidInputEnabled)
                {
                    _toggleAllItem.Text = l.S("全部暂停", "Pause All");
                }
                else
                {
                    _toggleAllItem.Text = l.S("全部开启", "Enable All");
                }

                if (_panel.Visible)
                {
                    _panel.RefreshState(snap, false);
                }
            }

            private void ToggleAllProtection()
            {
                SkyproStatusSnapshot snap = _engine.PollSnapshot();
                if (!snap.AllPrerequisitesReady)
                {
                    TogglePanel(true);
                    return;
                }
                bool bothOn = snap.MirrorEnabled && snap.VhidInputEnabled;
                bool target = !bothOn;
                _engine.SetMirrorEnabled(target);
                _engine.SetInputMode(target ? "vhid" : "off");
                RefreshUi();
            }

            private void TogglePanel(bool show)
            {
                if (!show)
                {
                    _panel.Hide();
                    return;
                }
                SkyproStatusSnapshot snap = _engine.PollSnapshot();
                _panel.RefreshState(snap, true);

                Screen screen = Screen.FromPoint(Cursor.Position);
                Rectangle frame = PanelGeometry.AnchoredFrame(
                    _panel.Size,
                    Cursor.Position,
                    screen.Bounds,
                    screen.WorkingArea);
                _panel.Location = frame.Location;
                _panel.Show();
                _panel.Activate();
            }

            private bool IsTesterRunning()
            {
                if (_testerProcess == null)
                {
                    return false;
                }
                try
                {
                    return !_testerProcess.HasExited;
                }
                catch
                {
                    return false;
                }
            }

            private void ToggleTester()
            {
                if (IsTesterRunning())
                {
                    try
                    {
                        _testerProcess.CloseMainWindow();
                        if (!_testerProcess.WaitForExit(1000))
                        {
                            _testerProcess.Kill();
                        }
                    }
                    catch
                    {
                    }
                    _testerProcess = null;
                    return;
                }

                string exe = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "SkyproTester.exe");
                if (!File.Exists(exe))
                {
                    return;
                }
                try
                {
                    ProcessStartInfo psi = new ProcessStartInfo();
                    psi.FileName = exe;
                    psi.Arguments = "--parent-pid " + Process.GetCurrentProcess().Id;
                    psi.UseShellExecute = false;
                    _testerProcess = Process.Start(psi);
                }
                catch
                {
                }
            }

            private void ExitApp()
            {
                _pollTimer.Stop();
                if (IsTesterRunning())
                {
                    try { _testerProcess.Kill(); } catch { }
                }
                _trayIcon.Visible = false;
                _panel.Hide();
                ExitThread();
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    _pollTimer.Dispose();
                    _panel.Dispose();
                    _trayIcon.Dispose();
                    _trayMenu.Dispose();
                    if (_currentIcon != null) _currentIcon.Dispose();
                }
                base.Dispose(disposing);
            }
        }
    }
}
