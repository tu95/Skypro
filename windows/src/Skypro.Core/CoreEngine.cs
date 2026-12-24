using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using Skypro.Core.Common;
using Skypro.Core.Control;
using Skypro.Core.Input;
using Skypro.Core.Mirror;
using Skypro.Core.Vhid;

namespace Skypro.Core
{
    public struct SkyproStatusSnapshot
    {
        public bool CaptureApiReady;
        public bool InputHooksReady;
        public bool VhidBridgeOnline;
        public bool VhidDriverActivated;
        public bool VhidDriverConnected;
        public bool VhidVersionMismatch;
        public bool VhidKbdReady;
        public bool VhidPointingReady;
        public bool VhidReady;
        public bool AllPrerequisitesReady;

        public bool MirrorEnabled;
        public bool VhidInputEnabled;
        public bool ForceLocked;
        public int MirrorWindows;
        public int ProtectedWindows;
        public ulong CapturedFrames;
        public ulong CrossProcessWdaBlockedCount;
        public ulong VhidRelayCount;
        public ulong VhidMouseMoveCount;
        public ulong UnicodePassthroughCount;
        public string BackendName;
        public string ControlPipeName;
        public string LogFilePath;
    }

    public sealed class CoreEngine : IControlEngineHost, IDisposable
    {
        private readonly object _logLock = new object();
        private readonly string _logPath;
        private readonly ForceLockStateMachine _forceLock = new ForceLockStateMachine();
        private readonly VhidBridgeServer _embeddedBridge;
        private readonly VhidBridgeClient _vhidClient;
        private readonly InputRelayEngine _inputRelay;
        private readonly BehindWindowMirrorManager _mirrorManager;
        private readonly ControlPipeServer _controlPipe;
        private readonly bool _startEmbeddedBridge;
        private bool _started;

        public string ControlPipeName
        {
            get { return _controlPipe.PipeName; }
        }

        public string BridgePipeName
        {
            get { return _vhidClient.PipeName; }
        }

        public string LogFilePath
        {
            get { return _logPath; }
        }

        public ForceLockStateMachine ForceLock
        {
            get { return _forceLock; }
        }

        public CoreEngine()
            : this(UuidStorage.DefaultControlPipeName, UuidStorage.DefaultBridgePipeName, null, true)
        {
        }

        public CoreEngine(string controlPipeName, string bridgePipeName, IVhidBackend customBackend, bool startEmbeddedBridge)
        {
            _logPath = UuidStorage.LogFilePath;
            _startEmbeddedBridge = startEmbeddedBridge;
            if (startEmbeddedBridge)
            {
                IVhidBackend backend = customBackend ?? VhidBridgeServer.CreateDefaultBackend(Log);
                _embeddedBridge = new VhidBridgeServer(bridgePipeName, backend, Log);
            }
            _vhidClient = new VhidBridgeClient(bridgePipeName);
            _inputRelay = new InputRelayEngine(_vhidClient, Log);
            _mirrorManager = new BehindWindowMirrorManager(new PrintWindowCaptureSource(), Log);
            _controlPipe = new ControlPipeServer(controlPipeName, this, Log);
        }

        public void Start()
        {
            if (_started)
            {
                return;
            }
            _started = true;
            Log("Skypro Windows Core starting: " + WinCompat.Summary());

            if (_startEmbeddedBridge && _embeddedBridge != null)
            {
                _embeddedBridge.Start();
            }

            bool savedMirror = UuidStorage.LoadMirrorEnabled(true);
            int savedMode = UuidStorage.LoadInputMode((int)InputMode.KernelVhid);
            _mirrorManager.Enabled = savedMirror;
            _inputRelay.Mode = savedMode == (int)InputMode.Off ? InputMode.Off : InputMode.KernelVhid;

            _inputRelay.Start();
            _mirrorManager.Start();
            _controlPipe.Start();

            ProbeVhidNow();
        }

        public void Stop()
        {
            if (!_started)
            {
                return;
            }
            _started = false;
            Log("Skypro Windows Core shutting down");
            _controlPipe.Stop();
            _mirrorManager.Stop();
            _inputRelay.Stop();
            if (_embeddedBridge != null)
            {
                _embeddedBridge.Stop();
            }
        }

        public void Log(string message)
        {
            try
            {
                string line = string.Format(
                    "[{0:yyyy-MM-dd HH:mm:ss.fff} pid={1}] {2}{3}",
                    DateTime.UtcNow,
                    Process.GetCurrentProcess().Id,
                    message,
                    Environment.NewLine);

                lock (_logLock)
                {
                    string dir = Path.GetDirectoryName(_logPath);
                    if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    {
                        Directory.CreateDirectory(dir);
                    }
                    File.AppendAllText(_logPath, line, Encoding.UTF8);
                }
            }
            catch
            {
            }
        }

