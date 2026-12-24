using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading;
using Skypro.Core;
using Skypro.Core.Common;
using Skypro.Core.Control;
using Skypro.Core.Input;
using Skypro.Core.Native;
using Skypro.Core.Vhid;

namespace Skypro.Tests
{
    public static class TestRunner
    {
        private static int _passed;
        private static int _failed;

        public static int Main()
        {
            Run("HidProtocol ABI & serialization", TestHidProtocol);
            Run("HidKeymap VK->HID->ScanCode", TestHidKeymap);
            Run("CursorStep micro-step bounds", TestCursorStep);
            Run("InputFilter system & IME passthrough", TestInputFilter);
            Run("ForceLockStateMachine transitions", TestForceLock);
            Run("InputEventClassifier verdicts", TestClassifier);
            Run("Localization prefix detection", TestLocalization);
            Run("PanelGeometry taskbar anchoring", TestPanelGeometry);
            Run("WinCompat version & policy summary", TestWinCompat);
            Run("SimpleJson round-trip & edge cases", TestSimpleJson);
            Run("RelayQueue coalescing, overflow ResetAll & epoch abort", TestRelayQueue);
            Run("InterceptionBackend stroke translation & Reset()", TestInterceptionStrokeTranslation);
            Run("NativeVhfBackend IOCTL contract vs CTL_CODE", TestNativeVhfIoctlContract);
            Run("ControlPipeServer malformed & negative input matrix", TestControlPipeNegativeMatrix);
            Run("VhidBridgeServer <-> VhidBridgeClient + watchdog", TestVhidBridgeLive);
            Run("InputRelayEngine async worker -> VhidBridge -> MockBackend", TestAsyncRelayPipelineLive);
            Run("ControlPipeServer E2E & path security", TestControlPipeLive);

            Console.WriteLine();
            Console.WriteLine(string.Format("Results: {0} passed, {1} failed", _passed, _failed));
            return _failed == 0 ? 0 : 1;
        }

        private static void Run(string name, Action test)
        {
            try
            {
                test();
                _passed++;
                Console.WriteLine("[PASS] " + name);
            }
            catch (Exception ex)
            {
                _failed++;
                Console.WriteLine("[FAIL] " + name + " -> " + ex.Message);
            }
        }

        private static void Assert(bool cond, string message)
        {
            if (!cond)
            {
                throw new Exception(message);
            }
        }

        private static void AssertEq<T>(T expected, T actual, string message)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
            {
                throw new Exception(message + " (expected=" + expected + ", actual=" + actual + ")");
            }
        }

        private static void TestHidProtocol()
        {
            VhidPointingInput p = new VhidPointingInput
            {
                Buttons = HidButtonMask.Left | HidButtonMask.Right,
                X = -12,
                Y = 45,
                VerticalWheel = -3,
                HorizontalWheel = 2
            };
            byte[] pBuf = new byte[VhidPointingInput.WireSize];
            p.WriteTo(pBuf, 0);
            VhidPointingInput p2 = VhidPointingInput.ReadFrom(pBuf, 0);
            AssertEq(p.Buttons, p2.Buttons, "pointing buttons");
            AssertEq(p.X, p2.X, "pointing X");
            AssertEq(p.Y, p2.Y, "pointing Y");
            AssertEq(p.VerticalWheel, p2.VerticalWheel, "pointing VWheel");
            AssertEq(p.HorizontalWheel, p2.HorizontalWheel, "pointing HWheel");

            VhidKeyboardInput k = VhidKeyboardInput.CreateEmpty();
            k.Modifiers = HidModifierMask.LCtrl | HidModifierMask.LShift;
            k.Keys[0] = 0x04;
            k.Keys[1] = 0x28;
            byte[] kBuf = new byte[VhidKeyboardInput.WireSize];
            k.WriteTo(kBuf, 0);
            VhidKeyboardInput k2 = VhidKeyboardInput.ReadFrom(kBuf, 0);
            AssertEq((byte)1, k2.ReportId, "kbd report id");
            AssertEq(k.Modifiers, k2.Modifiers, "kbd modifiers");
            AssertEq((ushort)0x04, k2.Keys[0], "kbd key 0");
            AssertEq((ushort)0x28, k2.Keys[1], "kbd key 1");

            VhidBridgeRequest req = VhidBridgeRequest.CreatePointing(p);
            byte[] reqBytes = req.ToBytes();
            AssertEq(VhidBridgeRequest.WireSize, reqBytes.Length, "request wire size must be 76");
            VhidBridgeRequest parsed;
            Assert(VhidBridgeRequest.TryFromBytes(reqBytes, 0, out parsed), "request round-trip");
            AssertEq(BridgeOp.Pointing, parsed.Op, "request op");
            AssertEq(p.X, parsed.GetPointing().X, "nested pointing X");

            reqBytes[0] = 0x00;
            Assert(!VhidBridgeRequest.TryFromBytes(reqBytes, 0, out parsed), "invalid magic rejected");

            VhidBridgeReply rep = new VhidBridgeReply
            {
                Magic = HidProtocol.BridgeMagic,
                Ok = 1,
                Connected = 1,
                DriverActivated = 1,
                DriverConnected = 1,
                VersionMismatch = 0,
                KbdReady = 1,
                PointingReady = 1,
                BridgePid = 12345,
                ReportsSent = 999999UL,
                ReportsFailed = 3UL
            };
            byte[] repBytes = rep.ToBytes();
            AssertEq(VhidBridgeReply.WireSize, repBytes.Length, "reply wire size must be 32");
            VhidBridgeReply rep2;
            Assert(VhidBridgeReply.TryFromBytes(repBytes, 0, out rep2), "reply round-trip");
            Assert(rep2.IsFullyReady, "reply IsFullyReady");
            AssertEq(999999UL, rep2.ReportsSent, "reportsSent");
            AssertEq(12345, rep2.BridgePid, "bridgePid");
        }

