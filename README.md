<div align="center">

<img src="docs/assets/logo.png" width="92" height="92" alt="Skypro Logo" />

# Skypro

**防止被 AI Computer Use 点击的软件检测 —— 无 dylib Hook、无进程注入，更安全地使用 Computer Use**<br/>
*无 dylib Hook · 无进程注入 · 免关 SIP · DriverKit 虚拟 HID · Apple Silicon (`arm64`)*

[![macOS](https://img.shields.io/badge/macOS-13%20Ventura%20%7C%2014%20Sonoma%20%7C%2015%20Sequoia%2B-000000?logo=apple&logoColor=white)](#支持版本与环境要求)
[![Arch](https://img.shields.io/badge/架构-Apple%20Silicon%20(arm64)-2563EB)](#支持版本与环境要求)
[![Input](https://img.shields.io/badge/输入-DriverKit%20虚拟%20HID-0D9488)](#架构原理)
[![License](https://img.shields.io/badge/License-MIT-4F46E5)](LICENSE)

**简体中文** | [English](README.en.md)

</div>

---

## 架构原理

![Skypro 架构原理拆解 — 底层窗口镜像与 DriverKit 虚拟 HID](docs/assets/architecture-exploded-zh.webp)

- **底层窗口镜像（左）**：后台镜像线程使用 `QOS_CLASS_UTILITY` QoS 调度提示（仅调度提示，不是核心绑定），全局扫描 `sharingType = none` 窗口，通过 `SkyLight` 抓取像素（macOS 15+ 使用抓取选项 `0x5`，macOS 13/14 保持 `0x4`，详见 [docs/KERNEL_VHID.md](docs/KERNEL_VHID.md)）并在其正下方渲染鼠标穿透的 `readOnly` 镜像窗（`NSWindowBelow`）；拖拽瞬间自动隐藏防露边，后台自动降帧省电。
- **DriverKit 虚拟 HID（右）**：3 个 active `CGEventTap`（HID / Session / AnnotatedSession，事件 mask **包含 `MouseMoved`**；线程使用 `USER_INTERACTIVE` QoS 与 `thread_time_constraint_policy` 调度提示，不是硬实时或核心绑定的保证）拦截可表示为标准鼠标/键盘 HID 的软件合成事件，交给 `SkyproHIDBridge` 转发至 `Karabiner-DriverKit-VirtualHIDDevice v9.0.0` **DriverKit 系统扩展（dext，用户态扩展，不是 kext/内核内代码）**，再由 macOS `IOHID` 作为虚拟硬件事件分发。物理键鼠走提前返回的快路径（代码内注释约 20ns，未做基准测试）；Unicode/IME、`NX_SYSDEFINED`、后台定向键盘等透传路径会在用户态做字段规范化。

---

## 核心特性

- **防止被 Computer Use 点击的软件检测（无 dylib Hook / 无进程注入）**：不改动目标应用、不注入 dylib、不关闭 SIP；通过 3 个 active `CGEventTap` 拦截或透传事件（含 `MouseMoved`），并在透传、Unicode/IME、`NX_SYSDEFINED` 与后台定向事件等路径做用户态字段规范化改写。软件点击与输入如可表示为标准 HID，则经桥接转发给 DriverKit 虚拟 HID 系统扩展（dext，用户态扩展）由 `IOHID` 分发；受保护窗口通过 `SkyLight` 在下方镜像显示。
- **DriverKit 虚拟 HID 输入**：软件合成事件经 `SkyproHIDBridge` 转发给 Karabiner DriverKit 系统扩展，重新上报为系统可见的虚拟 HID 事件；这不是内核内 kext 实现，少数不可表示为标准 HID 的事件（Unicode/IME、后台定向键盘等）仍走透传并做用户态字段规范化。
- **三道强制准入门槛**：启动自动校验**屏幕录制 + 辅助功能 + Kernel Virtual HID 驱动/桥接就绪**，未全部就绪前锁定保护功能。
- **关键运行路径随机化（并非零固定路径）**：安装期/首次启动随机化运行路径；以下固定路径仍存在：`/Library/Preferences/com.skypro.app.plist`（安装清单，`0644`）、固定 Karabiner 路径（如 `/Library/Application Support/org.pqrs/Karabiner-DriverKit-VirtualHIDDevice`、`/Applications/.Karabiner-VirtualHIDDevice-Manager.app`）、用户 `com.skypro.app` defaults、`~/Library/Logs/SkyproTester/tester_events.log`（测试器日志）等。
  - 控制 Socket：`$TMPDIR/<uuid>.sock`（`0600`，UUID 首次启动随机生成并持久化在用户 defaults；`$TMPDIR` 路径过长时回退 `/tmp/.<uuid>.sock`）
  - Bridge Socket：`/tmp/.<uuidv4>.sock`（`0600`，安装期随机生成；端点文件 `/Library/Application Support/<uuid>/.<uuid>` 亦为 `0600`，通过 `O_EXCL` 临时文件 + `rename` 安全创建；均属主为允许的 console/登录用户，允许 UID 来自 `--allow-uid`，未指定时非 root 取 euid、root 取 `/dev/console` 属主，bridge 以 root 运行且允许 UID 非 0 时 chown 给该用户；accept 后用 `getpeereid` 校验 peer uid，不匹配即拒绝并记日志，root 亦不例外除非允许 UID 为 0）
  - 应用日志：`~/Library/Logs/<uuid>/<uuid>.log`（`0700` / `0600`）
  - 系统支持目录、LaunchDaemon 与守护进程日志：安装期 UUID 随机化（支持目录 `755`，日志目录 `0700`，bridge 日志文件以 `0600` 创建）
  - 测试器日志：`~/Library/Logs/SkyproTester/tester_events.log`（目录 `0700` / 文件 `0600`，`O_NOFOLLOW`，可用 `SKYPRO_E2E_TARGET_LOG` 覆盖；键入字符、输入文本与模拟消息在日志中脱敏为 `[REDACTED len=N]`）
- **Swift (SwiftUI) + OC/C 混编架构**：原生 SwiftUI 状态栏极简面板 + 紧贴系统设置边框的「拖拽即授权」引导小窗，底层为面向实时路径优化的 `-O3` C/OC 引擎。
- **驱动 pkg 校验与一键卸载**：Releases 版在构建时将已验证的 pkg 内置到 `Skypro.app/Contents/Resources/`；仓库不跟踪 `.pkg`（`.gitignore` 忽略 `*.pkg`）。构建、CI 与安装脚本都会强制校验 `KARABINER_PKG_SHA256` 与 `pkgutil --check-signature`（必须含 Developer ID Installer 与团队 ID `G43BCU2T37`）后才打包/安装，校验失败即中止；缺少内置或本地 pkg 时，构建/安装脚本会联网从 GitHub 下载并先校验再使用。一键卸载只清理 Skypro 自己的 UUID/legacy 组件与用户残留（best-effort 清理用户日志目录与 `com.skypro.app` defaults）；仅当安装清单 `SDInstallKarabinerPkgInstalled` 为 true（即由 Skypro 安装）时才停用/删除共享 Karabiner DriverKit 驱动，既有独立 Karabiner 安装会被保留；TCC 授权记录不会被卸载脚本清除。
- **内置一键测试面板**：在 Skypro 面板底栏点击「**测试**」直接打开内置独立测试窗口（免额外下载、免额外授权），默认开启防截屏（`sharingType = none`），实时捕获点击来源软件名 / PID 与 `f41 / f87 / f42 / f45`，支持实测截屏与模拟点击前后对比；测试器日志写入私有路径并按上文说明脱敏键入字符、文本内容与模拟消息。
- **三重防卡键保护**：物理点击或按 `Esc` 立即复位；按键/鼠标空闲自动释放（1.5s / 3.0s）；退出同步硬件复位。

---

## 支持版本与环境要求

| 项目 | 要求 |
|---|---|
| **macOS 版本** | **macOS 13 Ventura / macOS 14 Sonoma / macOS 15 Sequoia 及以上** |
| **芯片架构** | **Apple Silicon (`arm64`)** — M1 / M2 / M3 / M4 |
| **SIP 状态** | **保持开启**（无需关闭 SIP） |
| **系统权限** | 屏幕录制 + 辅助功能 |
| **驱动扩展** | [Karabiner-DriverKit-VirtualHIDDevice](https://github.com/pqrs-org/Karabiner-DriverKit-VirtualHIDDevice) v9.0.0 DriverKit 系统扩展（dext，用户态扩展；App 内置一键安装与卸载） |

---

## 快速使用

1. 前往 [Releases](https://github.com/tu95/Skypro/releases) 下载 **`Skypro-v0.0.3-macOS-arm64.zip`**，解压后拖入 `/Applications`。
2. 打开 `Skypro.app`，按提示授予**屏幕录制**与**辅助功能**权限，并点击「**一键安装**」安装 DriverKit 虚拟 HID 驱动扩展。
3. 在「**系统设置 → 通用 → 登录项与扩展 → 驱动程序扩展**」中启用驱动扩展即自动解锁；点击面板底栏「**测试**」即可亲自对比防截屏与虚拟 HID 效果。

开源构建默认使用 ad-hoc 签名（未经 Apple 公证，非 Developer ID 签名）；若 Gatekeeper 提示，可执行：

```bash
xattr -cr /Applications/Skypro.app
```

### 一键卸载 Skypro 组件

打开 Skypro 面板，点击右下角「**⋯ → 一键卸载内核驱动…**」，或运行：

```bash
sudo /Applications/Skypro.app/Contents/Resources/uninstall_vhid.sh
```

卸载会停用/删除 Skypro 安装的 UUID 与 legacy LaunchDaemon、桥接程序、Socket、日志及支持目录，并 best-effort 清理用户日志目录与 `com.skypro.app` defaults。共享 Karabiner DriverKit 驱动仅当安装清单 `SDInstallKarabinerPkgInstalled` 为 true（由 Skypro 安装）时才会停用并删除；既有独立 Karabiner 安装与回执会被保留。TCC 屏幕录制/辅助功能授权记录不会被卸载脚本清除（App 也不再调用 `tccutil reset` 清理授权），测试器日志目录 `~/Library/Logs/SkyproTester/` 也不在卸载脚本清理范围内。

---

## 构建与测试

```bash
./build.sh        # 编译一体化 Skypro.app（含内置测试面板）与 SkyproHIDBridge（缺少内置 pkg 时会联网下载并校验）
make test         # 键位映射、Karabiner v9 回环、随机 Socket、0600 权限/--allow-uid 校验、测试器日志隐私与事件分类器单元测试
make e2e          # 32 项实机端到端测试（先在 Skypro 面板点「测试」打开测试窗口；默认读取 ~/Library/Logs/SkyproTester/tester_events.log，可用 SKYPRO_E2E_TARGET_LOG 覆盖）
```

---

## 后续规划

- [x] **Swift (SwiftUI) + OC/C 混编架构**：原生 SwiftUI 界面 + `-O3` C/OC 底层核心引擎。
- [x] **驱动 pkg 构建期内置与校验**：构建/安装时强制校验 SHA-256 与 Developer ID Installer 签名；Releases 产物内置验证后的公证版 pkg，缺少内置包时联网下载后校验。
- [ ] **独立自研 Skypro DriverKit `.dext`**：获批 Apple `com.apple.developer.driverkit.family.hid.virtual.device` 权限后切换为完全自研 DriverKit 系统扩展。

---

## 致谢与出处

Skypro 的虚拟 HID 能力内置并基于 **[Karabiner-DriverKit-VirtualHIDDevice](https://github.com/pqrs-org/Karabiner-DriverKit-VirtualHIDDevice)**（`v9.0.0`）实现。该 Apple 公证的开源 DriverKit 虚拟 HID 系统扩展（dext，用户态扩展）由 **Fumihiko Takayama（[pqrs-org](https://github.com/pqrs-org)）** 开发并以 Public Domain 开源发布——谨向 Karabiner-Elements 团队致敬，让现代 macOS 无需关闭 SIP 也能使用 DriverKit 虚拟键鼠！

---

## 文档与协议

- [Kernel Virtual HID 详解](docs/KERNEL_VHID.md) · [随机控制 Socket 接口](docs/CONTROL_API.md)
- 默认不联网（更新检查默认关闭，可手动检查或开启自动检查，此时访问 GitHub Releases API；无遥测、无数据上传）；源码构建或缺少内置驱动包时会联网下载并校验。基于 [MIT](LICENSE) 协议开源。
