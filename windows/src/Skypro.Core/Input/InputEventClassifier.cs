using System;

namespace Skypro.Core.Input
{
    public enum EventVerdict
    {
        HardwarePass = 0,
        SyntheticInjected = 1,
        SuspiciousNoDevice = 2,
        SuspiciousExtraInfo = 3,
        NeutralInfo = 4
    }

    public sealed class EventClassification
    {
        public EventVerdict Verdict { get; private set; }
        public string SourceLabel { get; private set; }
        public string SourceVerdict { get; private set; }

        public EventClassification(EventVerdict verdict, string sourceLabel, string sourceVerdict)
        {
            Verdict = verdict;
            SourceLabel = sourceLabel;
            SourceVerdict = sourceVerdict;
        }
    }

    // Pure event classifier mirroring tester/src/EventModels.swift adapted to Windows signals:
    //   isInjected / isLowerIlInjected <-> f41 (synthetic source marker)
    //   rawDeviceHandle (WM_INPUT hDevice) <-> f87 (IOHID device ID)
    //   extraInfo (dwExtraInfo) <-> f42 (userData)
    public static class InputEventClassifier
    {
        public static EventClassification Classify(
            bool isInjected,
            bool isLowerIlInjected,
            long rawDeviceHandle,
            long extraInfo,
            bool isPrimaryEventType,
            string processLabel)
        {
            if (isInjected || isLowerIlInjected)
            {
                string tag = isLowerIlInjected ? "LOWER_IL_INJECTED" : "INJECTED";
                string who = string.IsNullOrEmpty(processLabel) ? tag : (tag + ":" + processLabel);
                return new EventClassification(
                    EventVerdict.SyntheticInjected,
                    "合成注入(" + who + ")",
                    "告警(注入标志!=0)");
            }

            if (rawDeviceHandle == 0L)
            {
                if (isPrimaryEventType)
                {
                    return new EventClassification(
                        EventVerdict.SuspiciousNoDevice,
                        "疑似伪造(无 RawInput hDevice)",
                        "告警(hDevice=0)");
                }
                return new EventClassification(
                    EventVerdict.NeutralInfo,
                    "系统事件(无设备句柄)",
                    "非主检类型");
            }

            if (extraInfo != 0L)
            {
                return new EventClassification(
                    EventVerdict.SuspiciousExtraInfo,
                    "硬件/含额外标记(extraInfo!=0)",
                    "放行但含dwExtraInfo");
            }

            return new EventClassification(
                EventVerdict.HardwarePass,
                "硬件HID",
                "放行(硬件事件)");
        }

        public static string FormatHandle(long handle)
        {
            return "0x" + unchecked((ulong)handle).ToString("x");
        }
    }
}