        private static void TestHidKeymap()
        {
            AssertEq((ushort)0x04, HidKeymap.VkToHidUsage(0x41, false), "VK_A -> 0x04");
            AssertEq((ushort)0x1D, HidKeymap.VkToHidUsage(0x5A, false), "VK_Z -> 0x1D");
            AssertEq((ushort)0x1E, HidKeymap.VkToHidUsage(0x31, false), "VK_1 -> 0x1E");
            AssertEq((ushort)0x27, HidKeymap.VkToHidUsage(0x30, false), "VK_0 -> 0x27");
            AssertEq((ushort)0x28, HidKeymap.VkToHidUsage(0x0D, false), "VK_RETURN -> 0x28");
            AssertEq((ushort)0x58, HidKeymap.VkToHidUsage(0x0D, true), "NumEnter -> 0x58");
            AssertEq((ushort)0x44, HidKeymap.VkToHidUsage(0x7A, false), "VK_F11 -> 0x44");
            AssertEq((ushort)0xE3, HidKeymap.VkToHidUsage(0x5B, true), "VK_LWIN -> 0xE3");

            ScanCodeMapping sc;
            Assert(HidKeymap.TryHidUsageToScanCode(0x04, out sc), "HID A -> scan code");
            AssertEq((ushort)0x1E, sc.Code, "A scan code");
            Assert(!sc.Extended, "A not extended");

            Assert(HidKeymap.TryHidUsageToScanCode(0x4F, out sc), "HID RightArrow -> scan code");
            Assert(sc.Extended, "RightArrow must be extended E0");

            AssertEq(HidModifierMask.LCtrl, HidKeymap.VkToModifierBit(0xA2), "LControl modifier bit");
            AssertEq(HidModifierMask.RGui, HidKeymap.VkToModifierBit(0x5C), "RWin modifier bit");
            AssertEq((byte)(HidModifierMask.LCtrl | HidModifierMask.LShift),
                HidKeymap.ModifierMaskFromKeyState(true, true, false, false, false, false, false, false),
                "combined modifier mask");
        }

