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
    internal sealed class Receiver : IDisposable
    {
        private readonly Control dispatcher;
        private readonly Settings settings;
        private readonly System.Windows.Forms.Timer timer;
        private DeviceWatcher watcher;
        private AudioPlaybackConnection connection;
        private CancellationTokenSource attemptCancellation;
        private readonly StartupReconnectPolicy startupReconnect = new StartupReconnectPolicy();
        private readonly Dictionary<string, DeviceInformation> devices = new Dictionary<string, DeviceInformation>();
        private bool busy, disposed, manualPending;
        private int generation, failures;
        private DateTime retryAt = DateTime.MinValue;
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private long reconnectNotBefore;
        internal event Action<ICollection<DeviceInformation>> DevicesChanged;
        internal event Action<string, bool> StatusChanged;
        internal event Action<string> Message;

        internal Receiver(Control dispatcher, Settings settings)
        {
            this.dispatcher = dispatcher;
            this.settings = settings;
            timer = new System.Windows.Forms.Timer { Interval = 1000 };
            timer.Tick += async delegate
            {
                if (disposed) return;
                if (watcher == null) StartWatcher();
                if (!busy && DateTime.UtcNow >= retryAt && (settings.AutoConnect || manualPending))
                    await ConnectAsync();
            };
        }

        internal void Start()
        {
            Log.Write("启动接收器；自动连接=" + settings.AutoConnect + "；目标=" + settings.DeviceName);
            StartWatcher();
            timer.Start();
            SetStatus(string.IsNullOrEmpty(settings.DeviceId) ? "请选择手机，然后点击连接" : "等待连接 " + settings.DeviceName, false);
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
                        if (device.Id == settings.DeviceId) retryAt = DateTime.MinValue;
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
                        if (update.Id == settings.DeviceId)
                        {
                            startupReconnect.Reset();
                            CancelCurrent();
                            ScheduleRetry("手机当前不可用");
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
                SetStatus("无法扫描设备，请检查蓝牙和系统支持", false);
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

        internal void SelectAndConnect(string id, string name)
        {
            if (id == settings.DeviceId && connection != null && connection.State == AudioPlaybackConnectionState.Opened)
            {
                settings.DeviceName = name;
                settings.Save();
                SetStatus("已连接 · " + name, true);
                Write("保持现有连接：" + name + "；忽略重复连接请求，未断开音频通路");
                return;
            }
            if (id == settings.DeviceId && busy)
            {
                Write("忽略重复连接请求：当前已在连接 " + name);
                return;
            }
            CancelCurrent();
            startupReconnect.Reset();
            settings.DeviceId = id;
            settings.DeviceName = name;
            settings.Save();
            failures = 0;
            manualPending = true;
            retryAt = DateTime.MinValue;
            Write("已记住目标手机：" + name + "；设备ID=" + id);
            SetStatus("准备连接 " + name, false);
        }

        internal void AutoChanged()
        {
            Write("自动连接=" + settings.AutoConnect);
            failures = 0;
            retryAt = DateTime.MinValue;
            if (settings.AutoConnect && connection == null) SetStatus("等待自动连接 " + settings.DeviceName, false);
        }

        internal void Reconnect()
        {
            if (string.IsNullOrEmpty(settings.DeviceId))
            {
                SetStatus("请先选择手机并连接一次", false);
                return;
            }
            Write("请求重新建立音频连接：" + settings.DeviceName + "；保留自动连接=" + settings.AutoConnect);
            CancelCurrent();
            startupReconnect.Reset();
            failures = 0;
            manualPending = true;
            retryAt = DateTime.MinValue;
            SetStatus("正在释放旧音频通路，稍后自动连接", false);
        }

        internal void Pause()
        {
            manualPending = false;
            CancelCurrent();
            SetStatus("已断开连接", false);
            Write("用户暂停并断开连接");
        }

        private async Task ConnectAsync()
        {
            if (string.IsNullOrEmpty(settings.DeviceId)) return;
            if (connection != null && connection.State == AudioPlaybackConnectionState.Opened) return;
            busy = true;
            manualPending = false;
            int version = generation;
            AudioPlaybackConnection local = null;
            var cancellation = new CancellationTokenSource();
            attemptCancellation = cancellation;
            var elapsed = Stopwatch.StartNew();
            string stage = "创建设备连接";
            try
            {
                SetStatus("正在连接 " + settings.DeviceName + "…", false);
                Write("发起连接：" + settings.DeviceName + "；连续失败次数=" + failures);
                DropConnection();
                stage = "等待旧音频通路释放";
                long remaining = reconnectNotBefore - clock.ElapsedMilliseconds;
                if (remaining > 0)
                {
                    int wait = (int)Math.Min(2000, remaining);
                    Write("等待旧音频通路释放：" + wait + "ms");
                    await Task.Delay(wait, cancellation.Token);
                    if (disposed || version != generation) return;
                }
                stage = "创建设备连接";
                local = AudioPlaybackConnection.TryCreateFromId(settings.DeviceId);
                if (local == null) throw new InvalidOperationException("设备暂不可用或不支持蓝牙音频接收");
                connection = local;
                local.StateChanged += ConnectionStateChanged;
                stage = "StartAsync";
                Write("阶段 1：启用音频接收 StartAsync");
                await WithTimeout(local.StartAsync().AsTask(cancellation.Token), cancellation);
                if (disposed || version != generation) return;
                Write("阶段 1 完成；阶段 2：打开音频连接 OpenAsync");
                stage = "OpenAsync";
                var result = await WithTimeout(local.OpenAsync().AsTask(cancellation.Token), cancellation);
                if (disposed || version != generation) return;
                Write("OpenAsync 返回=" + result.Status + "；连接状态=" + local.State + "；总耗时=" + elapsed.ElapsedMilliseconds + "ms");
                if (result.Status != AudioPlaybackConnectionOpenResultStatus.Success)
                {
                    string detail = "连接结果=" + result.Status;
                    if (result.ExtendedError != null) detail += "；HRESULT=0x" + result.ExtendedError.HResult.ToString("X8") + "；" + result.ExtendedError.Message;
                    throw new InvalidOperationException(detail);
                }
                failures = 0;
                if (local.State == AudioPlaybackConnectionState.Opened)
                {
                    SetStatus("已连接 · " + settings.DeviceName, true);
                    Write("连接成功：" + settings.DeviceName);
                }
                else
                {
                    retryAt = DateTime.UtcNow.AddSeconds(5);
                    SetStatus("连接请求成功，等待音频通路就绪", false);
                    Write("OpenAsync 已成功但状态尚未 Opened；等待状态通知，5 秒内不重建连接");
                }
            }
            catch (Exception ex)
            {
                if (!disposed && version == generation)
                {
                    DropConnection();
                    WriteError("连接失败；阶段=" + stage + "；总耗时=" + elapsed.ElapsedMilliseconds + "ms", ex);
                    ScheduleRetry("连接未成功");
                }
            }
            finally
            {
                if (attemptCancellation == cancellation) attemptCancellation = null;
                cancellation.Dispose();
                busy = false;
                if (!disposed && version == generation && local != null && local == connection &&
                    local.State == AudioPlaybackConnectionState.Opened)
                    BeginInitialReconnect(local);
            }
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
                if (sender != connection) return;
                Write("连接状态变化：" + sender.State);
                if (sender.State == AudioPlaybackConnectionState.Opened)
                {
                    failures = 0;
                    SetStatus("已连接 · " + settings.DeviceName, true);
                    if (!busy) BeginInitialReconnect(sender);
                }
                else if (!busy)
                {
                    DropConnection();
                    startupReconnect.Reset();
                    ScheduleRetry("连接已断开");
                }
            });
        }
        private async void BeginInitialReconnect(AudioPlaybackConnection source)
        {
            if (disposed || busy || source != connection ||
                source.State != AudioPlaybackConnectionState.Opened || !startupReconnect.TryBegin()) return;
            // Mark the cycle before releasing the first connection. The second Opened notification
            // cannot trigger another cycle. Start immediately so the retry timer adds no extra second.
            DropConnection(StartupReconnectPolicy.DelayMilliseconds);
            manualPending = true;
            retryAt = DateTime.MinValue;
            SetStatus("首次连接成功，已自动断开，1 秒后重新连接…", false);
            Write("自动初始化重连 1/1：首次连接成功后立即断开，间隔 1000ms 再连接；自动连接开关保持=" + settings.AutoConnect);
            try { await ConnectAsync(); }
            catch (Exception ex) { WriteError("自动初始化重连异常", ex); }
        }

        private void ScheduleRetry(string reason)
        {
            int seconds = Math.Min(30, 5 * (1 << Math.Min(failures, 3)));
            failures++;
            retryAt = DateTime.UtcNow.AddSeconds(seconds);
            string text = settings.AutoConnect ? reason + "，" + seconds + " 秒后重试" : reason + "，自动连接已关闭";
            SetStatus(text, false);
            Write(text);
        }
        private void CancelCurrent()
        {
            generation++;
            if (attemptCancellation != null) attemptCancellation.Cancel();
            DropConnection();
        }
        private void DropConnection(int delayMilliseconds = 2000)
        {
            var old = connection;
            connection = null;
            if (old == null) return;
            old.StateChanged -= ConnectionStateChanged;
            try
            {
                old.Dispose();
                Write("旧音频连接已释放；" + delayMilliseconds + "ms 后才允许重新建立连接");
            }
            catch (Exception ex) { WriteError("释放连接失败", ex); }
            finally { reconnectNotBefore = clock.ElapsedMilliseconds + delayMilliseconds; }
        }
        private void SetStatus(string text, bool connected)
        {
            if (StatusChanged != null) StatusChanged(text, connected);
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
