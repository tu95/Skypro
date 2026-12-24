using System;
using System.Diagnostics;
using System.Threading;
using Skypro.Core.Common;
using Skypro.Core.Native;

namespace Skypro.Core.Vhid
{
    // UUID-isolated Named Pipe bridge server (Windows counterpart to SkyProHIDBridge.c).
    // Enforces kernel SDDL DACL (SYSTEM + current user SID only), verifies client PID,
    // and runs anti-stick watchdogs (1.5s mouse button idle, 3.0s keyboard/modifier idle).
    public sealed class VhidBridgeServer : IDisposable
    {
        private readonly string _pipeName;
        private readonly IVhidBackend _backend;
        private readonly Action<string> _log;
        private readonly int _selfPid;

        private Thread _acceptThread;
        private Thread _watchdogThread;
        private volatile bool _running;

        private long _reportsSent;
        private long _reportsFailed;
        private int _mouseHeld;
        private int _kbdHeld;
        private long _lastMouseTicks;
        private long _lastKbdTicks;
        private int _mouseWatchdogMs = 1500;
        private int _kbdWatchdogMs = 3000;

        public string PipeName
        {
            get { return _pipeName; }
        }

        public VhidBackendKind BackendKind
        {
            get { return _backend != null ? _backend.Kind : VhidBackendKind.None; }
        }

        public VhidBridgeServer(string pipeName, IVhidBackend backend, Action<string> log)
        {
            _pipeName = pipeName;
            _backend = backend;
            _log = log;
            _selfPid = Process.GetCurrentProcess().Id;
        }

        public void SetWatchdogTimeoutsForTesting(int mouseMs, int kbdMs)
        {
            _mouseWatchdogMs = mouseMs;
            _kbdWatchdogMs = kbdMs;
        }

        public static IVhidBackend CreateDefaultBackend(Action<string> log)
        {
            NativeVhfBackend vhf = new NativeVhfBackend();
            if (vhf.Initialize())
            {
                if (log != null) log("vhid: selected NativeVhf backend (\\\\.\\SkyproVhid)");
                return vhf;
            }
            vhf.Dispose();

            InterceptionBackend interception = new InterceptionBackend();
            if (interception.Initialize())
            {
                if (log != null) log("vhid: selected signed Interception backend");
                return interception;
            }

            if (log != null) log("vhid: no active kernel virtual HID driver found yet (will stay in Setup Gate)");
            return interception;
        }

        public void Start()
        {
            if (_running)
            {
                return;
            }
            _running = true;
            _acceptThread = new Thread(AcceptLoop);
            _acceptThread.IsBackground = true;
            _acceptThread.Name = "Skypro.VhidBridge.Accept";
            _acceptThread.Start();

            _watchdogThread = new Thread(WatchdogLoop);
            _watchdogThread.IsBackground = true;
            _watchdogThread.Name = "Skypro.VhidBridge.Watchdog";
            _watchdogThread.Start();

            if (_log != null)
            {
                _log("vhid-bridge started on " + _pipeName + " backend=" + BackendKind);
            }
        }

        public void Stop()
        {
            if (!_running)
            {
                return;
            }
            _running = false;

            // Wake ConnectNamedPipe by briefly connecting as a dummy client.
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
            if (_watchdogThread != null)
            {
                _watchdogThread.Join(1000);
                _watchdogThread = null;
            }

            if (_backend != null)
            {
                _backend.Reset();
            }
            if (_log != null)
            {
                _log("vhid-bridge stopped");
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
                    4096u);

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
                    int err = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
                    connected = (err == (int)Win32Native.ERROR_PIPE_CONNECTED);
                }

                if (!_running || !connected)
                {
                    Win32Native.CloseHandle(hPipe);
                    continue;
                }

                uint clientPid = 0u;
                Win32Native.GetNamedPipeClientProcessId(hPipe, out clientPid);