        private static void TestCursorStep()
        {
            sbyte sx, sy;
            RectangleF bounds = new RectangleF(0, 0, 1920, 1080);

            CursorStep.ChooseMicroStepInBounds(0, 0, 5, 0, bounds, out sx, out sy);
            Assert(0 - sx >= bounds.X && 0 - sx < bounds.Right, "top-left X in bounds");
            Assert(0 - sy >= bounds.Y && 0 - sy < bounds.Bottom, "top-left Y in bounds");

            CursorStep.ChooseMicroStepInBounds(1919, 1079, 100, 100, bounds, out sx, out sy);
            Assert(1919 - sx >= bounds.X && 1919 - sx < bounds.Right, "bottom-right X in bounds");
            Assert(1079 - sy >= bounds.Y && 1079 - sy < bounds.Bottom, "bottom-right Y in bounds");

            RectangleF negBounds = new RectangleF(-1920, -200, 1920, 1080);
            CursorStep.ChooseMicroStepInBounds(-1920, -200, -1900, -200, negBounds, out sx, out sy);
            Assert(-1920 - sx >= negBounds.X && -1920 - sx < negBounds.Right, "negative monitor X in bounds");
            Assert(-200 - sy >= negBounds.Y && -200 - sy < negBounds.Bottom, "negative monitor Y in bounds");
        }

        private static void TestInputFilter()
        {
            Assert(InputFilter.IsPassthroughSystemKey(0xAE), "volume down passthrough");
            Assert(InputFilter.IsPassthroughSystemKey(0xAF), "volume up passthrough");
            Assert(InputFilter.IsPassthroughSystemKey(0xAD), "volume mute passthrough");
            Assert(InputFilter.IsPassthroughSystemKey(0xE7), "VK_PACKET Unicode passthrough");
            Assert(!InputFilter.IsPassthroughSystemKey(0x41), "VK_A must not be treated as system key");

            Assert(InputFilter.IsInputMethodProcessPath(@"C:\Windows\System32\InputMethod\CHS\ChsIME.exe"), "ChsIME allowed");
            Assert(InputFilter.IsInputMethodProcessPath(@"C:\Windows\SystemApps\MicrosoftWindows.Client.CBS\TextInputHost.exe"), "TextInputHost allowed");
            Assert(!InputFilter.IsInputMethodProcessPath(@"C:\Windows\System32\..\Temp\ChsIME.exe"), "traversal rejected");
            Assert(!InputFilter.IsInputMethodProcessPath(@"C:\Users\alice\Downloads\ChsIME.exe"), "non-system path rejected");
        }

        private static void TestForceLock()
        {
            ForceLockStateMachine fl = new ForceLockStateMachine();
            Assert(!fl.IsActive, "starts inactive");

            fl.Engage();
            AssertEq(ForceLockState.Armed, fl.State, "armed after Engage");
            Assert(fl.ObserveVhidReady(true, true), "armed ignores ready=true");
            AssertEq(ForceLockState.Armed, fl.State, "still armed");

            Assert(fl.ObserveVhidReady(false, false), "transitions to offline");
            AssertEq(ForceLockState.Offline, fl.State, "state is offline");

            Assert(fl.ObserveVhidReady(true, false), "offline ignores non-fresh ready");
            AssertEq(ForceLockState.Offline, fl.State, "still offline");

            Assert(!fl.ObserveVhidReady(true, true), "fresh ready unlocks");
            AssertEq(ForceLockState.None, fl.State, "state back to none");

            fl.Engage();
            fl.Release();
            Assert(!fl.IsActive, "release clears force-lock");
        }

        private static void TestClassifier()
        {
            EventClassification c1 = InputEventClassifier.Classify(true, false, 0x1234, 0, true, "test");
            AssertEq(EventVerdict.SyntheticInjected, c1.Verdict, "injected verdict");

            EventClassification c2 = InputEventClassifier.Classify(false, true, 0x1234, 0, true, "");
            AssertEq(EventVerdict.SyntheticInjected, c2.Verdict, "lower-il injected verdict");

            EventClassification c3 = InputEventClassifier.Classify(false, false, 0, 0, true, "");
            AssertEq(EventVerdict.SuspiciousNoDevice, c3.Verdict, "zero hDevice primary verdict");

            EventClassification c4 = InputEventClassifier.Classify(false, false, 0x9999, 0x42, true, "");
            AssertEq(EventVerdict.SuspiciousExtraInfo, c4.Verdict, "non-zero extraInfo verdict");

            EventClassification c5 = InputEventClassifier.Classify(false, false, 0x9999, 0, true, "");
            AssertEq(EventVerdict.HardwarePass, c5.Verdict, "clean hardware HID verdict");
        }

