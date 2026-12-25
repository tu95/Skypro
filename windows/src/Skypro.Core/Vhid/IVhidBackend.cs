using System;
using Skypro.Core.Common;

namespace Skypro.Core.Vhid
{
    public enum VhidBackendKind
    {
        None = 0,
        Interception = 1,
        NativeVhf = 2
    }

    public struct VhidBackendStatus
    {
        public VhidBackendKind Kind;
        public bool Connected;
        public bool DriverActivated;
        public bool DriverConnected;
        public bool VersionMismatch;
        public bool KbdReady;
        public bool PointingReady;
        public string Detail;

        public bool IsFullyReady
        {
            get
            {
                return Connected && DriverActivated && DriverConnected && !VersionMismatch && KbdReady && PointingReady;
            }
        }
    }

    public interface IVhidBackend : IDisposable
    {
        VhidBackendKind Kind { get; }
        bool Initialize();
        VhidBackendStatus Probe();
        bool SendPointing(VhidPointingInput input);
        bool SendKeyboard(VhidKeyboardInput input);
        void Reset();
    }
}