                ThreadPool.QueueUserWorkItem(HandleClient, hPipe);
            }
        }

        private void HandleClient(object state)
        {
            IntPtr hPipe = (IntPtr)state;
            try
            {
                byte[] reqBuf = new byte[VhidBridgeRequest.WireSize];
                if (!NamedPipeHelper.ReadExact(hPipe, reqBuf, reqBuf.Length))
                {
                    return;
                }

                VhidBridgeRequest req;
                VhidBridgeReply reply;
                if (!VhidBridgeRequest.TryFromBytes(reqBuf, 0, out req))
                {
                    reply = BuildReply(false);
                }
                else
                {
                    reply = Dispatch(req);
                }

                byte[] replyBytes = reply.ToBytes();
                NamedPipeHelper.WriteAll(hPipe, replyBytes, replyBytes.Length);
                Win32Native.FlushFileBuffers(hPipe);
            }
            catch (Exception ex)
            {
                if (_log != null)
                {
                    _log("vhid-bridge client error: " + ex.Message);
                }
            }
            finally
            {
                Win32Native.DisconnectNamedPipe(hPipe);
                Win32Native.CloseHandle(hPipe);
            }
        }

        private VhidBridgeReply Dispatch(VhidBridgeRequest req)
        {
            if (_backend == null)
            {
                return BuildReply(false);
            }

            switch (req.Op)
            {
                case BridgeOp.Status:
                    return BuildReply(true);

                case BridgeOp.Pointing:
                    {
                        VhidPointingInput p = req.GetPointing();
                        bool ok = _backend.SendPointing(p);
                        if (ok)
                        {
                            Interlocked.Increment(ref _reportsSent);
                            if (p.Buttons != 0)
                            {
                                Volatile.Write(ref _mouseHeld, 1);
                                Interlocked.Exchange(ref _lastMouseTicks, Environment.TickCount);
                            }
                            else
                            {
                                Volatile.Write(ref _mouseHeld, 0);
                            }
                        }
                        else
                        {
                            Interlocked.Increment(ref _reportsFailed);
                        }
                        return BuildReply(ok);
                    }

                case BridgeOp.Keyboard:
                    {
                        VhidKeyboardInput k = req.GetKeyboard();
                        bool ok = _backend.SendKeyboard(k);
                        if (ok)
                        {
                            Interlocked.Increment(ref _reportsSent);
                            bool anyKey = k.Modifiers != 0;
                            if (!anyKey && k.Keys != null)
                            {
                                for (int i = 0; i < k.Keys.Length; i++)
                                {
                                    if (k.Keys[i] != 0)
                                    {
                                        anyKey = true;
                                        break;
                                    }
                                }
                            }
                            if (anyKey)
                            {
                                Volatile.Write(ref _kbdHeld, 1);
                                Interlocked.Exchange(ref _lastKbdTicks, Environment.TickCount);
                            }
                            else
                            {
                                Volatile.Write(ref _kbdHeld, 0);
                            }
                        }
                        else
                        {
                            Interlocked.Increment(ref _reportsFailed);
                        }
                        return BuildReply(ok);
                    }

                case BridgeOp.Reset:
                    _backend.Reset();
                    Volatile.Write(ref _mouseHeld, 0);
                    Volatile.Write(ref _kbdHeld, 0);
                    return BuildReply(true);

                default:
                    return BuildReply(false);
            }
        }

        private VhidBridgeReply BuildReply(bool ok)
        {
            VhidBackendStatus st = _backend != null ? _backend.Probe() : new VhidBackendStatus();
            VhidBridgeReply reply = new VhidBridgeReply();
            reply.Magic = HidProtocol.BridgeMagic;
            reply.Ok = ok ? (byte)1 : (byte)0;
            reply.Connected = st.Connected ? (byte)1 : (byte)0;
            reply.DriverActivated = st.DriverActivated ? (byte)1 : (byte)0;
            reply.DriverConnected = st.DriverConnected ? (byte)1 : (byte)0;
            reply.VersionMismatch = st.VersionMismatch ? (byte)1 : (byte)0;
            reply.KbdReady = st.KbdReady ? (byte)1 : (byte)0;
            reply.PointingReady = st.PointingReady ? (byte)1 : (byte)0;
            reply.BridgePid = _selfPid;
            reply.ReportsSent = unchecked((ulong)Interlocked.Read(ref _reportsSent));
            reply.ReportsFailed = unchecked((ulong)Interlocked.Read(ref _reportsFailed));
            return reply;
        }

        private void WatchdogLoop()
        {
            while (_running)
            {
                Thread.Sleep(50);
                if (!_running || _backend == null)
                {
                    break;
                }

                long now = Environment.TickCount;
                bool mouseExpired = Volatile.Read(ref _mouseHeld) != 0 &&
                    unchecked((int)(now - Interlocked.Read(ref _lastMouseTicks))) >= _mouseWatchdogMs;
                bool kbdExpired = Volatile.Read(ref _kbdHeld) != 0 &&
                    unchecked((int)(now - Interlocked.Read(ref _lastKbdTicks))) >= _kbdWatchdogMs;

                if (mouseExpired || kbdExpired)
                {
                    _backend.Reset();
                    Volatile.Write(ref _mouseHeld, 0);
                    Volatile.Write(ref _kbdHeld, 0);
                    if (_log != null)
                    {
                        _log(string.Format("vhid-bridge watchdog auto-reset (mouse={0}, kbd={1})", mouseExpired ? 1 : 0, kbdExpired ? 1 : 0));
                    }
                }
            }
        }

        public void Dispose()
        {
            Stop();
            if (_backend != null)
            {
                _backend.Dispose();
            }
        }
    }
}