        private static void TestLocalization()
        {
            AssertEq(ResolvedLanguage.Zh, Localization.DetectSystemLanguage(new string[] { "zh-CN", "en-US" }), "zh-CN");
            AssertEq(ResolvedLanguage.Zh, Localization.DetectSystemLanguage(new string[] { "ZH-Hans" }), "ZH-Hans");
            AssertEq(ResolvedLanguage.En, Localization.DetectSystemLanguage(new string[] { "fr-FR", "en-GB" }), "fr->en");
            AssertEq(ResolvedLanguage.En, Localization.DetectSystemLanguage(new string[] { "de-DE" }), "default en");

            Localization loc = new Localization("zh", new string[] { "en-US" });
            AssertEq("中文", loc.S("中文", "English"), "explicit zh override");
            loc.SetLanguage(AppLanguageSetting.En, false);
            AssertEq("English", loc.S("中文", "English"), "switch to en");
        }

        private static void TestPanelGeometry()
        {
            Rectangle mon = new Rectangle(0, 0, 1920, 1080);
            Rectangle workBottom = new Rectangle(0, 0, 1920, 1040);
            Size panel = new Size(372, 300);

            Rectangle rBottom = PanelGeometry.AnchoredFrame(panel, new Point(1900, 1060), mon, workBottom);
            Assert(rBottom.Right <= workBottom.Right - 10, "clamped right");
            Assert(rBottom.Bottom <= workBottom.Bottom, "above bottom taskbar");

            Rectangle workTop = new Rectangle(0, 40, 1920, 1040);
            Rectangle rTop = PanelGeometry.AnchoredFrame(panel, new Point(960, 20), mon, workTop);
            Assert(rTop.Top >= workTop.Top, "below top taskbar");

            Rectangle workLeft = new Rectangle(60, 0, 1860, 1080);
            Rectangle rLeft = PanelGeometry.AnchoredFrame(panel, new Point(30, 540), mon, workLeft);
            Assert(rLeft.Left >= workLeft.Left, "right of left taskbar");
        }

        private static void TestWinCompat()
        {
            WindowsVersionInfo v = WinCompat.RuntimeVersion();
            Assert(v.Build > 0u, "runtime build detected");
            Assert(!WinCompat.SupportsExcludeFromCaptureForBuild(18362u), "1903 lacks WDA_EXCLUDEFROMCAPTURE");
            Assert(WinCompat.SupportsExcludeFromCaptureForBuild(19041u), "2004 supports WDA_EXCLUDEFROMCAPTURE");
            Assert(WinCompat.CrossProcessWdaCaptureBlockedByKernel, "kernel boundary documented");
            string summary = WinCompat.Summary();
            Assert(summary.Contains("wdaExclude=") && summary.Contains("noHook=1"), "summary contains policy flags");
        }

        private static void TestSimpleJson()
        {
            Dictionary<string, object> obj = new Dictionary<string, object>();
            obj["cmd"] = "mode";
            obj["enabled"] = true;
            obj["count"] = 42;
            obj["flag"] = (byte)1;
            obj["text"] = "hello\n\"world\"";
            obj["empty"] = null;
            string json = SimpleJson.Serialize(obj);
            Assert(json.Contains("\"flag\":1"), "byte serialized as number");
            Dictionary<string, object> parsed = SimpleJson.ParseObject(json);
            AssertEq("mode", SimpleJson.GetString(parsed, "cmd", null), "cmd");
            bool b;
            Assert(SimpleJson.TryGetBool(parsed, "enabled", out b) && b, "bool");
            long l;
            Assert(SimpleJson.TryGetLong(parsed, "flag", out l) && l == 1L, "numeric flag");
            AssertEq("hello\n\"world\"", SimpleJson.GetString(parsed, "text", null), "escaped string");
        }

