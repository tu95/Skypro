using System.Threading;

namespace Skypro.Core.Common
{
    public enum ForceLockState
    {
        None = 0,
        Armed = 1,
        Offline = 2
    }

    // Exact force-lock state machine matching sdForceLock* in src/app/sd_state.m:
    //   NONE -> ARMED      Engage() at uninstall click (stale cached ready is ignored)
    //   ARMED -> OFFLINE   VHID unavailable observed (only when !ready)
    //   OFFLINE -> NONE    ONLY a fresh on-demand probe (fresh=true) sees VHID ready again
    //   any -> NONE        Release() explicit rollback for canceled/failed uninstall.
    public sealed class ForceLockStateMachine
    {
        private int _state = (int)ForceLockState.None;

        public ForceLockState State
        {
            get { return (ForceLockState)Volatile.Read(ref _state); }
        }

        public bool IsActive
        {
            get { return Volatile.Read(ref _state) != (int)ForceLockState.None; }
        }

        public void Engage()
        {
            Interlocked.Exchange(ref _state, (int)ForceLockState.Armed);
        }

        public void Release()
        {
            Interlocked.Exchange(ref _state, (int)ForceLockState.None);
        }

        public bool ObserveVhidReady(bool vhidReady, bool fresh)
        {
            while (true)
            {
                int current = Volatile.Read(ref _state);
                if (current == (int)ForceLockState.None)
                {
                    return false;
                }

                int desired = current;
                if (current == (int)ForceLockState.Armed)
                {
                    if (!vhidReady)
                    {
                        desired = (int)ForceLockState.Offline;
                    }
                }
                else if (current == (int)ForceLockState.Offline)
                {
                    if (fresh && vhidReady)
                    {
                        desired = (int)ForceLockState.None;
                    }
                }

                if (desired == current)
                {
                    return true;
                }

                if (Interlocked.CompareExchange(ref _state, desired, current) == current)
                {
                    return desired != (int)ForceLockState.None;
                }
            }
        }
    }
}
