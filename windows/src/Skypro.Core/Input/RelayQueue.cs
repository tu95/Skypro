using System;
using System.Threading;

namespace Skypro.Core.Input
{
    public enum RelayItemKind
    {
        MouseMove = 1,
        MouseButton = 2,
        MouseWheel = 3,
        MouseHWheel = 4,
        KeyDown = 5,
        KeyUp = 6,
        ResetAll = 7
    }

    public struct RelayItem
    {
        public RelayItemKind Kind;
        public int X;
        public int Y;
        public uint ButtonMask;
        public bool Down;
        public sbyte WheelDelta;
        public uint VkCode;
        public bool Extended;
        public long Generation;
    }

    // Bounded asynchronous relay queue mirroring src/app/sd_hid_relay.m:
    //   - Coalesces consecutive MouseMove items to eliminate cursor lag.
    //   - On overflow, evicts the oldest MouseMove first; if still full, replaces
    //     backlog with a ResetAll epoch barrier so release events never silently drop.
    //   - ResetAll increments Generation so any in-flight cursor positioning aborts.
    public sealed class RelayQueue
    {
        public const int DefaultCapacity = 256;

        private readonly object _lock = new object();
        private readonly RelayItem[] _ring;
        private readonly int _capacity;
        private int _head;
        private int _tail;
        private int _count;
        private long _epoch = 1;
        private int _overflowResetCount;
        private int _coalescedMoveCount;
        private bool _closed;

        public int Count
        {
            get
            {
                lock (_lock)
                {
                    return _count;
                }
            }
        }

        public long CurrentEpoch
        {
            get { return Interlocked.Read(ref _epoch); }
        }

        public int OverflowResetCount
        {
            get { return Volatile.Read(ref _overflowResetCount); }
        }

        public int CoalescedMoveCount
        {
            get { return Volatile.Read(ref _coalescedMoveCount); }
        }

        public RelayQueue() : this(DefaultCapacity)
        {
        }

        public RelayQueue(int capacity)
        {
            if (capacity < 4)
            {
                throw new ArgumentOutOfRangeException("capacity", "Queue capacity must be >= 4");
            }
            _capacity = capacity;
            _ring = new RelayItem[capacity];
        }

        public long Enqueue(RelayItem item)
        {
            lock (_lock)
            {
                if (_closed)
                {
                    return Interlocked.Read(ref _epoch);
                }

                if (item.Kind == RelayItemKind.ResetAll)
                {
                    long nextEpoch = EnqueueResetLocked();
                    Monitor.Pulse(_lock);
                    return nextEpoch;
                }

                // Coalesce consecutive MouseMove items at the tail
                if (item.Kind == RelayItemKind.MouseMove && _count > 0)
                {
                    int lastIdx = (_tail + _capacity - 1) % _capacity;
                    if (_ring[lastIdx].Kind == RelayItemKind.MouseMove)
                    {
                        item.Generation = Interlocked.Read(ref _epoch);
                        _ring[lastIdx] = item;
                        Interlocked.Increment(ref _coalescedMoveCount);
                        return item.Generation;
                    }
                }

                if (_count >= _capacity)
                {
                    if (!EvictOldestMouseMoveLocked())
                    {
                        if (item.Kind == RelayItemKind.MouseMove)
                        {
                            Interlocked.Increment(ref _coalescedMoveCount);
                            return Interlocked.Read(ref _epoch);
                        }
                        Interlocked.Increment(ref _overflowResetCount);
                        EnqueueResetLocked();
                    }
                }

                item.Generation = Interlocked.Read(ref _epoch);
                _ring[_tail] = item;
                _tail = (_tail + 1) % _capacity;
                _count++;
                Monitor.Pulse(_lock);
                return item.Generation;
            }
        }

        public long EnqueueResetAll()
        {
            RelayItem r = new RelayItem();
            r.Kind = RelayItemKind.ResetAll;
            return Enqueue(r);
        }

        public bool TryDequeue(int timeoutMs, out RelayItem item)
        {
            lock (_lock)
            {
                if (_count == 0 && !_closed && timeoutMs > 0)
                {
                    Monitor.Wait(_lock, timeoutMs);
                }
                if (_count == 0)
                {
                    item = new RelayItem();
                    return false;
                }
                item = _ring[_head];
                _head = (_head + 1) % _capacity;
                _count--;
                return true;
            }
        }

        public void Close()
        {
            lock (_lock)
            {
                _closed = true;
                Monitor.PulseAll(_lock);
            }
        }

        public void ResetOpen()
        {
            lock (_lock)
            {
                _closed = false;
                _head = 0;
                _tail = 0;
                _count = 0;
            }
        }

        public bool IsEpochCurrent(long generation)
        {
            return Interlocked.Read(ref _epoch) == generation;
        }

        private long EnqueueResetLocked()
        {
            long epoch = Interlocked.Increment(ref _epoch);
            RelayItem r = new RelayItem();
            r.Kind = RelayItemKind.ResetAll;
            r.Generation = epoch;
            _head = 0;
            _tail = 1;
            _count = 1;
            _ring[0] = r;
            return epoch;
        }

        private bool EvictOldestMouseMoveLocked()
        {
            for (int i = 0; i < _count; i++)
            {
                int idx = (_head + i) % _capacity;
                if (_ring[idx].Kind == RelayItemKind.MouseMove)
                {
                    RemoveAtLocked(i);
                    return true;
                }
            }
            return false;
        }

        private void RemoveAtLocked(int logicalIdx)
        {
            if (logicalIdx <= 0)
            {
                _head = (_head + 1) % _capacity;
                _count--;
                return;
            }
            for (int i = logicalIdx; i < _count - 1; i++)
            {
                int dst = (_head + i) % _capacity;
                int src = (_head + i + 1) % _capacity;
                _ring[dst] = _ring[src];
            }
            _tail = (_tail + _capacity - 1) % _capacity;
            _count--;
        }
    }
}
