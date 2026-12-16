using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace BluetoothAudioReceiver.Casting
{
    internal sealed class AirPlayOptions
    {
        internal string Executable, Name;
        internal int Port;
        internal bool Fullscreen;
        internal void Validate()
        {
            if (string.IsNullOrWhiteSpace(Name) || Name.IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0)
                throw new ArgumentException("请填写有效的 AirPlay 设备名称。");
            if (Port < 1024 || Port > 65533) throw new ArgumentException("AirPlay 起始端口应为 1024–65533。");
        }
    }
    internal sealed class AirPlayReceiver : IDisposable
    {
        private OwnedProcess owned;
        internal static string ResolveExecutable(string configured)
        {
            string value = string.IsNullOrWhiteSpace(configured) ? Path.Combine("runtime", "uxplay", "bin", "uxplay.exe") : configured;
            string path = Path.GetFullPath(Path.IsPathRooted(value) ? value : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, value));
            if (!File.Exists(path)) throw new FileNotFoundException("未找到 UxPlay。请选择 uxplay.exe，或放入 runtime/uxplay/bin。", path);
            return path;
        }
        // CommandLineToArgvW-compatible escaping; values never pass through a shell.
        internal static string Quote(string value)
        {
            var result = new StringBuilder("\"");
            int slashes = 0;
            foreach (char c in value)
            {
                if (c == '\\') { slashes++; continue; }
                if (c == '"') result.Append('\\', slashes * 2 + 1).Append(c);
                else result.Append('\\', slashes).Append(c);
                slashes = 0;
            }
            return result.Append('\\', slashes * 2).Append('"').ToString();
        }
        internal static string Arguments(AirPlayOptions options)
        {
            options.Validate();
            return "-n " + Quote(options.Name.Trim()) + " -nh -p " + options.Port +
                " -s 1920x1080 -fps 30 -vs d3d11videosink -as wasapisink -nofreeze" + (options.Fullscreen ? " -fs" : "");
        }
        private static ProcessStartInfo StartInfo(string path, string arguments)
        {
            string bin = Path.GetDirectoryName(path);
            string root = string.Equals(Path.GetFileName(bin), "bin", StringComparison.OrdinalIgnoreCase) ? Path.GetDirectoryName(bin) : bin;
            var info = new ProcessStartInfo(path, arguments) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = bin, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
            info.EnvironmentVariables["PATH"] = bin + ";" + info.EnvironmentVariables["PATH"];
            string plugins = Path.Combine(root, "lib", "gstreamer-1.0");
            if (Directory.Exists(plugins))
            {
                info.EnvironmentVariables["GST_PLUGIN_PATH"] = plugins;
                info.EnvironmentVariables["GST_PLUGIN_SYSTEM_PATH"] = plugins;
            }
            string scanner = Path.Combine(root, "libexec", "gstreamer-1.0", "gst-plugin-scanner.exe");
            if (File.Exists(scanner)) info.EnvironmentVariables["GST_PLUGIN_SCANNER"] = scanner;
            string cache = Path.Combine(Settings.Folder, "cache", "gstreamer");
            Directory.CreateDirectory(cache);
            info.EnvironmentVariables["GST_REGISTRY"] = Path.Combine(cache, "registry.bin");
            return info;
        }
        internal string Check(AirPlayOptions options)
        {
            options.Validate();
            string exe = ResolveExecutable(options.Executable);
            string inspector = Path.Combine(Path.GetDirectoryName(exe), "gst-inspect-1.0.exe");
            if (!File.Exists(inspector)) throw new FileNotFoundException("UxPlay 旁缺少 gst-inspect-1.0.exe 和 GStreamer 运行库。", inspector);
            foreach (string element in new[] { "d3d11videosink", "wasapisink", "h264parse", "decodebin" })
            {
                var info = StartInfo(inspector, element);
                // Inspector output can be large; drain both pipes concurrently.
                using (var process = Process.Start(info))
                using (var lifetime = new OwnedProcess(process))
                {
                    process.OutputDataReceived += delegate { };
                    process.ErrorDataReceived += delegate { };
                    process.BeginOutputReadLine(); process.BeginErrorReadLine();
                    // A cold registry scans the installed plugins and may take tens of seconds.
                    if (!process.WaitForExit(60000)) throw new TimeoutException("GStreamer 检查超时：" + element);
                    if (process.ExitCode != 0) throw new InvalidOperationException("GStreamer 缺少组件：" + element);
                }
            }
            return "依赖检查通过；启动后仍需苹果设备连接验证画面和声音。";
        }
        internal void Start(AirPlayOptions options)
        {
            if (owned != null && owned.Running) throw new InvalidOperationException("AirPlay 已启动。");
            Stop();
            Check(options);
            CheckPorts(options.Port);
            var process = new Process { StartInfo = StartInfo(ResolveExecutable(options.Executable), Arguments(options)) };
            process.OutputDataReceived += delegate(object sender, DataReceivedEventArgs e) { if (e.Data != null) Log.Write("AirPlay: " + e.Data); };
            process.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e) { if (e.Data != null) Log.Write("AirPlay: " + e.Data); };
            try { process.Start(); }
            catch { process.Dispose(); throw; }
            owned = new OwnedProcess(process);
            process.BeginOutputReadLine(); process.BeginErrorReadLine();
            Log.Write("AirPlay 已启动 PID=" + owned.Id);
        }
        internal static void CheckPorts(int portBase)
        {
            if (portBase < 1024 || portBase > 65533) throw new ArgumentOutOfRangeException("portBase");
            // Hold all six sockets together while checking overlap within the requested range.
            var sockets = new System.Collections.Generic.List<Socket>();
            try
            {
                for (int port = portBase; port < portBase + 3; port++)
                    foreach (SocketType type in new[] { SocketType.Stream, SocketType.Dgram })
                    {
                        var socket = new Socket(AddressFamily.InterNetwork, type, type == SocketType.Stream ? ProtocolType.Tcp : ProtocolType.Udp);
                        sockets.Add(socket); socket.ExclusiveAddressUse = true;
                        socket.Bind(new IPEndPoint(IPAddress.Any, port));
                    }
            }
            finally { foreach (var socket in sockets) socket.Dispose(); }
        }
        internal bool Running { get { return owned != null && owned.Running; } }
        internal void Stop() { if (owned != null) { owned.Dispose(); owned = null; Log.Write("AirPlay 已停止"); } }
        public void Dispose() { Stop(); }
    }
}
