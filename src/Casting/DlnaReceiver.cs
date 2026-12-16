using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading.Tasks;

namespace BluetoothAudioReceiver.Casting
{
    // Desktop adapter depends only on the worker's JSON-line lifecycle protocol.
    internal sealed class DlnaReceiver : IDisposable
    {
        private Process process;
        private OwnedProcess owned;
        private volatile string status = "视频投屏 · 未启动";
        private static string WorkerPath { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "runtime", "dlna", "DlnaWorker", "DlnaWorker.exe"); } }
        private static string VlcPath { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "runtime", "vlc", "vlc.exe"); } }
        [DataContract] private sealed class WorkerEvent
        {
            [DataMember(Name = "event")] public string Kind { get; set; }
            [DataMember(Name = "state")] public string State { get; set; }
            [DataMember(Name = "message")] public string Message { get; set; }
        }
        internal string Check()
        {
            if (!File.Exists(WorkerPath) || !File.Exists(VlcPath))
                throw new FileNotFoundException("视频投屏组件缺失，请使用包含 runtime 文件夹的完整程序包。");
            return "视频投屏组件已就绪";
        }
        internal void Start(string name, string host = null, int? port = null)
        {
            if (Running) throw new InvalidOperationException("视频投屏已启动。");
            if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0)
                throw new ArgumentException("请填写有效的设备名称。");
            Stop(); Check();
            var ready = new TaskCompletionSource<bool>();
            string data = Path.Combine(Settings.Folder, "data", "dlna");
            Directory.CreateDirectory(data);
            var info = new ProcessStartInfo(WorkerPath,
                "--name " + ProcessArguments.Quote(name.Trim()) + " --vlc " + ProcessArguments.Quote(VlcPath) +
                " --data-dir " + ProcessArguments.Quote(data) + (port.HasValue ? " --port " + port.Value : "") +
                (host == null ? "" : " --host " + ProcessArguments.Quote(host)))
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(WorkerPath),
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            };
            var child = new Process { StartInfo = info, EnableRaisingEvents = true };
            child.OutputDataReceived += delegate(object sender, DataReceivedEventArgs e)
            {
                if (string.IsNullOrEmpty(e.Data)) return;
                try
                {
                    WorkerEvent update;
                    using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(e.Data)))
                        update = (WorkerEvent)new DataContractJsonSerializer(typeof(WorkerEvent)).ReadObject(stream);
                    if (update == null) return;
                    if (update.Kind == "ready") { status = "已就绪，请在视频 App 中选择此设备"; ready.TrySetResult(true); }
                    else if (update.Kind == "error") { status = update.Message; ready.TrySetException(new InvalidOperationException(update.Message)); }
                    else if (update.Kind == "state")
                        status = update.State == "PLAYING" ? "正在播放" : update.State == "PAUSED_PLAYBACK" ? "已暂停" :
                            update.State == "TRANSITIONING" ? "正在加载视频…" : "已就绪，等待投屏";
                }
                catch (SerializationException) { Log.Write("DLNA worker returned an invalid event"); }
            };
            child.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e) { if (e.Data != null) Log.Write("DLNA: " + e.Data); };
            child.Exited += delegate { ready.TrySetException(new InvalidOperationException("视频投屏进程已退出，请检查日志。")); };
            try
            {
                child.Start(); process = child; owned = new OwnedProcess(child);
                child.BeginOutputReadLine(); child.BeginErrorReadLine();
                if (!ready.Task.Wait(20000)) throw new TimeoutException("视频投屏启动超时，请检查网络和日志。");
                ready.Task.GetAwaiter().GetResult();
                if (!Running) throw new InvalidOperationException("视频投屏进程已退出。");
            }
            catch (Exception ex)
            {
                if (owned != null) Stop(); else { child.Dispose(); process = null; }
                var aggregate = ex as AggregateException;
                if (aggregate != null) throw aggregate.GetBaseException();
                throw;
            }
        }
        internal bool Running { get { return owned != null && owned.Running; } }
        internal string Status { get { return Running ? status : "视频投屏未运行"; } }
        internal void Stop()
        {
            try
            {
                if (process != null && !process.HasExited)
                {
                    process.StandardInput.WriteLine("stop"); process.StandardInput.Flush();
                    process.WaitForExit(5000);
                }
            }
            catch (IOException) { }
            catch (InvalidOperationException) { }
            finally { if (owned != null) owned.Dispose(); owned = null; process = null; status = "视频投屏已停止"; }
        }
        public void Dispose() { Stop(); }
    }
}
