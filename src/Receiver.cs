using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Windows.Devices.Enumeration;
using Windows.Media.Audio;

namespace BluetoothAudioReceiver
{
    internal enum ConnectionState { Disconnected, Connecting, Connected }

    internal sealed class Receiver : IDisposable
    {
        private readonly Control dispatcher;
        private readonly Settings settings;
        private readonly System.Windows.Forms.Timer timer;
        private DeviceWatcher watcher;
        private AudioPlaybackConnection connection;
        private CancellationTokenSource attemptCancellation;
        private readonly Dictionary<string, DeviceInformation> devices = new Dictionary<string, DeviceInformation>();
        private bool disposed;
        internal event Action<ICollection<DeviceInformation>> DevicesChanged;
        internal event Action<string, ConnectionState> StatusChanged;
        internal event Action<string> Message;

        internal Receiver(Control dispatcher, Settings settings)
        {
            this.dispatcher = dispatcher;
            this.settings = settings;
            timer = new System.Windows.Forms.Timer { Interval = 1000 };
            timer.Tick += delegate { if (!disposed && watcher == null) StartWatcher(); };
        }

        internal void Start()
        {
            Log.Write("启动接收器；记住的手机=" + settings.DeviceName);
            StartWatcher();
            timer.Start();
            SetStatus(string.IsNullOrEmpty(settings.DeviceId) ? "请选择手机，然后点击连接" : "等待连接 " + settings.DeviceName, ConnectionState.Disconnected);
        }

        private void Post(Action action)
        {
            if (disposed || dispatcher.IsDisposed || !dispatcher.IsHandleCreated) return;
            try { dispatcher.BeginInvoke(new Action(delegate { if (!disposed) action(); })); }
            catch (InvalidOperationException) { }
        }

        private void StartWatcher()
        {
            if (disposed || watcher != null) return;
            try
            {
                var current = DeviceInformation.CreateWatcher(AudioPlaybackConnection.GetDeviceSelector());
                watcher = current;
                current.Added += delegate(DeviceWatcher sender, DeviceInformation device)
                {
                    Post(delegate
                    {
                        if (watcher != current) return;
                        devices[device.Id] = device;
                        Write("发现设备：" + device.Name);
                        PublishDevices();
                    });
                };
                current.Updated += delegate(DeviceWatcher sender, DeviceInformationUpdate update)
                {
                    Post(delegate
                    {
                        if (watcher != current) return;
                        DeviceInformation device;
                        if (devices.TryGetValue(update.Id, out device))
                        {
                            device.Update(update);
                            PublishDevices();
                        }
                    });
                };
                current.Removed += delegate(DeviceWatcher sender, DeviceInformationUpdate update)
                {
                    Post(delegate
                    {
                        if (watcher != current) return;
                        DeviceInformation device;
                        if (devices.TryGetValue(update.Id, out device)) Write("设备移除：" + device.Name);
                        devices.Remove(update.Id);
                        PublishDevices();
                        if (update.Id == settings.DeviceId && (connection != null || attemptCancellation != null))
                        {
                            CancelCurrent();
                            SetStatus("手机当前不可用", ConnectionState.Disconnected);
                        }
                    });
                };
                current.Stopped += delegate
                {
                    Post(delegate
                    {
                        if (watcher != current) return;
                        watcher = null;
                        devices.Clear();
                        PublishDevices();
                        Write("设备监听已停止，将重新启动监听");
                    });
                };
                current.EnumerationCompleted += delegate { Post(delegate { if (watcher == current) Write("设备扫描完成，共 " + devices.Count + " 个音频源"); }); };
                current.Start();
                timer.Interval = 1000;
                Write("开始监听蓝牙音频源");
            }
            catch (Exception ex)
            {
                watcher = null;
                // Stop repeated API failures from flooding the log every second.
                timer.Interval = 10000;
                WriteError("无法监听蓝牙设备", ex);
                if (connection == null && attemptCancellation == null)
                    SetStatus("无法扫描设备，请检查蓝牙和系统支持", ConnectionState.Disconnected);
            }
        }

        internal void Refresh()
        {
            Write("手动刷新设备列表");
            StopWatcher();
            devices.Clear();
            PublishDevices();
            StartWatcher();
        }

        private void StopWatcher()
        {
            var old = watcher;
            watcher = null;
            if (old == null) return;
            try
            {
                if (old.Status == DeviceWatcherStatus.Started || old.Status == DeviceWatcherStatus.EnumerationCompleted) old.Stop();
            }
            catch (Exception ex) { WriteError("停止设备监听失败", ex); }
        }

        private void PublishDevices()
        {
            if (DevicesChanged != null) DevicesChanged(new List<DeviceInformation>(devices.Values));
        }

