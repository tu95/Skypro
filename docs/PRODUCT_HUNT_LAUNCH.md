# Skypro — Product Hunt & Community Launch Kit

Ready-to-paste launch assets for **Product Hunt**, **Hacker News (Show HN)**, **Reddit**, and **X / Twitter**.

---

## 1. Product Hunt Submission Fields

### Product Name
`Skypro`

### Tagline *(50 / 60 chars)*
`DriverKit virtual HID & window mirroring for macOS`

*(Punchier alternative — 55 chars):*
`Native DriverKit HID & capture-window mirroring for Mac`

### Short Description *(235 / 260 chars)*
`Skypro runs on Apple Silicon with no SIP disable, no dylib injection, and no process injection. It mirrors NSWindowSharingNone windows via SkyLight and relays HID-representable synthetic input through a DriverKit virtual HID extension.`

### Topics (pick up to 3)
- `Mac`
- `Developer Tools`
- `Open Source`

### Gallery Slides Order (Recommended)
1. **Hero Slide**: `docs/assets/architecture-exploded.webp` (Two-column exploded diagram showing Screen Capture Mirroring on the left and DriverKit Virtual HID below the Input Detection Layer on the right).
2. **Slide 2**: Screenshot of Skypro's clean macOS popover UI (3-gate onboarding → unlocked dark/light mode card).
3. **Slide 3**: Terminal demo showing `make test` + randomized control socket discovery (`defaults read com.skypro.app SDControlSocketPath`) + 32-case E2E green output.
4. **Slide 4**: One-click DriverKit install (verified pkg) & one-click uninstall of Skypro components (zero SIP disable; preserves existing standalone Karabiner installs).

---

## 2. First Maker Comment (Copy-Paste right after launch)

> Hey Product Hunt! 👋
>
> I'm excited to launch **Skypro** — an open-source, native SwiftUI + Objective-C/C system-boundary utility for Apple Silicon Macs (`macOS 13+`).
>
> ### Why I built Skypro
> If you've ever built macOS desktop automation, QA harnesses, accessibility tools, or AI computer-use agents, you've probably hit two brutal walls on modern macOS:
>
> 1. **Capture-protected windows (`NSWindowSharingNone`)** turn into black voids under `ScreenCaptureKit` and `screencapture`.
> 2. **Software-synthesized `CGEvent` input** gets flagged at the application layer (`f41` source PID, `f87` device ID, `f42` userData, `f45` stateID) — and pure user-space field spoofing is fragile.
>
> Most workarounds tell you to disable SIP, inject dylibs, or hook target apps. I wanted something **clean, external, open-source, and reversible**.
>
> ### How Skypro solves both
> - **Behind-Window Mirroring**: Runs on a background thread with a utility-QoS scheduling hint (not core pinning), discovers `sharingType = none` windows globally, captures pixels via `SkyLight`, and composites a borderless click-through mirror directly below the protected window at the exact same window level — with instant hide during drags and adaptive throttling in the background.
> - **DriverKit Virtual HID**: Installs three active user-space `CGEventTap`s (HID / Session / AnnotatedSession; the mask includes `MouseMoved`) on a thread using user-interactive QoS plus `thread_time_constraint_policy` hints (not hard real-time). HID-representable synthetic events are dropped and relayed as USB HID reports through a root helper (`SkyproHIDBridge`) to the Apple-notarized open-source **Karabiner-DriverKit-VirtualHIDDevice v9.0.0** system extension (dext, a user-space extension — not a kext). Unrepresentable events (Unicode/IME, `NX_SYSDEFINED`, background-targeted keyboard events) pass through with user-space field normalization. **SIP stays enabled.**
> - **Randomized IPC Paths**: The control socket UUID is generated once and persisted in user defaults; the root bridge socket is UUID-randomized at install time. Both sockets are `0600`, the bridge restricts peers by UID (`--allow-uid` + `getpeereid`), and the install manifest remains at `/Library/Preferences/com.skypro.app.plist`.
> - **One-Click Uninstall of Skypro Components**: Built-in GUI & CLI uninstaller removes Skypro's UUID/legacy daemons, binaries, sockets, and logs, plus best-effort user logs/defaults. The shared Karabiner DriverKit extension is removed only if Skypro installed it; an existing standalone Karabiner install is preserved, and TCC authorization records are not cleared.
> - **Verified Driver Package**: Build and install scripts enforce pinned SHA-256 and `pkgutil --check-signature` (Developer ID Installer, team `G43BCU2T37`) before packaging/installing; the release app bundles the verified pkg, and source builds or missing-pkg installs download and verify it.
>
> It's MIT-licensed and runs locally by default: update checks are off unless you check manually or opt in (no telemetry or uploads). Would love your technical feedback, questions, and ideas on the architecture! 🚀

---

## 3. Show HN (Hacker News) Post

**Title:** `Show HN: Skypro – DriverKit Virtual HID & SkyLight Window Mirroring for macOS`

