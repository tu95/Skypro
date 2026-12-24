using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Skypro.Core.Common;
using Skypro.Core.Input;
using Skypro.Core.Mirror;
using Skypro.Core.Native;
using Skypro.Core.Vhid;

namespace Skypro.Core.Control
{
    public interface IControlEngineHost
    {
        Dictionary<string, object> BuildStatusDictionary();
        Dictionary<string, object> ProbeVhidAndBuildStatus();
        Dictionary<string, object> InspectWindowsDictionary();
        Dictionary<string, object> SetMirrorEnabled(bool enabled);
        Dictionary<string, object> SetInputMode(string mode);
    }

    // UUID-isolated JSON-line Named Pipe control server (Windows counterpart to sd_control_socket.m).
    // Protected by kernel SDDL DACL (SYSTEM + current user SID only) and strict temp-dir screenshot validation.
    public sealed class ControlPipeServer : IDisposable
    {
        private readonly string _pipeName;
        private readonly IControlEngineHost _host;
        private readonly Action<string> _log;
        private Thread _acceptThread;
        private volatile bool _running;

        public string PipeName
        {
            get { return _pipeName; }
        }

        public ControlPipeServer(string pipeName, IControlEngineHost host, Action<string> log)
        {
            _pipeName = pipeName;
            _host = host;
            _log = log;
        }

        public void Start()
        {
            if (_running)
            {
                return;
            }
            _running = true;
            UuidStorage.RecordActiveControlPipe(_pipeName);
            _acceptThread = new Thread(AcceptLoop);
            _acceptThread.IsBackground = true;
            _acceptThread.Name = "Skypro.ControlPipe.Accept";
            _acceptThread.Start();
            if (_log != null)
            {
                _log("control-pipe started on " + _pipeName);
            }
        }

        public void Stop()
        {
            if (!_running)
            {
                return;
            }
            _running = false;
            IntPtr wake = NamedPipeHelper.ConnectClient(_pipeName, 200u);
            if (wake != Win32Native.INVALID_HANDLE_VALUE && wake != IntPtr.Zero)
            {
                Win32Native.CloseHandle(wake);
            }
            if (_acceptThread != null)
            {
                _acceptThread.Join(1000);
                _acceptThread = null;
            }
            UuidStorage.ClearActiveControlPipe();
            if (_log != null)
            {
                _log("control-pipe stopped");
            }
        }

        public static string SendRequest(string pipeName, Dictionary<string, object> request, uint timeoutMs)
        {
            IntPtr hPipe = NamedPipeHelper.ConnectClient(pipeName, timeoutMs);
            if (hPipe == Win32Native.INVALID_HANDLE_VALUE || hPipe == IntPtr.Zero)
            {
                return null;
            }
            try
            {
                string line = SimpleJson.Serialize(request);
                if (!NamedPipeHelper.WriteLineUtf8(hPipe, line))
                {
                    return null;
                }
                return NamedPipeHelper.ReadLineUtf8(hPipe, 65536);
            }
            finally
            {
                Win32Native.CloseHandle(hPipe);
            }
        }

        private void AcceptLoop()
        {
            while (_running)
            {
                IntPtr hPipe = NamedPipeHelper.CreateSecuredPipe(
                    _pipeName,
                    false,
                    Win32Native.PIPE_UNLIMITED_INSTANCES,
                    8192u);

                if (hPipe == Win32Native.INVALID_HANDLE_VALUE || hPipe == IntPtr.Zero)
                {
                    if (_running)
                    {
                        Thread.Sleep(50);
                    }
                    continue;
                }

                bool connected = Win32Native.ConnectNamedPipe(hPipe, IntPtr.Zero);
                if (!connected)
                {
                    int err = Marshal.GetLastWin32Error();
                    connected = (err == (int)Win32Native.ERROR_PIPE_CONNECTED);
                }

                if (!_running || !connected)
                {
                    Win32Native.CloseHandle(hPipe);
                    continue;
                }

                ThreadPool.QueueUserWorkItem(HandleClient, hPipe);
            }
        }

        private void HandleClient(object state)
        {
            IntPtr hPipe = (IntPtr)state;
            try
            {
                string line = NamedPipeHelper.ReadLineUtf8(hPipe, 65536);
                Dictionary<string, object> reply;
                if (string.IsNullOrEmpty(line))
                {
                    reply = ErrorReply("empty request");
                }
                else
                {
                    Dictionary<string, object> req;
                    try
                    {
                        req = SimpleJson.ParseObject(line);
                    }
                    catch (Exception ex)
                    {
                        reply = ErrorReply("invalid json: " + ex.Message);
                        NamedPipeHelper.WriteLineUtf8(hPipe, SimpleJson.Serialize(reply));
                        return;
                    }
                    reply = Dispatch(req);
                }
                NamedPipeHelper.WriteLineUtf8(hPipe, SimpleJson.Serialize(reply));
            }
            catch (Exception ex)
            {
                if (_log != null)
                {
                    _log("control-pipe error: " + ex.Message);
                }
            }
            finally
            {
                Win32Native.DisconnectNamedPipe(hPipe);
                Win32Native.CloseHandle(hPipe);
            }
        }