        internal async Task ConnectAsync(string id, string name)
        {
            if (disposed || connection != null || attemptCancellation != null) return;
            var cancellation = new CancellationTokenSource();
            attemptCancellation = cancellation;
            AudioPlaybackConnection local = null;
            var elapsed = Stopwatch.StartNew();
            string stage = "保存目标手机";
            try
            {
                SetStatus("正在连接 " + name + "…", ConnectionState.Connecting);
                settings.DeviceId = id;
                settings.DeviceName = name;
                settings.Save();
                Write("发起连接：" + name + "；设备ID=" + id);
                stage = "创建设备连接";
                local = AudioPlaybackConnection.TryCreateFromId(id);
                if (local == null) throw new InvalidOperationException("设备暂不可用或不支持蓝牙音频接收");
                connection = local;
                local.StateChanged += ConnectionStateChanged;
                stage = "StartAsync";
                Write("阶段 1：启用音频接收 StartAsync");
                await WithTimeout(local.StartAsync().AsTask(cancellation.Token), cancellation);
                if (attemptCancellation != cancellation) return;
                Write("阶段 1 完成；阶段 2：打开音频连接 OpenAsync");
                stage = "OpenAsync";
                var result = await WithTimeout(local.OpenAsync().AsTask(cancellation.Token), cancellation);
                if (attemptCancellation != cancellation) return;
                Write("OpenAsync 返回=" + result.Status + "；连接状态=" + local.State + "；总耗时=" + elapsed.ElapsedMilliseconds + "ms");
                if (result.Status != AudioPlaybackConnectionOpenResultStatus.Success)
                {
                    string detail = "连接结果=" + result.Status;
                    if (result.ExtendedError != null) detail += "；HRESULT=0x" + result.ExtendedError.HResult.ToString("X8") + "；" + result.ExtendedError.Message;
                    throw new InvalidOperationException(detail);
                }
                if (local.State == AudioPlaybackConnectionState.Opened)
                    ReportConnected();
                else
                    SetStatus("等待音频通路就绪…", ConnectionState.Connecting);
            }
            catch (Exception ex)
            {
                if (attemptCancellation != cancellation) return;
                DropConnection();
                WriteError("连接失败；阶段=" + stage + "；总耗时=" + elapsed.ElapsedMilliseconds + "ms", ex);
                SetStatus("连接未成功", ConnectionState.Disconnected);
            }
            finally
            {
                if (attemptCancellation == cancellation) attemptCancellation = null;
                cancellation.Dispose();
            }
        }

        internal void Disconnect()
        {
            CancelCurrent();
            SetStatus("已断开连接", ConnectionState.Disconnected);
            Write("用户断开连接");
        }

        // A driver must not be able to leave the retry loop permanently waiting.
        private static async Task WithTimeout(Task task, CancellationTokenSource cancellation)
        {
            if (await Task.WhenAny(task, Task.Delay(25000)) != task)
            {
                cancellation.Cancel();
                Observe(task);
                throw new TimeoutException("蓝牙操作超过 25 秒");
            }
            await task;
        }
        private static async Task<T> WithTimeout<T>(Task<T> task, CancellationTokenSource cancellation)
        {
            await WithTimeout((Task)task, cancellation);
            return await task;
        }
        private static void Observe(Task task)
        {
            task.ContinueWith(delegate(Task failed) { Log.Write("延迟完成的蓝牙操作：" + failed.Exception); }, TaskContinuationOptions.OnlyOnFaulted);
        }

        private void ConnectionStateChanged(AudioPlaybackConnection sender, object args)
        {
            Post(delegate
            {
                if (sender != connection || attemptCancellation != null) return;
                var state = sender.State;
                Write("连接状态变化：" + state);
                if (state == AudioPlaybackConnectionState.Opened)
                    ReportConnected();
                else
                {
                    DropConnection();
                    SetStatus("连接已断开", ConnectionState.Disconnected);
                }
            });
        }

        private void ReportConnected()
        {
            SetStatus("已连接 · " + settings.DeviceName, ConnectionState.Connected);
            Write("连接成功：" + settings.DeviceName);
        }

        private void CancelCurrent()
        {
            var cancellation = attemptCancellation;
            attemptCancellation = null;
            if (cancellation != null) cancellation.Cancel();
            DropConnection();
        }

        private void DropConnection()
        {
            var old = connection;
            connection = null;
            if (old == null) return;
            try
            {
                old.StateChanged -= ConnectionStateChanged;
                old.Dispose();
                Write("音频连接已释放");
            }
            catch (Exception ex) { WriteError("释放连接失败", ex); }
        }

        private void SetStatus(string text, ConnectionState state)
        {
            if (StatusChanged != null) StatusChanged(text, state);
        }

        private void Write(string text)
        {
            Log.Write(text);
            if (Message != null) Message(text);
        }
        private void WriteError(string text, Exception ex)
        {
            Write(text + "：" + ex.Message + "；HRESULT=0x" + ex.HResult.ToString("X8"));
            Log.Write(ex.ToString());
        }
        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            timer.Stop();
            timer.Dispose();
            StopWatcher();
            CancelCurrent();
            Write("接收器已退出");
        }
    }
}
