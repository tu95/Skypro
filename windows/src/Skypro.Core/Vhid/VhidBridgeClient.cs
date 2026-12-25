using System;
using Skypro.Core.Common;
using Skypro.Core.Native;

namespace Skypro.Core.Vhid
{
    public sealed class VhidBridgeClient
    {
        private readonly object _statusLock = new object();
        private readonly string _pipeName;
        private VhidBridgeReply _lastStatus;
        private bool _lastOnline;

        public string PipeName
        {
            get { return _pipeName; }
        }

        public VhidBridgeClient(string pipeName)
        {
            _pipeName = pipeName;
        }

        public void GetStatusSnapshot(out VhidBridgeReply status, out bool online)
        {
            lock (_statusLock)
            {
                status = _lastStatus;
                online = _lastOnline;
            }
        }

        public bool IsCachedReady
        {
            get
            {
                lock (_statusLock)
                {
                    return _lastOnline && _lastStatus.IsFullyReady;
                }
            }
        }

        public bool ProbeStatus(out VhidBridgeReply status)
        {
            bool ok = Exchange(VhidBridgeRequest.CreateStatus(), out status);
            lock (_statusLock)
            {
                _lastOnline = ok;
                _lastStatus = ok ? status : new VhidBridgeReply();
            }
            return ok;
        }

        public bool SendPointing(VhidPointingInput input)
        {
            VhidBridgeReply reply;
            bool ok = Exchange(VhidBridgeRequest.CreatePointing(input), out reply);
            return ok && reply.Ok != 0;
        }

        public bool SendKeyboard(VhidKeyboardInput input)
        {
            VhidBridgeReply reply;
            bool ok = Exchange(VhidBridgeRequest.CreateKeyboard(input), out reply);
            return ok && reply.Ok != 0;
        }

        public bool ResetAll()
        {
            VhidBridgeReply reply;
            bool ok = Exchange(VhidBridgeRequest.CreateReset(), out reply);
            return ok && reply.Ok != 0;
        }

        private bool Exchange(VhidBridgeRequest req, out VhidBridgeReply reply)
        {
            reply = new VhidBridgeReply();
            IntPtr hPipe = NamedPipeHelper.ConnectClient(_pipeName, 250u);
            if (hPipe == Win32Native.INVALID_HANDLE_VALUE || hPipe == IntPtr.Zero)
            {
                return false;
            }
            try
            {
                byte[] reqBytes = req.ToBytes();
                if (!NamedPipeHelper.WriteAll(hPipe, reqBytes, reqBytes.Length))
                {
                    return false;
                }
                byte[] repBytes = new byte[VhidBridgeReply.WireSize];
                if (!NamedPipeHelper.ReadExact(hPipe, repBytes, repBytes.Length))
                {
                    return false;
                }
                return VhidBridgeReply.TryFromBytes(repBytes, 0, out reply);
            }
            finally
            {
                Win32Native.CloseHandle(hPipe);
            }
        }
    }
}
