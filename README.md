# BluetoothAudioReceiver

面向 Windows 的蓝牙音频与投屏接收器，使用 C#、WinForms，集中提供蓝牙音频、AirPlay 苹果投屏、Miracast 无线投屏和 DLNA 视频投屏。当前版本：1.10。

窗口默认内容区为 400×350，白底、居中设备块与上下排列的操作按钮。四种功能使用同一级标签页；音量显示仅在蓝牙连接后出现。

## 投屏功能

- “AirPlay”：通过随程序部署的 UxPlay 接收 iPhone、iPad、Mac 的画面和声音，自动使用默认运行库、35000–35002 端口和全屏显示。界面只需填写设备名称，点击启动即可；开发者打包说明见 [AirPlay 运行库](docs/AIRPLAY.md)。
- “Miracast”：使用 Windows 原生无线显示，提供支持检查、启动、停止、投影设置和可选组件入口。默认空闲时隐藏接收窗口，有连接请求或投屏时显示。
- “视频投屏”：通过 DLNA 接收哔哩哔哩等兼容视频 App 下发的媒体链接，使用随程序部署的 VLC 播放。只需设备名称和启停，运行时不需要安装 Python。协议、部署及限制见 [视频投屏说明](docs/DLNA.md)。
- 各投屏功能分别启停，可与蓝牙音频页面共存；不会自动启动接收、安装组件或修改防火墙、安全策略与网络配置。
- 关闭主窗口仍在托盘运行，已启动的投屏保持运行；托盘“退出”释放本程序启动的投屏进程。应用异常结束也通过 Windows Job 释放所拥有的进程。
- 若原 ServerManager 正在运行相同接收服务，先在原管理页面停止再切换；本程序不接管或终止其他程序已经启动的接收端。原项目服务配置不自动迁移。
- 启动或检查通过只表示本机进程/依赖状态，仍须真实发送设备验证发现、画面、声音及断开。

## 功能

- 记住选定的手机。点击“连接”发起一次连接，连接成功后保持连接。
- 主窗口关闭或最小化后在系统托盘运行；再次启动程序可恢复已有窗口。
- 托盘右键菜单可以设置“登录 Windows 后自动在托盘启动”。
- 未连接时只能点击“连接”。连接中或已连接时只能点击“断开”。设备列表会自动更新。
- 主窗口底部显示实时音量柱，反映所连接手机 A2DP 会话的近期电平；有声音时跳动，暂停后平滑回落。它是音量历史显示，不是按频率划分的频谱。隐藏到托盘时停止控件采样。
- 自动记录连接日志和播放端诊断，每 5 秒采样一次；主窗口不显示日志。

## 运行要求

- 64 位 Windows 10 2004 或更高版本，目标系统为 Windows 11。
- .NET Framework 4.8。
- 支持蓝牙 A2DP 接收的适配器及驱动。

## 使用

1. 在 Windows 蓝牙设置中配对手机，退出其他蓝牙音频接收程序。
2. 运行构建生成的 `bin/BluetoothAudioReceiver.exe`，选择手机并点击“连接”，程序会记住选定的手机。
3. 在手机上选择电脑作为音频输出并播放音乐。
4. 关闭窗口即可保留托盘后台运行；双击托盘图标恢复窗口。
5. 需要开机运行时，在托盘右键菜单中勾选对应选项。移动程序后需取消再重新勾选，以更新启动路径。
6. 点击“断开”释放连接。掉线或连接失败后，可再次点击“连接”。彻底退出使用托盘菜单“退出”。

## 构建与检查

桌面主程序源码为 UTF-8 C#，其构建无需 C++ 工具链或 Python。视频投屏组件的开发打包使用 Python，方法见 [DLNA 构建说明](docs/DLNA.md)，最终程序运行不依赖系统 Python。桌面构建脚本使用系统 .NET Framework C# 编译器和微软官方 `Microsoft.Windows.SDK.Contracts` 10.0.19041.1。没有本机参考程序集时使用 `restore.ps1` 恢复的 `Microsoft.NETFramework.ReferenceAssemblies.net48` 1.0.3。

