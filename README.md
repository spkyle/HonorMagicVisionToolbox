# Magic 视界工具箱 (Honor Magic Vision Toolbox)

> **重要提醒：v1.1.0 只支持 Magic 视界 10.0.0.63（C233HONORSP3，.NET 8）。老版本 Magic 视界请用 v1.0.2。**  
> **Compatibility notice: v1.1.0 works only with Magic Vision 10.0.0.63 (C233HONORSP3, .NET 8). If you are on an older Magic Vision version, stay on v1.0.2.**

给荣耀笔记本 Magic 视界用的运行时增强工具，顺手修掉官方界面里的一些问题。涉及顶部状态栏、底部 Dock、控制中心、通知中心和压力触控板。

- 项目仓库：https://github.com/spkyle/HonorMagicVisionToolbox
- 发行版本：https://github.com/spkyle/HonorMagicVisionToolbox/releases/latest
- 更新日志：[CHANGELOG.md](CHANGELOG.md)
- English README: [README_EN.md](README_EN.md)
- 开发说明：[AGENTS.md](AGENTS.md)

加载方式有两条：顶部栏和 Dock 走 .NET 8 的 `STARTUP_HOOKS`，控制中心和通知中心走 .NET Framework 4.8 的 `AppDomainManager`。都在进程启动时按需加载，不改官方程序集，也不动数字签名。所有功能都在 **Magic 视界设置 →「Magic 视界工具箱」** 里，可单独开关或卸载。

---

## 安装、卸载

