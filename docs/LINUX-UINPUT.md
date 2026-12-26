# Linux uinput 等价路径

Skypro 在 macOS 上用内核虚拟 HID 生成硬件级键鼠事件。Linux 上有原生等价物：
`uinput` 内核模块。用户态进程打开 `/dev/uinput` 即可创建虚拟键盘/鼠标，
事件经 evdev 广播，`input_event` 结构只有 `timeval + type + code + value`
（24 字节），不带 injected/source 标记，应用侧无从判定事件来源。

本文档记录一条已实测的最小路径和冒烟工具，不改动 macOS 核心。

## 权限

`/dev/uinput` 默认只有 root 可写。长期免 sudo 的做法是 udev 规则 +
`input` 组：

```bash
echo 'KERNEL=="uinput", GROUP="input", MODE="0660"' \
  | sudo tee /etc/udev/rules.d/99-uinput.rules
sudo usermod -aG input "$USER"
sudo udevadm control --reload-rules
sudo udevadm trigger --name-match=uinput
```

重新登录后组生效；当前会话可用 `sg input -c '...'` 立即验证。
读回确认：`ls -l /dev/uinput` 应为 `crw-rw---- root input`。

遵循仓库红线「宁可不开，绝不错杀」：权限不足时工具直接报错退出，
不创建设备、不吞任何事件。

## 冒烟工具

```bash
python3 tools/linux/uinput_smoke.py
```

工具做四件事，任一失败退出码非 0：

1. 创建虚拟键鼠设备 `skypro-smoke-vhid`，在 `/proc/bus/input/devices`
   中找到其 event 节点；
2. 注入按键（A）、鼠标移动（REL_X +15 / REL_Y -7）、左键点击，
   经 evdev 读回逐项核对；
3. 防卡键看门狗：按住 B 键不放，1.5 秒后自动释放，读回释放事件；
4. 销毁设备，读回确认 `/proc/bus/input/devices` 中无残留。

注意：uinput 事件全桌面广播，注入的按键会落到当前焦点窗口。
运行前把焦点放在空终端或自建测试窗口。

## 实测数据

环境：一台 Linux 笔记本电脑，Linux Mint 22.3，kernel 7.0.0-42，
Python 3.12.3。

| 项 | 结果 |
|---|---|
| udev 规则后 `/dev/uinput` | `crw-rw---- root input`，普通用户免 sudo |
| 虚拟设备创建 | 成功，event 节点出现 |
| 按键/移动/点击 evdev 读回 | 全部命中，`basic_ok=true` |
| 看门狗释放 | 按住 1.5s 自动释放，实测 hold=1.5s |
| 销毁后残留 | 设备消失，零残留 |
| 退出码 | 0 |

## 范围边界

- 这是等价路径验证与冒烟工具，不是 Linux 版 Skypro：窗口镜像、
  事件吞噬重建等 macOS 机制在 Linux 上没有对应需求（uinput 事件
  本身即内核级）。
- 工具只创建/销毁自己的虚拟设备，不拦截、不改写任何现有输入。
