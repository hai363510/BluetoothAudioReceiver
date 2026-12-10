# BluetoothAudioReceiver

面向 Windows 的蓝牙音频接收器，使用 C#、WinForms 和系统的 `AudioPlaybackConnection` 接口，让 iPhone 等蓝牙音源通过电脑的耳机或扬声器播放声音。当前版本：1.7。

## 功能

- 记住选定的手机，启动时自动连接，连接断开后自动重试。
- 主窗口关闭或最小化后在系统托盘运行；再次启动程序可恢复已有窗口。
- 托盘右键菜单提供可勾选的“自动连接并在断线后重试”和“登录 Windows 后自动在托盘启动”。
- 主窗口提供“连接”和“断开”；连接成功后“断开”可用，设备列表自动更新。
- 主窗口底部显示实时音量柱，反映所连接手机 A2DP 会话的近期电平；有声音时跳动，暂停后平滑回落。它是音量历史显示，不是按频率划分的频谱。隐藏到托盘时停止控件采样。
- 已连接时忽略重复连接请求；释放旧连接后等待约 2 秒再重连。
- 每轮首次连接成功后立即自动断开，等待 1 秒再连接一次；第二次成功后保持连接，不再重复。不再根据音频电平决定是否执行。
- 自动记录连接日志和播放端诊断，每 5 秒采样一次；主窗口不显示日志。

## 运行要求

- 64 位 Windows 10 2004 或更高版本，目标系统为 Windows 11。
- .NET Framework 4.8。
- 支持蓝牙 A2DP 接收的适配器及驱动。

## 使用

1. 在 Windows 蓝牙设置中配对手机，退出其他蓝牙音频接收程序。
2. 运行构建生成的 `bin/BluetoothAudioReceiver.exe`，选择手机并点击“连接”，程序会记住选定的手机。
3. 在托盘右键菜单中勾选“自动连接并在断线后重试”，在手机上选择电脑作为音频输出并播放音乐。
4. 关闭窗口即可保留托盘后台运行；双击托盘图标恢复窗口。
5. 需要开机运行时，在托盘右键菜单中勾选对应选项。移动程序后需取消再重新勾选，以更新启动路径。
6. “断开”会关闭自动连接；在托盘右键菜单中重新勾选“自动连接并在断线后重试”可恢复。彻底退出使用托盘菜单“退出”。

## 构建与检查

源码为 UTF-8 C#，无需 C++ 工具链。当前构建脚本使用系统 .NET Framework C# 编译器、.NET Framework 4.5.1 参考程序集中的 facade，以及微软官方 NuGet 包 `Microsoft.Windows.SDK.Contracts` 10.0.19041.1。请先安装所需参考程序集；`restore.ps1` 只恢复 Windows SDK NuGet 编译依赖。

在项目目录中运行 PowerShell：

```powershell
.\restore.ps1
.\build.ps1
.\test.ps1
```

构建输出位于 `bin`。测试使用独立的数据目录，验证配置保存和损坏恢复、日志轮换、中文日志以及后台持续音频诊断。音频诊断检查依赖本机可用的 Windows 播放设备。

```powershell
# 生成设备扫描及 Core Audio 诊断文件，不建立音频连接
.\bin\BluetoothAudioReceiver.exe --diagnose
# 直接在托盘启动
.\bin\BluetoothAudioReceiver.exe --tray
```

## 配置和日志

配置保存在 `%LOCALAPPDATA%\BluetoothAudioReceiver\settings.json`。日志默认在 EXE 同目录的 `logs` 文件夹；目录不可写时使用 `%LOCALAPPDATA%\BluetoothAudioReceiver\logs`。

- `receiver.log` 为当前日志，超过约 5 MiB 后轮换。
- `.1`、`.2`、`.3` 为最近三份历史日志，总量约 20 MiB。
- 记录连接阶段、耗时、设备 ID、状态变化、HRESULT、异常堆栈，以及输出设备、音量、静音、音频会话和 iPhone/A2DP 输入端电平。
- 文件只保存在本机，不自动上传。日志可能含本机路径、设备标识和音频会话进程名，仓库默认忽略日志与测试数据。
- 测试或便携运行时可设置 `BLUETOOTH_RECEIVER_DATA`，将配置和日志重定向到指定目录。

## 已知限制

连接成功或状态为 `Opened` 不代表已有音频数据。1.7 版按固定顺序初始化：首次连接成功，立即自动断开，等待 1000ms 后重新连接。间隔从旧连接释放完成后计时，实际连接完成时间还取决于 Windows 蓝牙接口。第二次成功后不再自动断开，不等待电平检查，也不因已有声音而跳过。

用户手动断开、切换手机或退出会取消尚未完成的连接和等待。用户显式开始新的连接，或设备实际掉线后重新连接，重新允许一次初始化流程；重复点击已连接的同一手机不会重建连接。流程保持自动连接开关不变，即使开关关闭，也完成这一次初始化重连。普通连接释放仍保留原有 2 秒保护间隔，首次成功后的指定初始化重连使用 1 秒。硬件效果仍需实机确认。

电平是瞬时采样，可能包含其他程序的声音；单次零值或缺少音频会话不能证明手机没有发送音频。首次配对及手机确认仍需人工完成。开机启动、睡眠恢复和断线恢复的效果需在实际硬件上验证。

## 代码结构

- `src/MainForm.cs`：主窗口、托盘菜单和启动入口交互。
- `src/Receiver.cs`：蓝牙设备监听、连接、取消和重试。
- `src/AudioDiagnostics.cs`：持续 Core Audio 诊断，只读取播放状态。
- `src/StartupAudioCheck.cs`：音频电平数据和仅执行一次、间隔 1000ms 的初始化重连策略。
- `src/Settings.cs`：配置保存、开机启动设置和文件日志。
- `src/Program.cs`：进程入口、单实例处理和诊断模式。
- `tests/`：配置、日志和持续诊断检查。

## 参考

- [微软 AudioPlaybackConnection 示例](https://learn.microsoft.com/en-us/windows/apps/develop/media-playback/enable-remote-audio-playback)
- [同类 A2DP 已连接但无声问题报告](https://github.com/N0ahTM/AudioPlaybackConnector2/issues/1)
