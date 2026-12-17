# Magic 视界工具箱 (Honor Magic Vision Toolbox)

**简体中文** | [English](README_EN.md)

> **兼容性提示：v1.1.0 仅支持 Magic 视界 10.0.0.63（C233HONORSP3，.NET 8）。旧版本 Magic 视界请继续使用 v1.0.2。**  
> **Compatibility notice: v1.1.0 supports Magic Vision 10.0.0.63 (C233HONORSP3, .NET 8) only. For older Magic Vision versions, please continue using v1.0.2.**

> **2026-12-17 服务更新提示：** 今天上午荣耀服务更新了 `NotifControlUI` 组件，导致两个现象：1. 更新清除了控制中心的插件注入文件（`ControlCenterSpeedBoost.dll`、`ControlCenterTrayUI.exe.config`），控制中心加速失效；请重新运行 **`一键安装.bat`** 恢复插件文件并重启控制中心。2. 官方通知中心当前显示旧版纯通知窗口，没有“最近剪贴板”等控件，相关折叠开关暂时没有可作用的对象；待官方切回新版通知中心后会自动恢复。

面向荣耀笔记本 Magic 视界的运行时增强工具，提供顶部状态栏、底部 Dock、控制中心、通知中心、压力触控板相关的功能增强和界面问题修复。

- 项目仓库：https://github.com/spkyle/HonorMagicVisionToolbox
- 发行版本：https://github.com/spkyle/HonorMagicVisionToolbox/releases/latest
- 更新日志：[CHANGELOG.md](CHANGELOG.md)
- English README: [README_EN.md](README_EN.md)

本工具通过两条 .NET 官方扩展机制在进程启动时按需加载：顶部栏、Dock 使用 .NET 8 的 `STARTUP_HOOKS`；控制中心、通知中心使用 .NET Framework 4.8 的 `AppDomainManager`。不修改官方程序集，不更改数字签名。全部功能可在 **Magic 视界设置 →「Magic 视界工具箱」** 中单独开关或卸载。

---

## 安装、卸载

