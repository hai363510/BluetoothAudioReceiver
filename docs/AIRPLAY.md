# AirPlay 运行库

应用通过独立 UxPlay 进程接收 AirPlay，不依赖 Python 或 ServerManager。UxPlay 需要完整的 Windows UCRT64 运行库及 GStreamer 插件，仅复制 uxplay.exe 无法运行。

## 默认运行库

应用始终使用 EXE 所在目录下的 `runtime/uxplay/bin/uxplay.exe`，无需用户配置路径。旧配置中的 `AirPlayPath` 自动忽略，不影响程序移动后的启动。运行库需同时包含 `gst-inspect-1.0.exe`、所需 DLL 和 `runtime/uxplay/lib/gstreamer-1.0` 插件目录。应用检查 `d3d11videosink`、`wasapisink`、`h264parse` 和 `decodebin`。

## 随程序部署

从已经构建完成的 UCRT64 目录导入运行文件：

```powershell
./tools/Import-AirPlayRuntime.ps1 -RuntimeRoot 'D:/path/to/msys64/ucrt64'
```

默认输出为 `bin/runtime/uxplay`，包含 DLL、插件、插件扫描器及源安装已有的许可证，构建后与 EXE 一同打包。用户解压完整程序包即可使用；缺少运行库时提示使用完整程序包。导入脚本不会安装软件、修改源安装或更改防火墙。

运行库未包含在 Git 中。生成分发包时须保留 UxPlay 的 GPLv3 许可证、对应源码、所用补丁及构建说明，以及所分发依赖各自的许可材料。导入脚本只复制运行库和已有许可证，不会自动生成完整的源码合规包。

本次移植参考的 UxPlay 为 1.74，固定提交 `d8d99555473dc3fdfd3e23cdfd3d0ba3e7a8c209`，上游：[FDH2/UxPlay](https://github.com/FDH2/UxPlay)。原项目在该版本上限制 Windows mDNS 默认网卡为带网关的以太网或 Wi-Fi，避免优先选择 VPN 虚拟网卡。补丁见本目录 `windows-mdns-interface.patch`。

构建所需的 MSYS2 UCRT64 包为 cmake、gcc、ninja、libplist、gstreamer、gst-plugins-base、gst-plugins-good、gst-plugins-bad、gst-libav（均使用 `mingw-w64-ucrt-x86_64-` 前缀）。对上游固定提交应用补丁后，以 `/ucrt64` 为安装前缀执行 CMake / Ninja 构建并安装，再使用导入脚本。

## 连接和冲突

手机和电脑应位于同一局域网。AirPlay 使用 UDP 5353 发现，固定使用 TCP/UDP 35000–35002 接收并全屏显示，旧配置中的端口与全屏设置不再生效。应用不自动开放防火墙；请按实际网络环境允许接收程序的局域网通信。

如果原 ServerManager 已运行 AirPlay，请在原脚本监控页面停止，再启动本应用的 AirPlay。端口检查与实际绑定之间仍可能发生竞争，以 UxPlay 日志和实际连接为准。显示“进程已启动”只代表进程存在，不代表已完成设备发现或接收到画面。