        private static void TestRelayQueue()
        {
            RelayQueue q = new RelayQueue(4);

            // Consecutive MouseMove coalescing
            q.Enqueue(new RelayItem { Kind = RelayItemKind.MouseMove, X = 10, Y = 20 });
            q.Enqueue(new RelayItem { Kind = RelayItemKind.MouseMove, X = 30, Y = 40 });
            q.Enqueue(new RelayItem { Kind = RelayItemKind.MouseMove, X = 50, Y = 60 });
            AssertEq(1, q.Count, "3 consecutive moves coalesced to 1");
            AssertEq(2, q.CoalescedMoveCount, "2 moves coalesced");

            RelayItem dequeued;
            Assert(q.TryDequeue(0, out dequeued), "dequeue coalesced move");
            AssertEq(50, dequeued.X, "latest X preserved");
            AssertEq(60, dequeued.Y, "latest Y preserved");

            // Overflow with non-move items inserts ResetAll barrier and bumps epoch
            long epBefore = q.CurrentEpoch;
            q.Enqueue(new RelayItem { Kind = RelayItemKind.KeyDown, VkCode = 0x41 });
            q.Enqueue(new RelayItem { Kind = RelayItemKind.KeyDown, VkCode = 0x42 });
            q.Enqueue(new RelayItem { Kind = RelayItemKind.KeyDown, VkCode = 0x43 });
            q.Enqueue(new RelayItem { Kind = RelayItemKind.KeyDown, VkCode = 0x44 });
            // 5th non-move overflows cap=4 -> ResetAll barrier + 5th item
            q.Enqueue(new RelayItem { Kind = RelayItemKind.KeyUp, VkCode = 0x44 });
            Assert(q.OverflowResetCount == 1, "overflow triggered ResetAll barrier");
            Assert(q.CurrentEpoch > epBefore, "epoch incremented on overflow reset");

            Assert(q.TryDequeue(0, out dequeued), "dequeue reset barrier");
            AssertEq(RelayItemKind.ResetAll, dequeued.Kind, "first item after overflow is ResetAll");
            Assert(q.IsEpochCurrent(dequeued.Generation), "reset barrier carries current epoch");

            Assert(q.TryDequeue(0, out dequeued), "dequeue trailing item");
            AssertEq(RelayItemKind.KeyUp, dequeued.Kind, "trailing keyup preserved");
        }

        private static void TestInterceptionStrokeTranslation()
        {
            FakeInterceptionTransport fake = new FakeInterceptionTransport();
            using (InterceptionBackend backend = new InterceptionBackend(fake))
            {
                Assert(backend.Initialize(), "backend init with fake transport");
                VhidBackendStatus st = backend.Probe();
                Assert(st.IsFullyReady, "fake transport reports fully ready");

                // Left button down + relative move + vertical wheel + horizontal wheel
                Assert(backend.SendPointing(new VhidPointingInput
                {
                    Buttons = HidButtonMask.Left,
                    X = 12,
                    Y = -4,
                    VerticalWheel = 2,
                    HorizontalWheel = -1
                }), "send pointing");
                AssertEq(3, fake.MouseStrokes.Count, "move+btn, wheel, hwheel = 3 strokes");
                AssertEq(InterceptionConstants.MouseLeftButtonDown, fake.MouseStrokes[0].State, "left down bit");
                AssertEq(12, fake.MouseStrokes[0].X, "rel X");
                AssertEq(-4, fake.MouseStrokes[0].Y, "rel Y");
                AssertEq(InterceptionConstants.MouseWheel, fake.MouseStrokes[1].State, "wheel state");
                AssertEq((short)240, fake.MouseStrokes[1].Rolling, "wheel delta scaled by 120");
                AssertEq(InterceptionConstants.MouseHWheel, fake.MouseStrokes[2].State, "hwheel state");
                AssertEq((short)-120, fake.MouseStrokes[2].Rolling, "hwheel delta scaled by 120");

                // Keyboard: LCtrl + A + RightArrow (extended E0)
                VhidKeyboardInput k = VhidKeyboardInput.CreateEmpty();
                k.Modifiers = HidModifierMask.LCtrl;
                k.Keys[0] = 0x04; // A (0x1E)
                k.Keys[1] = 0x4F; // RightArrow (0x4D, E0)
                Assert(backend.SendKeyboard(k), "send keyboard down");
                AssertEq(3, fake.KeyStrokes.Count, "LCtrl + A + RightArrow = 3 strokes");
                AssertEq((ushort)0x1D, fake.KeyStrokes[0].Code, "LCtrl scancode");
                AssertEq(InterceptionConstants.KeyDown, fake.KeyStrokes[0].State, "LCtrl down");
                AssertEq((ushort)0x1E, fake.KeyStrokes[1].Code, "A scancode");
                AssertEq((ushort)0x4D, fake.KeyStrokes[2].Code, "RightArrow scancode");
                AssertEq((ushort)(InterceptionConstants.KeyDown | InterceptionConstants.KeyE0), fake.KeyStrokes[2].State, "RightArrow E0 down");

                // Reset() must release held Left button, A, RightArrow, and LCtrl
                int mBefore = fake.MouseStrokes.Count;
                int kBefore = fake.KeyStrokes.Count;
                backend.Reset();
                AssertEq(mBefore + 1, fake.MouseStrokes.Count, "Reset released mouse button");
                AssertEq(InterceptionConstants.MouseLeftButtonUp, fake.MouseStrokes[mBefore].State, "LeftUp emitted on Reset");
                AssertEq(kBefore + 3, fake.KeyStrokes.Count, "Reset released 2 keys + 1 modifier");
            }
        }