### 安装
1. 从 [Releases](https://github.com/spkyle/HonorMagicVisionToolbox/releases/latest) 下载压缩包并解压（或克隆本仓库）。
2. 双击运行 **`一键安装.bat`**。
3. 在 UAC 提示中确认，脚本将完成部署并重启顶部栏、控制中心。

> 发行包内置预编译程序集，无需安装 .NET SDK。若从源码目录运行安装脚本，将自动调用 `dotnet build -c Release`。

### 卸载
- **设置内卸载**：打开 Magic 视界设置 → **「Magic 视界工具箱」** → 底部点击 **「卸载并还原」**，确认 UAC 后自动清理全部文件并重启官方进程。
- **脚本卸载**：双击目录中的 **`一键卸载.bat`**（或在管理员 PowerShell 中运行 `restore_topbar.ps1`）。

---

## 功能说明

设置中心包含 **13 个开关**，分为五组：一、桌面；二、顶部状态栏；三、底部 Dock 栏；四、系统增强；五、项目维护。三大组件均提供独立总开关：关闭后恢复 Windows 原生行为，并停用该组附加功能。设置页顶部提供简体中文、English 切换，更改立即生效，选择保存在配置 `uiLanguage` 中。

### 一、桌面
1. **关闭荣耀桌面接管（还原 Windows 原生桌面）**（默认不勾选）  
   向荣耀桌面覆盖层（`DesktopHost.exe`）的官方隐藏消息窗发送 `WM_CLOSE`，使其正常退出并恢复 Windows 原生 `SysListView32`，改善桌面右键延迟、左键框选掉帧、拖拽不跟随等问题。取消勾选、关闭总开关或卸载时，将以普通用户权限（Medium IL）启动 `DesktopHost.exe`，恢复荣耀桌面。
   - **↳ 桌面右键加速、防假死预热**（保留荣耀桌面时生效）：解除 `DesktopHost.exe`、`MenuHostNative.exe`、`CardMenuHostNative.exe` 的 Windows 11 效能模式（EcoQoS）限频和低内存优先级。`MenuHostNative.exe` 执行命令并自行退出后，以普通用户权限在后台预热。另接入顶栏共享的 `SharedRawMouseInputRouter`，在右键按下时提前聚焦桌面覆盖层。

### 二、顶部状态栏
2. **关闭顶部状态栏**（默认不勾选）  
   正常关闭荣耀顶部状态栏并释放顶部空间，使最大化窗口可以铺满屏幕。关闭期间提供三个恢复入口：快捷键 **`Ctrl + Alt + M`**、**右键底部 Dock 任意图标**、**系统托盘「Magic 视界工具箱」图标**，可随时重新打开设置或恢复顶栏。
   - **↳ 顶栏外观修复**：顶栏颜色跟随最大化窗口变化。通过后台异步 `BitBlt` 采样主色，按窗口句柄缓存结果，并在窗口动画期间暂停采样，避免阻塞主线程；按 ITU-R BT.709 亮度调整文字、SVG 图标明暗，同时过滤 PixPin 等录屏浮层，避免顶栏误隐藏。最大化窗口下移 `1–3 px` 露出桌面时，自动向下延伸顶栏背景覆盖缝隙。控制中心、电池、音量、网络等弹窗、亚克力背景层限制在当前显示器范围内。
   - **↳ 顶栏交互增强**：在顶栏空白处按住左键拖动超过 `6 DIP` 时，可还原并拖动当前最大化窗口；双击空白处切换最大化、还原。高权限窗口通过 `WM_SYSCOMMAND` 还原。展开 `^` 托盘后，任意图标可拖到顶栏固定，也可拖回 `^` 收起；增加 Win11 `DWMWA_CLOAKED` 校验，避免钩子滞留。右键顶栏图标转发至原程序原生菜单，按住 `Shift` 再右键仍为从顶栏移除。
   - **↳ 未读消息同步到通知中心**（独立开关）：微信、飞书、钉钉、QQ 等应用的顶栏未读消息会生成卡片并显示在右上角通知中心。通知按钮高亮为红色（`#ED3D37`），约每 2 秒轻抖一次。点击卡片将原应用窗口带到前台，支持微信 4.x 最小化到托盘后唤起。
   - **↳ 「退出 Magic 视界」菜单兜底**：官方退出目标进程未运行时，自动关闭荣耀桌面、优雅停止顶栏和 Dock，恢复 Windows 原生桌面和系统任务栏；官方退出通道正常时保持原行为。

### 三、底部 Dock 栏
3. **关闭底部 Dock 栏（还原 Windows 原生任务栏）**（默认不勾选）  
   正常关闭荣耀底部 Dock 并释放底部空间，恢复 Windows 原生任务栏。多显示器切换、分辨率变化时自动守护。关闭开关后恢复荣耀底栏。
   - **↳ Dock 高刷动效**：绕过 WPF `CompositionTarget.Rendering` 的 60Hz 上限，避开鼠标移动 `15ms` 输入节流。底栏动效播放期间，按显示器 `IDXGIOutput::WaitForVBlank()` 硬件垂直同步直驱 DirectComposition 渲染帧，同时让缩略图预览窗保持预热状态，避免冷启动掉帧。悬停缩放、图标弹出、二级预览滑动按显示器刷新率渲染，120Hz 屏幕实测 `120.0 fps`，帧间隔 p50 `8.33ms`；支持 165Hz、240Hz 高刷显示器，闲置时 0% CPU。
   - **↳ Dock 交互增强**：右键开始按钮显示原生 Windows 快捷菜单（Win-X，含任务管理器、终端、设备管理器、电源选项、运行等）。使用中键或关闭按钮关闭单个窗口时，其余预览保持展开，竖排列表自动贴底收紧。鼠标悬停缩略图卡片时，通过 `DwmRegisterThumbnail` 在桌面预览对应窗口。从底栏图标斜向移向缩略图，经过分隔线或擦过相邻图标时不会中断预览。

### 四、系统增强
4. **响应速度优化**  
   单个开关整合四项优化：控制中心、设置、通知按钮按下即响应，再次点击收起；设置窗口隐藏后热复用；通知中心直接唤醒，无响应时自动重建；控制中心、通知中心保持硬件渲染以确保快速打开。隐藏时采用软件渲染降低显存占用，闲置 3 分钟后释放内存。关闭后恢复官方响应节奏，同时停用隐藏软件渲染、闲置释放。
5. **隐藏通知中心 YOYOClaw 横幅**（独立开关，默认开启）  
   隐藏通知中心顶部的 YOYOClaw 宣传横幅，最近文档、最近剪贴板、未读通知不受影响。
6. **折叠通知中心最近剪贴板**（独立开关，默认开启）  
   默认折叠，仅显示官方同款「最近剪贴板」标题行、「展开 ⌄」按钮。展开后标题、垃圾桶、「⌃ 收起」按钮垂直对齐，点击「收起」或标题可再次折叠。关闭开关后恢复官方显示。
7. **允许压力触控板三指轻触打开智慧搜索**（独立开关）  
   读写 `HKCU\SOFTWARE\PCManager\TouchPadSetting`，并向 Goodix ForcePad HID 发送控制报文。可单独关闭三指轻触「智慧搜索」，三指拖拽及其他多指手势不受影响。

---

## 日志位置
- `%TEMP%\MagicTaskbar\adaptive-topbar.log`
- `%TEMP%\MagicTaskbar\control-center-boost.log`
- `%TEMP%\MagicTaskbar\message-center-bridge.log`

---

## 安全说明、免责声明

1. **不修改官方二进制**  
   源码全部公开，不改动、不替换、不破坏荣耀 Magic 视界、荣耀电脑管家或 Windows 的任何官方可执行文件（`.exe`）、动态库（`.dll`）和数字签名。功能均在运行时通过 .NET 官方扩展机制挂载：
   - 顶部栏、Dock：`magictaskbar-ui.runtimeconfig.json` 配置 `STARTUP_HOOKS`，加载 `TopBarAdaptiveColor.dll`；
   - 控制中心、通知中心：`ControlCenterTrayUI.exe.config`、`MessageCenterUI.exe.config` 配置 `.NET AppDomainManager`，加载 `ControlCenterSpeedBoost.dll`、`MessageCenterBridge.dll`。

2. **不安装后台服务，不收集数据**  
   不安装系统服务、驱动或开机计划任务，不修改系统内核、系统保护文件，不连接第三方服务器，不收集、记录、上传聊天内容、个人数据。用户配置、图标缓存、运行日志仅保存在本机当前用户目录（`%APPDATA%\taskbarAndAIbar\`、`%TEMP%\MagicTaskbar\`）。

3. **配置自动备份，支持完整还原**  
   安装脚本写入配置前，会将原始 `.runtimeconfig.json`、`.exe.config` 备份为 `.bak` 文件。可随时在设置页「Magic 视界工具箱」底部点击 **「卸载并还原」**，或运行 **`一键卸载.bat`** / `restore_topbar.ps1`，自动恢复官方原始配置、触控板默认设置，并清理全部补丁、临时文件。

4. **免责条款**  
   - 本项目仅用于个人研究和桌面体验增强，和荣耀终端有限公司（HONOR）无官方关联或授权关系。  
   - 请通过本仓库官方页面获取源码或发行包，并在理解上述机制后自行决定是否使用。因官方软件版本更新、系统环境差异、第三方软件冲突或个人误操作造成的异常或损失，作者不承担相关责任；如官方更新后出现兼容问题，请先执行卸载还原。  
   - 下载、运行或二次分发本项目即视为您已知悉并同意本声明。