在项目目录中运行 PowerShell：

```powershell
.\restore.ps1
.\build.ps1
# 旧版程序运行中时，可构建到其他目录
.\build.ps1 -OutputDirectory .\dist\compact\bin
.\test.ps1
```

构建输出位于 `bin`。测试使用独立的数据目录，验证配置保存和旧配置默认值、日志轮换、中文日志、Windows 参数转义、端口冲突、接收进程释放与隔离，以及后台持续音频诊断。音频诊断检查依赖本机可用的 Windows 播放设备；测试不会启动投屏服务或更改系统设置。

```powershell
# 生成设备扫描及 Core Audio 诊断文件，不建立音频连接
.\bin\BluetoothAudioReceiver.exe --diagnose
# 检查 AirPlay 运行库和 Windows Miracast 支持，不启动接收服务
.\bin\BluetoothAudioReceiver.exe --diagnose-casting
# 直接在托盘启动
.\bin\BluetoothAudioReceiver.exe --tray
```

投屏诊断输出为配置目录中的 `casting-diagnostic.txt`；任一检查失败时退出码为 1。诊断使用随程序部署的默认运行库及已保存的 AirPlay 参数。

## 配置和日志

配置保存在 EXE 同目录的 `settings.json`，日志在同目录 `logs`，GStreamer 缓存在同目录 `cache/gstreamer`。目录需可写。首次启动只在新位置不存在配置时复制旧 `%LOCALAPPDATA%\BluetoothAudioReceiver\settings.json`，保留已选手机且不覆盖新配置。

- `receiver.log` 为当前日志，超过约 5 MiB 后轮换。
- `.1`、`.2`、`.3` 为最近三份历史日志，总量约 20 MiB。
- 记录连接阶段、耗时、设备 ID、状态变化、HRESULT、异常堆栈，以及输出设备、音量、静音、音频会话和 iPhone/A2DP 输入端电平。
- 文件只保存在本机，不自动上传。日志可能含本机路径、设备标识和音频会话进程名，仓库默认忽略日志与测试数据。
- 测试或便携运行时可设置 `BLUETOOTH_RECEIVER_DATA`，将配置和日志重定向到指定目录。

## 已知限制

连接成功或状态为 `Opened` 不代表已有音频数据。如果手机开始播放后仍无声，可以手动断开再连接。

电平是瞬时采样，可能包含其他程序的声音；单次零值或缺少音频会话不能证明手机没有发送音频。首次配对及手机确认仍需人工完成。开机启动、睡眠恢复和断线恢复的效果需在实际硬件上验证。

## 代码结构

- `src/MainForm.cs`：主窗口、托盘菜单和启动入口交互。
- `src/Receiver.cs`：蓝牙设备监听、手动连接和断开。
- `src/AudioDiagnostics.cs`：持续 Core Audio 诊断，只读取播放状态。
- `src/Settings.cs`：配置保存、开机启动设置和文件日志。
- `src/Program.cs`：进程入口、单实例处理和诊断模式。
- `src/Casting/`：投屏界面、独立 AirPlay/Miracast 接收端与通用进程生命周期管理。
- `tools/Import-AirPlayRuntime.ps1`：从已有运行库生成便携目录，不安装软件或修改源安装。
- `components/dlna/`：可独立测试和打包的视频投屏组件，独占 DLNA 协议、播放控制与诊断。
- `tools/Build-DlnaRuntime.ps1`、`test-dlna.ps1`：构建独立 DLNA 组件并验证与桌面的生命周期接口。
- `tests/`：配置、日志和持续诊断检查。

## 参考

- [微软 AudioPlaybackConnection 示例](https://learn.microsoft.com/en-us/windows/apps/develop/media-playback/enable-remote-audio-playback)
- [同类 A2DP 已连接但无声问题报告](https://github.com/N0ahTM/AudioPlaybackConnector2/issues/1)
