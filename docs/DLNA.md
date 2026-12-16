# 视频投屏（DLNA）

“视频投屏”页面让电脑作为 UPnP/DLNA MediaRenderer 出现在兼容视频 App 的设备列表中。它接收媒体 URL 和播放控制，由随程序部署的 VLC 播放；与 AirPlay 镜像、Miracast、蓝牙音频各自独立。

## 使用

电脑和手机接入同一局域网，打开“视频投屏”，确认设备名称后点击启动。在哔哩哔哩等支持标准 DLNA 的应用内点击 TV 投屏，选择该名称。媒体播放、暂停、跳转、音量和静音通过标准 UPnP 服务控制。

接收端固定使用 UDP 1900 进行 SSDP 发现、TCP 27278 提供设备描述和控制接口。自动选择局域网 IPv4 地址；日志记录实际通告地址。应用不自动修改防火墙或路由器，需要网络允许本机局域网发现和接收。原接收服务应先停止，避免重复设备和端口冲突。

设备可被发现不代表所有视频可播放。实际效果取决于 App 下发的 URL、格式、鉴权、清晰度与版权限制，不保证哔哩哔哩或其他应用的所有内容兼容。没有实现各视频平台的私有投屏协议或 DRM。

## 构建

桌面界面为 C#。DLNA 协议实现位于 `components/dlna/receiver`，从原 PythonCode DLNAServer 迁入；打包后的独立 EXE 不依赖系统 Python、原 PythonCode 目录或 ServerManager。Python 仅用于开发、测试和生成这个组件。

使用 Python 3.12 或更新的兼容版本：

```powershell
python -m venv components/dlna/.venv
./components/dlna/.venv/Scripts/python.exe -m pip install -r components/dlna/requirements-lock.txt
./components/dlna/.venv/Scripts/python.exe -m pytest -c components/dlna/pytest.ini components/dlna/tests -q
./build.ps1
./tools/Build-DlnaRuntime.ps1 -Python ./components/dlna/.venv/Scripts/python.exe -VlcRoot 'D:/path/to/VLC'
./test-dlna.ps1
# 可选：启动 VLC，用本机合成静音媒体验证完整播放控制（不访问外部视频）
./components/dlna/.venv/Scripts/python.exe tools/Test-DlnaPlayback.py --output ./bin
```

构建脚本支持 `-OutputDirectory`，与桌面构建输出设为同一目录。完整分发目录必须包含：

```text
BluetoothAudioReceiver.exe
runtime/
  dlna/DlnaWorker/DlnaWorker.exe
  dlna/DlnaWorker/_internal/...
  vlc/vlc.exe
  vlc/libvlc.dll
  vlc/libvlccore.dll
  vlc/plugins/...
```

构建脚本复制完整 VLC 目录，包括原有许可证材料。VLC 来自 [VideoLAN](https://www.videolan.org/vlc/)；分发时保留其许可证、对应源码获取信息和其他依赖许可。构建产物不提交 Git。

## 组件边界和数据

桌面通过标准输入发送 `stop`，通过标准输出 JSON 行接收 `ready`、`state`、`error`、`stopped` 事件。`ready` 只在 HTTP 服务与 SSDP 监听都建立后发出，不能用进程存在代替启动成功。桌面独立管理组件的 Windows Job，异常退出时同时释放组件和它启动的 VLC，正常停止时先发送退出指令与 SSDP 离线通知。

配置由桌面设置管理。日志、播放诊断和 VLC 的配置/缓存统一放在 EXE 目录下 `data/dlna`。媒体 URL 查询参数、用户密码和控制密码在日志中脱敏。VLC 控制接口只监听回环地址并使用每次生成的随机密码。

`test-dlna.ps1` 仅在回环地址启动打包组件、验证就绪握手和停止，不播放视频。协议测试覆盖 SOAP、事件订阅、SSDP、播放控制、日志及进程隔离；真实手机发现与视频播放仍需实机验证。
