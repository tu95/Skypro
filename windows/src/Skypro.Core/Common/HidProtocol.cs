using System;

namespace Skypro.Core.Common
{
    public enum BridgeOp : byte
    {
        Status = 1,
        Pointing = 2,
        Keyboard = 3,
        Reset = 4
    }

    public static class HidButtonMask
    {
        public const uint Left = 0x01u;
        public const uint Right = 0x02u;
        public const uint Middle = 0x04u;
    }

    public static class HidModifierMask
    {
        public const byte LCtrl = 0x01;
        public const byte LShift = 0x02;
        public const byte LAlt = 0x04;
        public const byte LGui = 0x08;
        public const byte RCtrl = 0x10;
        public const byte RShift = 0x20;
        public const byte RAlt = 0x40;
        public const byte RGui = 0x80;
    }

    // Exact 8-byte wire ABI matching src/common/sd_vhid_proto.h (SDKarabinerPointingInput)
    public struct VhidPointingInput
    {
        public const int WireSize = 8;

        public uint Buttons;
        public sbyte X;
        public sbyte Y;
        public sbyte VerticalWheel;
        public sbyte HorizontalWheel;

        public void WriteTo(byte[] buffer, int offset)
        {
            HidProtocol.WriteUInt32LE(buffer, offset, Buttons);
            buffer[offset + 4] = unchecked((byte)X);
            buffer[offset + 5] = unchecked((byte)Y);
            buffer[offset + 6] = unchecked((byte)VerticalWheel);
            buffer[offset + 7] = unchecked((byte)HorizontalWheel);
        }

        public static VhidPointingInput ReadFrom(byte[] buffer, int offset)
        {
            VhidPointingInput p = new VhidPointingInput();
            p.Buttons = HidProtocol.ReadUInt32LE(buffer, offset);
            p.X = unchecked((sbyte)buffer[offset + 4]);
            p.Y = unchecked((sbyte)buffer[offset + 5]);
            p.VerticalWheel = unchecked((sbyte)buffer[offset + 6]);
            p.HorizontalWheel = unchecked((sbyte)buffer[offset + 7]);
            return p;
        }
    }

    // Exact 67-byte wire ABI matching src/common/sd_vhid_proto.h (SDKarabinerKeyboardInput)
    public struct VhidKeyboardInput
    {
        public const int WireSize = 67;
        public const int MaxKeys = 32;

        public byte ReportId;
        public byte Modifiers;
        public byte Reserved;
        public ushort[] Keys; // Length 32

        public static VhidKeyboardInput CreateEmpty()
        {
            VhidKeyboardInput k = new VhidKeyboardInput();
            k.ReportId = 1;
            k.Modifiers = 0;
            k.Reserved = 0;
            k.Keys = new ushort[MaxKeys];
            return k;
        }

        public void WriteTo(byte[] buffer, int offset)
        {
            buffer[offset] = ReportId == 0 ? (byte)1 : ReportId;
            buffer[offset + 1] = Modifiers;
            buffer[offset + 2] = Reserved;
            for (int i = 0; i < MaxKeys; i++)
            {
                ushort usage = (Keys != null && i < Keys.Length) ? Keys[i] : (ushort)0;
                HidProtocol.WriteUInt16LE(buffer, offset + 3 + i * 2, usage);
            }
        }

        public static VhidKeyboardInput ReadFrom(byte[] buffer, int offset)
        {
            VhidKeyboardInput k = CreateEmpty();
            k.ReportId = buffer[offset];
            k.Modifiers = buffer[offset + 1];
            k.Reserved = buffer[offset + 2];
            for (int i = 0; i < MaxKeys; i++)
            {
                k.Keys[i] = HidProtocol.ReadUInt16LE(buffer, offset + 3 + i * 2);
            }
            return k;
        }
    }

    // Exact 76-byte wire ABI matching SDBridgeRequest in sd_vhid_proto.h
    public sealed class VhidBridgeRequest
    {
        public const int WireSize = 76;

        public uint Magic = HidProtocol.BridgeMagic;
        public BridgeOp Op;
        public byte[] Payload = new byte[68];

        public static VhidBridgeRequest CreateStatus()
        {
            VhidBridgeRequest req = new VhidBridgeRequest();
            req.Op = BridgeOp.Status;
            return req;
        }

        public static VhidBridgeRequest CreateReset()
        {
            VhidBridgeRequest req = new VhidBridgeRequest();
            req.Op = BridgeOp.Reset;
            return req;
        }

        public static VhidBridgeRequest CreatePointing(VhidPointingInput input)
        {
            VhidBridgeRequest req = new VhidBridgeRequest();
            req.Op = BridgeOp.Pointing;
            input.WriteTo(req.Payload, 0);
            return req;
        }

        public static VhidBridgeRequest CreateKeyboard(VhidKeyboardInput input)
        {
            VhidBridgeRequest req = new VhidBridgeRequest();
            req.Op = BridgeOp.Keyboard;
            input.WriteTo(req.Payload, 0);
            return req;
        }

        public VhidPointingInput GetPointing()
        {
            return VhidPointingInput.ReadFrom(Payload, 0);
        }

        public VhidKeyboardInput GetKeyboard()
        {
            return VhidKeyboardInput.ReadFrom(Payload, 0);
        }