        private static void TestNativeVhfIoctlContract()
        {
            uint expectedStatus = (0x22u << 16) | (0x800u << 2);
            uint expectedPointing = (0x22u << 16) | (0x801u << 2);
            uint expectedKeyboard = (0x22u << 16) | (0x802u << 2);
            uint expectedReset = (0x22u << 16) | (0x803u << 2);

            AssertEq(expectedStatus, NativeVhfBackend.IoctlStatus, "IOCTL_SKYPRO_VHID_STATUS");
            AssertEq(expectedPointing, NativeVhfBackend.IoctlSubmitPointing, "IOCTL_SKYPRO_VHID_SUBMIT_POINTING");
            AssertEq(expectedKeyboard, NativeVhfBackend.IoctlSubmitKeyboard, "IOCTL_SKYPRO_VHID_SUBMIT_KEYBOARD");
            AssertEq(expectedReset, NativeVhfBackend.IoctlReset, "IOCTL_SKYPRO_VHID_RESET");
        }

        private static void TestControlPipeNegativeMatrix()
        {
            string ctrlPipe = @"\\.\pipe\skypro-neg-ctrl-" + Guid.NewGuid().ToString("N");
            string bridgePipe = @"\\.\pipe\skypro-neg-bridge-" + Guid.NewGuid().ToString("N");
            MockBackend mock = new MockBackend();

            using (CoreEngine engine = new CoreEngine(ctrlPipe, bridgePipe, mock, true))
            {
                engine.Start();
                Thread.Sleep(60);

                // Missing cmd
                AssertExpectError(ctrlPipe, new Dictionary<string, object>(), "missing cmd");
                // Unknown cmd
                AssertExpectError(ctrlPipe, new Dictionary<string, object> { { "cmd", "does_not_exist" } }, "unknown cmd");
                // Non-bool mirror.enabled
                AssertExpectError(ctrlPipe, new Dictionary<string, object> { { "cmd", "mirror" }, { "enabled", "yes" } }, "non-bool mirror");
                // Invalid mode
                AssertExpectError(ctrlPipe, new Dictionary<string, object> { { "cmd", "mode" }, { "mode", "turbo" } }, "invalid mode");
                // Invalid screenshot rect
                AssertExpectError(ctrlPipe, new Dictionary<string, object> { { "cmd", "screenshot" }, { "rect", "1,2,0,100" } }, "zero width rect");
                // Outside-temp screenshot path
                AssertExpectError(ctrlPipe, new Dictionary<string, object> { { "cmd", "screenshot" }, { "path", @"C:\Windows\Temp\skypro_bad.png" } }, "outside user temp");
                // Missing synth_click coords
                AssertExpectError(ctrlPipe, new Dictionary<string, object> { { "cmd", "synth_click" } }, "missing synth_click coords");
                // Out-of-range synth_click coords
                AssertExpectError(ctrlPipe, new Dictionary<string, object> { { "cmd", "synth_click" }, { "x", 9999999 }, { "y", 10 } }, "out-of-range synth_click");

                // Raw invalid JSON over pipe
                IntPtr hPipe = NamedPipeHelper.ConnectClient(ctrlPipe, 1000u);
                Assert(hPipe != Win32Native.INVALID_HANDLE_VALUE && hPipe != IntPtr.Zero, "connect for raw invalid JSON");
                try
                {
                    Assert(NamedPipeHelper.WriteLineUtf8(hPipe, "{not valid json"), "write invalid JSON");
                    string resp = NamedPipeHelper.ReadLineUtf8(hPipe, 4096);
                    Dictionary<string, object> parsed = SimpleJson.ParseObject(resp);
                    bool ok;
                    Assert(SimpleJson.TryGetBool(parsed, "ok", out ok) && !ok, "invalid JSON rejected");
                }
                finally
                {
                    Win32Native.CloseHandle(hPipe);
                }

                engine.Stop();
            }
        }

