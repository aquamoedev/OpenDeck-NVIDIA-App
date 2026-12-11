# NVIDIA App 控制 · OpenDeck 插件

在 Windows 10/11 x64 上，用 OpenDeck 控制当前用户的 NVIDIA 游戏内覆盖。截图和录像保存在 NVIDIA App 设置的媒体位置。

## 安装和使用

1. 打开 NVIDIA App，在设置中启用 **NVIDIA Overlay（游戏内覆盖）**。在 NVIDIA App 设置中开启 **MCP server access**，供按键读取录像状态。需要带 NVIDIA App MCP 服务的版本（NVIDIA 文档列出 11.0.9.5xx 或更新版本）。
2. 按下文的「从源码构建」生成安装包。在 OpenDeck 打开 **Plugins → Install from file**，选择 `dist` 下的 `NVIDIA-App-OpenDeck-<版本>-Windows-x64.streamDeckPlugin`。
3. 在动作栏展开 **NVIDIA App**，将所需动作拖到按键上。

| 动作 | 按下后的效果 |
| --- | --- |
| 切换 NVIDIA 浮窗 | 唤出悬浮面板，再按关闭。 |
| 截图 | 调用 NVIDIA 截取当前画面，在 NVIDIA 图库查看。 |
| 开始或停止录像 | 同一键按一次开始，再按一次停止并保存。松开按键不会再触发。 |

**绿色圆点**表示待机，**红色方块**表示正在手动录像，**黄色沙漏**表示正在等待状态或暂时读不到状态。多个录像按键共享状态。切换页面、重开插件或通过键盘操作后，图标会按 NVIDIA 当前报告的状态更新。即时回放单独开启时，手动录像键仍可显示待机。

## 快捷键和状态

插件按下时读取当前用户的 NVIDIA 快捷键配置，支持自定义组合和 F13、F14 等按键。没有相应配置时，面板、截图、录像分别使用 NVIDIA 默认的 `Alt+Z`、`Alt+F1`、`Alt+F9`。在支持捕获的游戏中使用。要捕获桌面，请先在 NVIDIA Overlay 的设置中启用桌面捕获。

只有录像键可见时，插件才通过本机回环 HTTP 定期读取 `nvapp_overlay_get_status` 的 `recordingActive`。如果一直显示沙漏，检查 NVIDIA Overlay、MCP server access 和本地 HTTP 服务是否已启用。旧版 NVIDIA App 缺少这一接口时，快捷键仍可用，录像图标会保留沙漏。按下出现警示时，请确认游戏内覆盖正在同一 Windows 用户会话运行、按键已绑定，并松开键盘修饰键。

## 从源码构建

在含 [构建脚本](build.ps1) 的目录运行 `powershell -ExecutionPolicy Bypass -File .\build.ps1`。脚本使用 Windows 自带的 x64 .NET Framework 编译器，运行模拟按键与状态测试，并检查安装包中的清单、程序和图标。源码面向 .NET Framework 4.7.2 或以上。安装后的 `NvidiaDeck.exe --probe` 可打印当前三个快捷键的 Windows 虚拟键码和录像状态；只读探针在状态未知时返回退出码 3。

[NVIDIA 快捷键与捕获说明](https://www.nvidia.com/en-us/geforce/news/nvidia-app-download-and-features/) · [NVIDIA 状态字段说明](https://github.com/NVIDIA/skills/blob/main/skills/nvidia-app/references/mcp-tool-contract.md) · [本地服务连接方式](https://github.com/NVIDIA/skills/blob/main/skills/nvidia-app/references/connection.md)