        public Dictionary<string, object> Dispatch(Dictionary<string, object> req)
        {
            string cmd = SimpleJson.GetString(req, "cmd", null);
            if (string.IsNullOrEmpty(cmd))
            {
                return ErrorReply("missing cmd");
            }

            if (cmd == "status")
            {
                return _host.BuildStatusDictionary();
            }
            if (cmd == "vhid_status")
            {
                return _host.ProbeVhidAndBuildStatus();
            }
            if (cmd == "inspect_windows")
            {
                return _host.InspectWindowsDictionary();
            }
            if (cmd == "mirror")
            {
                if (req.ContainsKey("enabled"))
                {
                    bool on;
                    if (!SimpleJson.TryGetBool(req, "enabled", out on))
                    {
                        return ErrorReply("invalid enabled (expected boolean)");
                    }
                    return _host.SetMirrorEnabled(on);
                }
                Dictionary<string, object> st = _host.BuildStatusDictionary();
                Dictionary<string, object> res = new Dictionary<string, object>();
                res["ok"] = true;
                res["mirror"] = st.ContainsKey("mirror") ? st["mirror"] : 0;
                res["mirrorWindows"] = st.ContainsKey("mirrorWindows") ? st["mirrorWindows"] : 0;
                return res;
            }
            if (cmd == "mode")
            {
                string mode = SimpleJson.GetString(req, "mode", null);
                if (string.IsNullOrEmpty(mode))
                {
                    return ErrorReply("missing mode (off|vhid)");
                }
                return _host.SetInputMode(mode);
            }
            if (cmd == "screenshot")
            {
                return HandleScreenshot(req);
            }
            if (cmd == "synth_click")
            {
                return HandleSynthClick(req);
            }
            return ErrorReply("unknown cmd: " + cmd);
        }

        public static bool ValidateSafeScreenshotPath(string requestedPath, out string resolvedPath, out string error)
        {
            resolvedPath = null;
            error = null;

            string tempRoot = Path.GetFullPath(Path.GetTempPath());
            if (!tempRoot.EndsWith("\\", StringComparison.Ordinal))
            {
                tempRoot += "\\";
            }

            string candidate = requestedPath;
            if (string.IsNullOrEmpty(candidate))
            {
                candidate = Path.Combine(tempRoot, "shot-" + Guid.NewGuid().ToString("N").Substring(0, 12) + ".png");
            }

            if (candidate.Contains(".."))
            {
                error = "path traversal rejected; must resolve under user temp dir";
                return false;
            }

            string full;
            try
            {
                full = Path.GetFullPath(candidate);
            }
            catch (Exception ex)
            {
                error = "invalid screenshot path: " + ex.Message;
                return false;
            }

            if (!full.StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase))
            {
                error = "path must resolve under user temp dir";
                return false;
            }

            string fileName = Path.GetFileName(full);
            if (string.IsNullOrEmpty(fileName) || fileName == "." || fileName == "..")
            {
                error = "invalid screenshot filename";
                return false;
            }

            if (File.Exists(full))
            {
                FileAttributes attrs = File.GetAttributes(full);
                if ((attrs & FileAttributes.ReparsePoint) != 0)
                {
                    error = "refusing to overwrite symlink/reparse point";
                    return false;
                }
            }

            string parentDir = Path.GetDirectoryName(full);
            if (string.IsNullOrEmpty(parentDir) || !Directory.Exists(parentDir))
            {
                error = "screenshot parent directory does not exist";
                return false;
            }

            resolvedPath = full;
            return true;
        }