**Body:**
> Hi HN, I built **Skypro**, a native SwiftUI + Objective-C/C macOS (`arm64`, macOS 13+) utility that explores two system pipelines without process injection, dylib hooking, or disabling SIP:
>
> 1. **Behind-Window Mirroring**: Discovers `NSWindowSharingNone` windows on a utility-QoS background thread (a scheduling hint, not core pinning), captures live pixels via `SLSCaptureWindowsContentsToRectWithOptions`, and maintains a click-through `NSWindowSharingReadOnly` mirror ordered directly below each window (`NSWindowBelow` + `SLSOrderWindow`), hiding instantaneously on chrome drags to prevent visual bleed.
> 2. **DriverKit Virtual HID**: Skypro installs three active user-space `CGEventTap`s (HID, Session, and AnnotatedSession tail; the event mask includes `kCGEventMouseMoved`, so physical mouse moves enter an early pass-through path — no zero-overhead benchmark is claimed) on a thread with user-interactive QoS + a time-constraint policy hint (not hard real-time). HID-representable synthetic events are relayed over an install-time randomized Unix socket, restricted to the allowed console UID (`0600` + `getpeereid`), to the Apple-notarized Karabiner DriverKit VirtualHIDDevice v9.0.0 system extension (`dext`, user-space extension, not a kext). Unicode/IME, `NX_SYSDEFINED`, and background-targeted keyboard events pass through with user-space field normalization.
>
> Also includes a mandatory 3-prerequisite startup gate (Screen Recording + Accessibility + Virtual HID), anti-stick watchdogs with physical-input takeover, update checks off by default, and a GUI/CLI uninstaller that removes Skypro components while preserving any pre-existing standalone Karabiner installation.
>
> Repo (MIT): `<your-github-repo-url>`

---

## 4. X / Twitter Launch Thread (English)

**Tweet 1 (Hook):**
> Your macOS app thinks `NSWindowSharingNone` + `CGEvent` source checks make it uncapturable and un-automatable.
>
> Meet **Skypro** — open-source Apple Silicon middleware combining SkyLight window mirroring with DriverKit virtual HID input.
>
> - No process injection
> - No dylib hooks
> - SIP stays enabled
> - DriverKit virtual HID (dext), not a kext
>
> 🧵👇 [attach `docs/assets/architecture-exploded.webp`]

**Tweet 2 (Architecture):**
> Most tools fight at the app layer and break on every update.
>
> Skypro splits into two stacks:
> 1️⃣ SkyLight behind-window mirroring (utility-QoS background thread, drag-aware, adaptive FPS)
> 2️⃣ DriverKit Virtual HID via Apple-notarized Karabiner DriverKit (dext, user-space extension) + 3 active CGEventTaps (mask includes MouseMoved; physical events take an early fast path — no 0ms claim)

**Tweet 3 (Security & Hygiene):**
> Clean engineering details baked in:
> • Mandatory 3-way gate (Screen Recording + Accessibility + Virtual HID)
> • Randomized IPC paths: persisted-UUID control socket + install-time-randomized bridge socket, both 0600 with peer UID checks (manifest stays at a fixed path)
> • Anti-stick watchdogs + physical mouse/Esc takeover
> • One-click uninstall of Skypro components (preserves pre-existing Karabiner; TCC records remain)
> • Update checks off by default; no telemetry
>
> Open-source (MIT): `<your-github-repo-url>`

---

## 5. 中文社媒发布文案（即刻 / 小红书 / V2EX / 公众号）

**标题：**
> 开源了个 macOS 工具 **Skypro**：免关 SIP、无 dylib Hook、无进程注入，用窗口镜像 + DriverKit 虚拟 HID 应对防截屏与合成输入检测

**正文：**
> 做 macOS 自动化、GUI Agent 或无障碍辅助的同学，一定踩过这两个终极天坑：
> 1. 遇到 `sharingType = none`（防截屏）窗口，系统录屏 / 截屏直接全黑；
> 2. 普通 `CGEvent` 软件模拟键鼠，在应用层一查 `f41 / f87 / f42 / f45` 直接露馅。
>
> 今天把 **Skypro** 开源了（原生 SwiftUI + Objective-C / C，MIT 协议，Apple Silicon 原生）：
> - **左路 · 底层窗口镜像**：utility QoS 后台线程自动发现防截屏窗口，经 SkyLight 抓取像素在原窗口正下方同层渲染镜像窗，系统截屏 API 直接可读，拖拽防露边；
> - **右路 · DriverKit 虚拟 HID**：3 个 active CGEventTap（mask 包含 `MouseMoved`）拦截可表示为标准 HID 的合成事件，经 root 桥转发到 Apple 公证的开源 Karabiner DriverKit 系统扩展（dext，用户态扩展，非 kext）；Unicode/IME、`NX_SYSDEFINED`、后台定向键盘等透传路径会在用户态做字段规范化；**全程免关 SIP**；
> - **工程细节**：控制 Socket UUID 首次生成并持久化、bridge Socket 安装期随机化，均 `0600` 并校验 peer UID；物理鼠标走提前返回的快路径（未宣称零开销）；安装强校验 pkg SHA-256 与 Developer ID Installer 签名；卸载按 manifest 归属只清理 Skypro 组件（保留已有独立 Karabiner 安装）；更新检查默认关闭，无遥测。
>
> 配了一张两列爆炸架构图，一眼看懂每层怎么工作的 👇
> GitHub：`<your-github-repo-url>`