        public byte[] ToBytes()
        {
            byte[] buf = new byte[WireSize];
            HidProtocol.WriteUInt32LE(buf, 0, Magic);
            buf[4] = (byte)Op;
            Buffer.BlockCopy(Payload, 0, buf, 8, Math.Min(68, Payload.Length));
            return buf;
        }

        public static bool TryFromBytes(byte[] buf, int offset, out VhidBridgeRequest req)
        {
            req = null;
            if (buf == null || buf.Length - offset < WireSize)
            {
                return false;
            }
            uint magic = HidProtocol.ReadUInt32LE(buf, offset);
            if (magic != HidProtocol.BridgeMagic)
            {
                return false;
            }
            VhidBridgeRequest r = new VhidBridgeRequest();
            r.Magic = magic;
            r.Op = (BridgeOp)buf[offset + 4];
            Buffer.BlockCopy(buf, offset + 8, r.Payload, 0, 68);
            req = r;
            return true;
        }
    }

    // Exact 32-byte wire ABI matching SDBridgeReply in sd_vhid_proto.h
    public struct VhidBridgeReply
    {
        public const int WireSize = 32;

        public uint Magic;
        public byte Ok;
        public byte Connected;
        public byte DriverActivated;
        public byte DriverConnected;
        public byte VersionMismatch;
        public byte KbdReady;
        public byte PointingReady;
        public byte Reserved;
        public int BridgePid;
        public ulong ReportsSent;
        public ulong ReportsFailed;

        public byte[] ToBytes()
        {
            byte[] buf = new byte[WireSize];
            HidProtocol.WriteUInt32LE(buf, 0, Magic);
            buf[4] = Ok;
            buf[5] = Connected;
            buf[6] = DriverActivated;
            buf[7] = DriverConnected;
            buf[8] = VersionMismatch;
            buf[9] = KbdReady;
            buf[10] = PointingReady;
            buf[11] = Reserved;
            HidProtocol.WriteInt32LE(buf, 12, BridgePid);
            HidProtocol.WriteUInt64LE(buf, 16, ReportsSent);
            HidProtocol.WriteUInt64LE(buf, 24, ReportsFailed);
            return buf;
        }

        public static bool TryFromBytes(byte[] buf, int offset, out VhidBridgeReply reply)
        {
            reply = new VhidBridgeReply();
            if (buf == null || buf.Length - offset < WireSize)
            {
                return false;
            }
            uint magic = HidProtocol.ReadUInt32LE(buf, offset);
            if (magic != HidProtocol.BridgeMagic)
            {
                return false;
            }
            reply.Magic = magic;
            reply.Ok = buf[offset + 4];
            reply.Connected = buf[offset + 5];
            reply.DriverActivated = buf[offset + 6];
            reply.DriverConnected = buf[offset + 7];
            reply.VersionMismatch = buf[offset + 8];
            reply.KbdReady = buf[offset + 9];
            reply.PointingReady = buf[offset + 10];
            reply.Reserved = buf[offset + 11];
            reply.BridgePid = HidProtocol.ReadInt32LE(buf, offset + 12);
            reply.ReportsSent = HidProtocol.ReadUInt64LE(buf, offset + 16);
            reply.ReportsFailed = HidProtocol.ReadUInt64LE(buf, offset + 24);
            return true;
        }

        public bool IsFullyReady
        {
            get
            {
                return Ok != 0 &&
                       Connected != 0 &&
                       DriverActivated != 0 &&
                       DriverConnected != 0 &&
                       VersionMismatch == 0 &&
                       KbdReady != 0 &&
                       PointingReady != 0;
            }
        }
    }

    public static class HidProtocol
    {
        public const uint BridgeMagic = 0x53445648u; // 'SDVH'

        public static void WriteUInt16LE(byte[] buf, int offset, ushort val)
        {
            buf[offset] = (byte)(val & 0xFFu);
            buf[offset + 1] = (byte)((val >> 8) & 0xFFu);
        }

        public static ushort ReadUInt16LE(byte[] buf, int offset)
        {
            return (ushort)(buf[offset] | (buf[offset + 1] << 8));
        }

        public static void WriteUInt32LE(byte[] buf, int offset, uint val)
        {
            buf[offset] = (byte)(val & 0xFFu);
            buf[offset + 1] = (byte)((val >> 8) & 0xFFu);
            buf[offset + 2] = (byte)((val >> 16) & 0xFFu);
            buf[offset + 3] = (byte)((val >> 24) & 0xFFu);
        }

        public static uint ReadUInt32LE(byte[] buf, int offset)
        {
            return (uint)buf[offset]
                | ((uint)buf[offset + 1] << 8)
                | ((uint)buf[offset + 2] << 16)
                | ((uint)buf[offset + 3] << 24);
        }

        public static void WriteInt32LE(byte[] buf, int offset, int val)
        {
            WriteUInt32LE(buf, offset, unchecked((uint)val));
        }

        public static int ReadInt32LE(byte[] buf, int offset)
        {
            return unchecked((int)ReadUInt32LE(buf, offset));
        }

        public static void WriteUInt64LE(byte[] buf, int offset, ulong val)
        {
            WriteUInt32LE(buf, offset, (uint)(val & 0xFFFFFFFFUL));
            WriteUInt32LE(buf, offset + 4, (uint)(val >> 32));
        }

        public static ulong ReadUInt64LE(byte[] buf, int offset)
        {
            ulong lo = ReadUInt32LE(buf, offset);
            ulong hi = ReadUInt32LE(buf, offset + 4);
            return lo | (hi << 32);
        }
    }
}