        private static void AssertExpectError(string pipe, Dictionary<string, object> req, string label)
        {
            string resp = ControlPipeServer.SendRequest(pipe, req, 1500u);
            Assert(!string.IsNullOrEmpty(resp), label + ": empty response");
            Dictionary<string, object> parsed = SimpleJson.ParseObject(resp);
            bool ok;
            Assert(SimpleJson.TryGetBool(parsed, "ok", out ok) && !ok, label + ": expected ok=false but got " + resp);
        }

        private static void TestVhidBridgeLive()
        {
            string pipe = @"\\.\pipe\skypro-test-vhid-" + Guid.NewGuid().ToString("N");
            MockBackend mock = new MockBackend();
            using (VhidBridgeServer server = new VhidBridgeServer(pipe, mock, null))
            {
                server.SetWatchdogTimeoutsForTesting(150, 200);
                server.Start();
                Thread.Sleep(50);

                VhidBridgeClient client = new VhidBridgeClient(pipe);
                VhidBridgeReply st;
                Assert(client.ProbeStatus(out st), "bridge status probe succeeded");
                Assert(st.IsFullyReady, "mock backend reports ready");

                VhidPointingInput down = new VhidPointingInput { Buttons = HidButtonMask.Left, X = 10, Y = -5 };
                Assert(client.SendPointing(down), "send pointing succeeded");
                AssertEq(1, mock.PointingCount, "pointing delivered");

                Thread.Sleep(350);
                Assert(mock.ResetCount >= 1, "watchdog triggered Reset() on held mouse button");

                server.Stop();
            }
        }

        private static void TestAsyncRelayPipelineLive()
        {
            string pipe = @"\\.\pipe\skypro-async-relay-" + Guid.NewGuid().ToString("N");
            MockBackend mock = new MockBackend();
            using (VhidBridgeServer server = new VhidBridgeServer(pipe, mock, null))
            {
                server.Start();
                Thread.Sleep(50);

                VhidBridgeClient client = new VhidBridgeClient(pipe);
                VhidBridgeReply st;
                Assert(client.ProbeStatus(out st), "probe async bridge");

                using (InputRelayEngine relay = new InputRelayEngine(client, null))
                {
                    relay.Mode = InputMode.KernelVhid;
                    relay.PrerequisitesReady = true;
                    Assert(relay.Start(), "relay started with hooks + async worker");

                    relay.EnqueueRelayItem(new RelayItem { Kind = RelayItemKind.KeyDown, VkCode = 0x41 });
                    relay.EnqueueRelayItem(new RelayItem { Kind = RelayItemKind.KeyUp, VkCode = 0x41 });
                    relay.EnqueueRelayItem(new RelayItem { Kind = RelayItemKind.MouseWheel, WheelDelta = 1 });

                    int waited = 0;
                    while (waited < 1500 && (Volatile.Read(ref mock.KeyboardCount) < 2 || Volatile.Read(ref mock.PointingCount) < 1))
                    {
                        Thread.Sleep(25);
                        waited += 25;
                    }

                    Assert(mock.KeyboardCount >= 2, "async worker relayed KeyDown + KeyUp (got " + mock.KeyboardCount + ")");
                    Assert(mock.PointingCount >= 1, "async worker relayed MouseWheel (got " + mock.PointingCount + ")");

                    // Now enqueue ResetAll barrier and verify it triggers hardware Reset()
                    relay.EnqueueRelayItem(new RelayItem { Kind = RelayItemKind.ResetAll });
                    waited = 0;
                    while (waited < 1500 && Volatile.Read(ref mock.ResetCount) < 1)
                    {
                        Thread.Sleep(25);
                        waited += 25;
                    }
                    Assert(mock.ResetCount >= 1, "async worker relayed ResetAll barrier (got " + mock.ResetCount + ")");
                    relay.Stop();
                }

                server.Stop();
            }
        }