        public SkyproStatusSnapshot ProbeVhidNow()
        {
            VhidBridgeReply reply;
            bool online = _vhidClient.ProbeStatus(out reply);
            bool vhidReady = online && reply.IsFullyReady;
            _forceLock.ObserveVhidReady(vhidReady, true);
            return ComputeSnapshot(reply, online, false);
        }

        public SkyproStatusSnapshot PollSnapshot()
        {
            VhidBridgeReply reply;
            bool online;
            _vhidClient.GetStatusSnapshot(out reply, out online);
            bool vhidReady = online && reply.IsFullyReady;
            _forceLock.ObserveVhidReady(vhidReady, false);
            return ComputeSnapshot(reply, online, true);
        }

        private SkyproStatusSnapshot ComputeSnapshot(VhidBridgeReply reply, bool online, bool fromCache)
        {
            bool captureOk = WinCompat.SupportsExcludeFromCapture;
            bool hooksOk = _inputRelay.HooksReady;
            bool vhidReady = online && reply.IsFullyReady;
            bool locked = _forceLock.IsActive;
            bool allReady = captureOk && hooksOk && vhidReady && !locked;

            _inputRelay.PrerequisitesReady = allReady;
            _mirrorManager.PrerequisitesReady = allReady;
            if (!allReady)
            {
                _inputRelay.ResetVirtualState(false);
            }

            SkyproStatusSnapshot snap = new SkyproStatusSnapshot();
            snap.CaptureApiReady = captureOk;
            snap.InputHooksReady = hooksOk;
            snap.VhidBridgeOnline = online;
            snap.VhidDriverActivated = reply.DriverActivated != 0;
            snap.VhidDriverConnected = reply.DriverConnected != 0;
            snap.VhidVersionMismatch = reply.VersionMismatch != 0;
            snap.VhidKbdReady = reply.KbdReady != 0;
            snap.VhidPointingReady = reply.PointingReady != 0;
            snap.VhidReady = vhidReady;
            snap.AllPrerequisitesReady = allReady;

            snap.MirrorEnabled = _mirrorManager.Enabled;
            snap.VhidInputEnabled = _inputRelay.Mode == InputMode.KernelVhid;
            snap.ForceLocked = locked;
            snap.MirrorWindows = _mirrorManager.MirrorWindowCount;
            snap.ProtectedWindows = _mirrorManager.ProtectedWindowCount;
            snap.CapturedFrames = unchecked((ulong)_mirrorManager.CapturedFrames);
            snap.CrossProcessWdaBlockedCount = unchecked((ulong)_mirrorManager.CrossProcessWdaBlockedCount);
            snap.VhidRelayCount = unchecked((ulong)_inputRelay.VhidRelayCount);
            snap.VhidMouseMoveCount = unchecked((ulong)_inputRelay.VhidMouseMoveCount);
            snap.UnicodePassthroughCount = unchecked((ulong)_inputRelay.UnicodePassthroughCount);
            snap.BackendName = _embeddedBridge != null ? _embeddedBridge.BackendKind.ToString() : "External";
            snap.ControlPipeName = _controlPipe.PipeName;
            snap.LogFilePath = _logPath;
            return snap;
        }

        public void ForceLockAndClearMirrors()
        {
            _forceLock.Engage();
            _inputRelay.PrerequisitesReady = false;
            _mirrorManager.PrerequisitesReady = false;
            _mirrorManager.ClearAllMirrors();
            _inputRelay.ResetVirtualState(true);
            Log("force-lock engaged and mirrors cleared");
        }

        public void ReleaseForceLock()
        {
            _forceLock.Release();
            ProbeVhidNow();
            Log("force-lock released");
        }

        public Dictionary<string, object> SetMirrorEnabled(bool enabled)
        {
            SkyproStatusSnapshot snap = PollSnapshot();
            if (enabled && !snap.AllPrerequisitesReady)
            {
                return Error("prerequisites not ready (Capture API, Input Hooks, and Kernel Virtual HID required)");
            }
            _mirrorManager.Enabled = enabled;
            UuidStorage.SaveMirrorEnabled(enabled);
            Log("mirror=" + (enabled ? 1 : 0));

            Dictionary<string, object> d = new Dictionary<string, object>();
            d["ok"] = true;
            d["mirror"] = enabled ? 1 : 0;
            d["mirrorWindows"] = _mirrorManager.MirrorWindowCount;
            return d;
        }

        public Dictionary<string, object> SetInputMode(string mode)
        {
            if (mode == "off")
            {
                _inputRelay.Mode = InputMode.Off;
                _inputRelay.ResetVirtualState(true);
                UuidStorage.SaveInputMode((int)InputMode.Off);
                Log("mode=off");
                Dictionary<string, object> d = new Dictionary<string, object>();
                d["ok"] = true;
                d["mode"] = "off";
                return d;
            }
            if (mode == "vhid" || mode == "on" || mode == "mode2" || mode == "mode2a")
            {
                SkyproStatusSnapshot snap = PollSnapshot();
                if (!snap.AllPrerequisitesReady)
                {
                    return Error("prerequisites not ready (Capture API, Input Hooks, and Kernel Virtual HID required)");
                }
                _inputRelay.Mode = InputMode.KernelVhid;
                UuidStorage.SaveInputMode((int)InputMode.KernelVhid);
                Log("mode=vhid");
                Dictionary<string, object> d = new Dictionary<string, object>();
                d["ok"] = true;
                d["mode"] = "vhid";
                return d;
            }
            return Error("invalid mode (use off|vhid)");
        }