        private Dictionary<string, object> HandleScreenshot(Dictionary<string, object> req)
        {
            string requestedPath = null;
            if (req.ContainsKey("path") && req["path"] != null)
            {
                requestedPath = req["path"] as string;
                if (requestedPath == null)
                {
                    return ErrorReply("invalid path (expected string)");
                }
            }

            string safePath;
            string err;
            if (!ValidateSafeScreenshotPath(requestedPath, out safePath, out err))
            {
                return ErrorReply(err);
            }

            string rectArg = SimpleJson.GetString(req, "rect", null);
            Rectangle bounds;
            if (!string.IsNullOrEmpty(rectArg))
            {
                if (!TryParseRect(rectArg, out bounds))
                {
                    return ErrorReply("invalid rect format (expected x,y,w,h)");
                }
            }
            else
            {
                bounds = new Rectangle(
                    Win32Native.GetSystemMetrics(Win32Native.SM_XVIRTUALSCREEN),
                    Win32Native.GetSystemMetrics(Win32Native.SM_YVIRTUALSCREEN),
                    Math.Max(1, Win32Native.GetSystemMetrics(Win32Native.SM_CXVIRTUALSCREEN)),
                    Math.Max(1, Win32Native.GetSystemMetrics(Win32Native.SM_CYVIRTUALSCREEN)));
            }

            try
            {
                using (Bitmap bmp = new Bitmap(bounds.Width, bounds.Height))
                {
                    using (Graphics g = Graphics.FromImage(bmp))
                    {
                        g.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bounds.Size);
                    }
                    bmp.Save(safePath, ImageFormat.Png);
                }
            }
            catch (Exception ex)
            {
                return ErrorReply("screenshot failed: " + ex.Message);
            }

            Dictionary<string, object> st = _host.BuildStatusDictionary();
            Dictionary<string, object> ok = new Dictionary<string, object>();
            ok["ok"] = true;
            ok["path"] = safePath;
            ok["mirror"] = st.ContainsKey("mirror") ? st["mirror"] : 0;
            ok["mirrorWindows"] = st.ContainsKey("mirrorWindows") ? st["mirrorWindows"] : 0;
            return ok;
        }

        private Dictionary<string, object> HandleSynthClick(Dictionary<string, object> req)
        {
            double x, y;
            if (!SimpleJson.TryGetDouble(req, "x", out x) || !SimpleJson.TryGetDouble(req, "y", out y))
            {
                return ErrorReply("missing numeric x/y");
            }
            if (double.IsNaN(x) || double.IsInfinity(x) || double.IsNaN(y) || double.IsInfinity(y) ||
                Math.Abs(x) > 100000.0 || Math.Abs(y) > 100000.0)
            {
                return ErrorReply("coordinates out of range");
            }

            PostSyntheticLeftClick((int)Math.Round(x), (int)Math.Round(y));
            Dictionary<string, object> ok = new Dictionary<string, object>();
            ok["ok"] = true;
            ok["x"] = (int)Math.Round(x);
            ok["y"] = (int)Math.Round(y);
            return ok;
        }

        public static void PostSyntheticLeftClick(int x, int y)
        {
            int vx = Win32Native.GetSystemMetrics(Win32Native.SM_XVIRTUALSCREEN);
            int vy = Win32Native.GetSystemMetrics(Win32Native.SM_YVIRTUALSCREEN);
            int vw = Math.Max(1, Win32Native.GetSystemMetrics(Win32Native.SM_CXVIRTUALSCREEN));
            int vh = Math.Max(1, Win32Native.GetSystemMetrics(Win32Native.SM_CYVIRTUALSCREEN));

            int normX = (int)Math.Round(((x - vx) * 65535.0) / Math.Max(1, vw - 1));
            int normY = (int)Math.Round(((y - vy) * 65535.0) / Math.Max(1, vh - 1));

            Win32Native.INPUT[] inputs = new Win32Native.INPUT[3];
            inputs[0].type = Win32Native.INPUT_MOUSE;
            inputs[0].U.mi.dx = normX;
            inputs[0].U.mi.dy = normY;
            inputs[0].U.mi.dwFlags = Win32Native.MOUSEEVENTF_MOVE | Win32Native.MOUSEEVENTF_ABSOLUTE | Win32Native.MOUSEEVENTF_VIRTUALDESK;

            inputs[1].type = Win32Native.INPUT_MOUSE;
            inputs[1].U.mi.dwFlags = Win32Native.MOUSEEVENTF_LEFTDOWN;

            inputs[2].type = Win32Native.INPUT_MOUSE;
            inputs[2].U.mi.dwFlags = Win32Native.MOUSEEVENTF_LEFTUP;

            Win32Native.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(Win32Native.INPUT)));
        }

        private static bool TryParseRect(string s, out Rectangle rect)
        {
            rect = Rectangle.Empty;
            string[] parts = s.Split(',');
            if (parts.Length != 4)
            {
                return false;
            }
            int x, y, w, h;
            if (!int.TryParse(parts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out x) ||
                !int.TryParse(parts[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out y) ||
                !int.TryParse(parts[2].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out w) ||
                !int.TryParse(parts[3].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out h))
            {
                return false;
            }
            if (w <= 0 || h <= 0 || w > 16384 || h > 16384)
            {
                return false;
            }
            rect = new Rectangle(x, y, w, h);
            return true;
        }

        private static Dictionary<string, object> ErrorReply(string message)
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["ok"] = false;
            d["error"] = message;
            return d;
        }

        public void Dispose()
        {
            Stop();
        }
    }
}