        private static void TestControlPipeLive()
        {
            string ctrlPipe = @"\\.\pipe\skypro-test-ctrl-" + Guid.NewGuid().ToString("N");
            string bridgePipe = @"\\.\pipe\skypro-test-bridge-" + Guid.NewGuid().ToString("N");
            MockBackend mock = new MockBackend();

            using (CoreEngine engine = new CoreEngine(ctrlPipe, bridgePipe, mock, true))
            {
                engine.Start();
                Thread.Sleep(80);

                string statusLine = ControlPipeServer.SendRequest(ctrlPipe, new Dictionary<string, object> { { "cmd", "status" } }, 1000u);
                Assert(!string.IsNullOrEmpty(statusLine), "control pipe responded to status");
                Dictionary<string, object> st = SimpleJson.ParseObject(statusLine);
                bool ok;
                Assert(SimpleJson.TryGetBool(st, "ok", out ok) && ok, "status ok=true");
                AssertEq("windows", SimpleJson.GetString(st, "platform", null), "platform=windows");

                string inspectLine = ControlPipeServer.SendRequest(ctrlPipe, new Dictionary<string, object> { { "cmd", "inspect_windows" } }, 1000u);
                Dictionary<string, object> insp = SimpleJson.ParseObject(inspectLine);
                Assert(SimpleJson.TryGetBool(insp, "ok", out ok) && ok, "inspect_windows ok=true");

                string badPath = Path.Combine(Path.GetTempPath(), "..\\escaped.png");
                string shotLine = ControlPipeServer.SendRequest(ctrlPipe, new Dictionary<string, object> { { "cmd", "screenshot" }, { "path", badPath } }, 1000u);
                Dictionary<string, object> shot = SimpleJson.ParseObject(shotLine);
                Assert(SimpleJson.TryGetBool(shot, "ok", out ok) && !ok, "traversal screenshot rejected");

                engine.ForceLockAndClearMirrors();
                string modeLine = ControlPipeServer.SendRequest(ctrlPipe, new Dictionary<string, object> { { "cmd", "mode" }, { "mode", "vhid" } }, 1000u);
                Dictionary<string, object> modeRes = SimpleJson.ParseObject(modeLine);
                Assert(SimpleJson.TryGetBool(modeRes, "ok", out ok) && !ok, "force-lock blocks mode=vhid");

                engine.Stop();
            }
        }

        private sealed class FakeInterceptionTransport : IInterceptionTransport
        {
            public readonly List<InterceptionKeyStroke> KeyStrokes = new List<InterceptionKeyStroke>();
            public readonly List<InterceptionMouseStroke> MouseStrokes = new List<InterceptionMouseStroke>();

            public bool IsOpen { get { return true; } }
            public string Description { get { return "fake-interception"; } }
            public bool IsKeyboard(int device) { return device >= 1 && device <= 10; }
            public bool IsMouse(int device) { return device >= 11 && device <= 20; }
            public string GetHardwareId(int device) { return device == 1 ? "HID\\VID_16C0&PID_27DB" : (device == 11 ? "HID\\VID_16C0&PID_27DA" : ""); }

            public bool SendKey(int device, InterceptionKeyStroke stroke)
            {
                KeyStrokes.Add(stroke);
                return true;
            }

            public bool SendMouse(int device, InterceptionMouseStroke stroke)
            {
                MouseStrokes.Add(stroke);
                return true;
            }

            public void Dispose() { }
        }

        private sealed class MockBackend : IVhidBackend
        {
            public int PointingCount;
            public int KeyboardCount;
            public int ResetCount;

            public VhidBackendKind Kind { get { return VhidBackendKind.Interception; } }
            public bool Initialize() { return true; }

            public VhidBackendStatus Probe()
            {
                return new VhidBackendStatus
                {
                    Kind = VhidBackendKind.Interception,
                    Connected = true,
                    DriverActivated = true,
                    DriverConnected = true,
                    VersionMismatch = false,
                    KbdReady = true,
                    PointingReady = true,
                    Detail = "mock"
                };
            }

            public bool SendPointing(VhidPointingInput input)
            {
                Interlocked.Increment(ref PointingCount);
                return true;
            }

            public bool SendKeyboard(VhidKeyboardInput input)
            {
                Interlocked.Increment(ref KeyboardCount);
                return true;
            }

            public void Reset()
            {
                Interlocked.Increment(ref ResetCount);
            }

            public void Dispose() { }
        }
    }
}