        public Dictionary<string, object> ProbeVhidAndBuildStatus()
        {
            SkyproStatusSnapshot snap = ProbeVhidNow();
            return BuildStatusFromSnapshot(snap);
        }

        public Dictionary<string, object> BuildStatusDictionary()
        {
            SkyproStatusSnapshot snap = PollSnapshot();
            return BuildStatusFromSnapshot(snap);
        }

        private Dictionary<string, object> BuildStatusFromSnapshot(SkyproStatusSnapshot snap)
        {
            VhidBridgeReply vstat;
            bool vOnline;
            _vhidClient.GetStatusSnapshot(out vstat, out vOnline);

            Dictionary<string, object> counts = new Dictionary<string, object>();
            counts["vhidRelay"] = snap.VhidRelayCount;
            counts["vhidMouseMove"] = snap.VhidMouseMoveCount;
            counts["unicodePassthrough"] = snap.UnicodePassthroughCount;
            counts["physicalFastPath"] = unchecked((ulong)_inputRelay.PhysicalFastPathCount);
            counts["crossProcWdaBlocked"] = snap.CrossProcessWdaBlockedCount;

            Dictionary<string, object> vhid = new Dictionary<string, object>();
            vhid["bridgeOnline"] = vOnline ? 1 : 0;
            vhid["backend"] = snap.BackendName;
            vhid["driverActivated"] = vstat.DriverActivated;
            vhid["driverConnected"] = vstat.DriverConnected;
            vhid["versionMismatch"] = vstat.VersionMismatch;
            vhid["kbdReady"] = vstat.KbdReady;
            vhid["pointingReady"] = vstat.PointingReady;
            vhid["bridgePid"] = vstat.BridgePid;
            vhid["reportsSent"] = vstat.ReportsSent;

            Dictionary<string, object> d = new Dictionary<string, object>();
            d["ok"] = true;
            d["platform"] = "windows";
            d["pid"] = Process.GetCurrentProcess().Id;
            d["pipe"] = snap.ControlPipeName;
            d["socket"] = snap.ControlPipeName;
            d["prerequisitesReady"] = snap.AllPrerequisitesReady ? 1 : 0;
            d["mirror"] = snap.MirrorEnabled ? 1 : 0;
            d["mirrorMode"] = "global";
            d["mirrorWindows"] = snap.MirrorWindows;
            d["protectedWindows"] = snap.ProtectedWindows;
            d["frames"] = snap.CapturedFrames;
            d["tapReady"] = snap.InputHooksReady ? 1 : 0;
            d["tapLevel"] = snap.InputHooksReady ? "ll-hook-rt" : "none";
            d["mode"] = snap.VhidInputEnabled ? "vhid" : "off";
            d["scope"] = "global";
            d["compat"] = WinCompat.Summary();
            d["counts"] = counts;
            d["vhid"] = vhid;
            return d;
        }

        public Dictionary<string, object> InspectWindowsDictionary()
        {
            List<InspectedWindowInfo> wins = _mirrorManager.InspectVisibleWindows(30);
            List<object> list = new List<object>();
            for (int i = 0; i < wins.Count; i++)
            {
                InspectedWindowInfo w = wins[i];
                Dictionary<string, object> bounds = new Dictionary<string, object>();
                bounds["x"] = w.Bounds.Left;
                bounds["y"] = w.Bounds.Top;
                bounds["w"] = w.Bounds.Width;
                bounds["h"] = w.Bounds.Height;

                Dictionary<string, object> item = new Dictionary<string, object>();
                item["hwnd"] = w.Hwnd.ToInt64();
                item["wid"] = w.Hwnd.ToInt64();
                item["pid"] = w.Pid;
                item["owner"] = w.Owner;
                item["affinity"] = w.Affinity;
                item["protected"] = w.Protected ? 1 : 0;
                item["bounds"] = bounds;
                list.Add(item);
            }

            Dictionary<string, object> res = new Dictionary<string, object>();
            res["ok"] = true;
            res["windows"] = list;
            return res;
        }

        private static Dictionary<string, object> Error(string message)
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["ok"] = false;
            d["error"] = message;
            return d;
        }

        public void Dispose()
        {
            Stop();
            _controlPipe.Dispose();
            _mirrorManager.Dispose();
            _inputRelay.Dispose();
            if (_embeddedBridge != null)
            {
                _embeddedBridge.Dispose();
            }
        }
    }
}