### 安装
1. 在 [Releases](https://github.com/spkyle/HonorMagicVisionToolbox/releases/latest) 下载压缩包并解压（或克隆本仓库）。
2. 双击运行 **`一键安装.bat`**。
3. 在 UAC 权限弹窗中点 **“是”**，脚本会完成部署，然后重启顶部栏和控制中心。

> 发行包内已附带预编译程序集，无需安装 .NET SDK。若从源码目录运行安装脚本，将自动调用 `dotnet build -c Release`。

### 卸载
- **设置内卸载**：打开 Magic 视界设置 → **「Magic 视界工具箱」** → 底部点击 **「卸载并还原」**，授权 UAC 后自动清理全部文件并重启官方原版进程。
- **脚本卸载**：双击目录中的 **`一键卸载.bat`**（或在管理员 PowerShell 中运行 `restore_topbar.ps1`）。

---

## 功能说明

设置中心一共 **13 个开关**，分五组：一、桌面；二、顶部状态栏；三、底部 Dock 栏；四、系统增强；五、项目维护。三大组都有自己的总开关，可以单独关掉荣耀桌面、顶栏或底栏，切回 Windows 原生界面；附加功能挂在各组下面，主开关关了会一起禁用。设置页顶部能切简体中文和 English，改完立刻生效，选择保存在配置 `uiLanguage` 里：

### 一、桌面
1. **关闭荣耀桌面接管（还原 Windows 原生桌面）**（默认不勾选）  
   向荣耀桌面覆盖层（`DesktopHost.exe`）的官方隐藏消息窗发送 `WM_CLOSE`，让它正常退出，恢复 Windows 原生 `SysListView32`。桌面右键慢、左键框选掉帧、拖拽不跟手这些毛病都能一起解决。取消勾选、关闭总开关或卸载时，会用普通用户权限（Medium IL）拉起 `DesktopHost.exe`，荣耀桌面恢复原样。
   - **↳ 桌面右键加速和防假死预热**（保留荣耀桌面时生效）：解除 `DesktopHost.exe`、`MenuHostNative.exe`、`CardMenuHostNative.exe` 的 Win11 效能模式（EcoQoS）限频和低内存优先级。`MenuHostNative.exe` 执行完命令自己退出后，会用普通用户权限在后台预热。还会复接顶栏共享的 `SharedRawMouseInputRouter`，右键按下时提前聚焦桌面覆盖层。

### 二、顶部状态栏
2. **关闭顶部状态栏**（默认不勾选）  
   正常关闭荣耀顶部状态栏，释放顶部空间，最大化窗口可以铺满屏幕。关掉期间有三个恢复入口：快捷键 **`Ctrl + Alt + M`**、**右键底部 Dock 任意图标**、**系统托盘里的「Magic 视界工具箱」图标**，随时能重新打开设置或恢复顶栏。
   - **↳ 顶栏外观修复**：顶栏颜色跟着最大化窗口走。后台异步 `BitBlt` 取主色，按窗口句柄缓存，窗口动画期间不取样，不卡主线程；再按 ITU-R BT.709 亮度调整文字和 SVG 图标的深浅，同时过滤 PixPin 这类录屏浮层，避免顶栏误隐藏。最大化窗口下移 `1–3 px` 露出桌面缝隙时，把顶栏背景往下补住。控制中心、电池、音量、网络等弹窗和亚克力背景层也限制在屏幕内。
   - **↳ 顶栏交互增强**：在顶栏空白处按住左键拖动超过 `6 DIP`，可以还原并拖动当前最大化窗口；双击空白处切换最大化或还原。管理员运行的高权限窗口走 `WM_SYSCOMMAND` 还原。展开 `^` 托盘后，任意图标都能拖到顶栏固定，也能拖回 `^` 收进隐藏托盘，检测时补上了 Win11 的 `DWMWA_CLOAKED` 校验，不会留下卡死的钩子。右键顶栏图标会转发给原程序弹原生菜单，按 `Shift` 再右键仍然是从顶栏移除。
   - **↳ 未读消息同步到通知中心**（独立开关）：微信、飞书、钉钉、QQ 等应用的顶栏未读消息会生成卡片，放到右上角通知中心。通知按钮亮红色（`#ED3D37`），大约每 2 秒抖一下。点卡片直接拉起原应用窗口，微信 4.x 最小化到托盘也能叫出来。

### 三、底部 Dock 栏
3. **关闭底部 Dock 栏（还原 Windows 原生任务栏）**（默认不勾选）  
   正常关闭荣耀底部 Dock，释放底部空间，马上恢复 Windows 原生任务栏。多显示器切换或改分辨率时会自动守护。关掉开关就恢复荣耀底栏。
   - **↳ Dock 高刷动效**：绕开 WPF `CompositionTarget.Rendering` 的 60Hz 上限，也不受鼠标移动 `15ms` 输入节流影响。底栏动效活跃时，按显示器 **`IDXGIOutput::WaitForVBlank()`** 硬件垂直同步直驱 DirectComposition 渲染帧，同时让缩略图预览窗保持温热，避免冷启动掉帧。悬停缩放、图标弹出、二级预览滑动都按 120Hz 或 165Hz 满帧跑，闲着时 0% CPU。
   - **↳ Dock 交互增强**：右键开始按钮，弹出原生 Windows 快捷菜单（Win-X，任务管理器、终端、设备管理器、电源选项、运行都能找到）。用中键或关闭按钮关掉某个窗口时，其他预览继续展开，竖排列表自动贴底收紧。鼠标停在缩略图卡片上，会通过 `DwmRegisterThumbnail` 在桌面预览该窗口。从底栏图标斜着移向缩略图，经过分隔线或擦过旁边图标时预览不会断。

### 四、系统增强
4. **响应速度优化**  
   一个开关管四件事：控制中心、设置、通知按钮按下就响应，再点一下收起；设置窗口隐藏后热复用；通知中心直接唤醒，卡死会自动重建；控制中心和通知中心常驻硬件渲染，保证秒开；隐藏时用软件渲染省显存；闲置 3 分钟后释放内存。关闭后回到官方响应节奏，隐藏软件渲染和闲置释放也一起停用。
5. **隐藏通知中心 YOYOClaw 横幅**（独立开关，默认开启）  
   隐藏官方通知中心顶部的 YOYOClaw 宣传横幅，最近文档、最近剪贴板和未读通知都不动。
6. **折叠通知中心最近剪贴板**（独立开关，默认开启）  
   默认折叠，只显示官方同款「最近剪贴板」标题行和「展开 ⌄」按钮。展开后，标题、垃圾桶和「⌃ 收起」按钮垂直对齐，点「收起」或标题都能再次折叠。关掉开关就恢复官方原样。
7. **允许压力触控板三指轻触打开智慧搜索**（独立开关）  
   读写 `HKCU\SOFTWARE\PCManager\TouchPadSetting`，并向 Goodix ForcePad HID 发控制报文。可以单独关掉三指轻触「智慧搜索」，三指拖拽和其他多指手势不受影响。

---

## 日志位置
- `%TEMP%\MagicTaskbar\adaptive-topbar.log`
- `%TEMP%\MagicTaskbar\control-center-boost.log`
- `%TEMP%\MagicTaskbar\message-center-bridge.log`

---

## 安全说明、免责声明

1. **不改官方二进制**  
   源码全部公开，不改动、不替换、不破坏荣耀 Magic 视界、荣耀电脑管家或 Windows 的任何官方可执行文件（`.exe`）、动态库（`.dll`）和数字签名。功能都在运行时通过 .NET 官方扩展机制挂载：
   - 顶部栏和 Dock：`magictaskbar-ui.runtimeconfig.json` 配置 `STARTUP_HOOKS`，加载 `TopBarAdaptiveColor.dll`；
   - 控制中心和通知中心：`ControlCenterTrayUI.exe.config`、`MessageCenterUI.exe.config` 配置 `.NET AppDomainManager`，加载 `ControlCenterSpeedBoost.dll`、`MessageCenterBridge.dll`。

2. **没有后台服务，也不收集数据**  
   不装系统服务、驱动或开机计划任务，不改系统内核和系统保护文件，不连第三方服务器，不收集、记录或上传聊天内容和个人数据。用户配置、图标缓存、运行日志只保存在本机当前用户目录（`%APPDATA%\taskbarAndAIbar\`、`%TEMP%\MagicTaskbar\`）。

3. **配置有备份，可完整还原**  
   安装脚本写配置前，会先把原始 `.runtimeconfig.json`、`.exe.config` 备份成 `.bak` 文件。随时可以在设置页「Magic 视界工具箱」底部点 **「卸载并还原」**，或者运行 **`一键卸载.bat`** / `restore_topbar.ps1`，自动恢复官方原始配置、触控板默认设置，并清理全部补丁和临时文件。

4. **免责条款**  
   - 本项目只做个人研究和桌面体验增强，和荣耀终端有限公司（HONOR）没有官方关联或授权关系。  
   - 请通过本仓库官方页面获取源码或发行包，并在理解上述机制后自行决定是否使用。因官方软件版本更新、系统环境差异、第三方软件冲突或个人误操作造成的异常或损失，作者不承担相关责任；如官方更新后出现兼容问题，请先执行卸载还原。  
   - 下载、运行或二次分发本项目即视为您已知悉并同意本声明。
