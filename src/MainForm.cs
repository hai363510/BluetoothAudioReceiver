using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;
using Windows.Devices.Enumeration;

namespace BluetoothAudioReceiver
{
    internal sealed class MainForm : Form
    {
        private readonly Settings settings;
        private readonly Receiver receiver;
        private AudioDiagnostics diagnostics;
        private readonly NotifyIcon tray;
        private readonly ComboBox deviceList = new ComboBox();
        private readonly Label status = new Label();
        private readonly Label remembered = new Label();
        private readonly CheckBox automatic = new CheckBox();
        private readonly ToolStripMenuItem startup = new ToolStripMenuItem("登录 Windows 后自动在托盘启动");
        private readonly EventWaitHandle showSignal;
        private readonly RegisteredWaitHandle signalRegistration;
        private readonly bool startInTray;
        private bool exiting;
        private bool initializing = true;

        internal MainForm(bool startInTray)
        {
            this.startInTray = startInTray;
            settings = Settings.Load();
            Text = "蓝牙音频接收器";
            Font = new Font("Microsoft YaHei UI", 10F);
            BackColor = Color.FromArgb(246, 248, 252);
            ForeColor = Color.FromArgb(32, 43, 62);
            ClientSize = new Size(560, 310);
            MinimumSize = new Size(550, 349);
            StartPosition = FormStartPosition.CenterScreen;
            Icon = SystemIcons.Application;
            AutoScaleMode = AutoScaleMode.Dpi;

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(24), ColumnCount = 1, RowCount = 7 };
            foreach (int height in new[] { 40, 40, 30, 42, 46, 32, 30 })
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            Controls.Add(layout);
            var title = new Label { Text = "让电脑接住手机的声音", Font = new Font(Font.FontFamily, 17F, FontStyle.Bold), Dock = DockStyle.Fill };
            layout.Controls.Add(title, 0, 0);
            status.Text = "正在启动…";
            status.Dock = DockStyle.Fill;
            status.TextAlign = ContentAlignment.MiddleLeft;
            status.BackColor = Color.FromArgb(230, 238, 253);
            status.Padding = new Padding(10, 0, 0, 0);
            layout.Controls.Add(status, 0, 1);
            layout.Controls.Add(new Label { Text = "已配对的手机 / 音频源", Dock = DockStyle.Fill, TextAlign = ContentAlignment.BottomLeft }, 0, 2);
            deviceList.DropDownStyle = ComboBoxStyle.DropDownList;
            deviceList.DisplayMember = "Name";
            deviceList.Dock = DockStyle.Fill;
            deviceList.Margin = new Padding(0, 6, 0, 0);
            layout.Controls.Add(deviceList, 0, 3);
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
            buttons.Controls.Add(Button("连接并记住", delegate
            {
                var selected = deviceList.SelectedItem as DeviceChoice;
                if (selected == null) { MessageBox.Show(this, "请先在 Windows 蓝牙设置中配对 iPhone，然后刷新列表。", Text); return; }
                receiver.SelectAndConnect(selected.Id, selected.Name);
                UpdateRemembered();
            }, true));
            buttons.Controls.Add(Button("暂停并断开", delegate { Pause(); }, false));
            buttons.Controls.Add(Button("刷新", delegate { receiver.Refresh(); }, false));
            buttons.Controls.Add(Button("重新连接", delegate { receiver.Reconnect(); }, false));
            layout.Controls.Add(buttons, 0, 4);
            automatic.Text = "自动连接并在断线后重试";
            automatic.Checked = settings.AutoConnect;
            automatic.Dock = DockStyle.Fill;
            layout.Controls.Add(automatic, 0, 5);
            startup.CheckOnClick = true;
            startup.Checked = Settings.StartsWithWindows();
            remembered.Dock = DockStyle.Fill;
            remembered.ForeColor = Color.FromArgb(99, 111, 130);
            remembered.AutoEllipsis = true;
            layout.Controls.Add(remembered, 0, 6);
            UpdateRemembered();

            tray = new NotifyIcon { Icon = Icon, Text = Text, Visible = true };
            var menu = new ContextMenuStrip();
            menu.Items.Add("显示主窗口", null, delegate { ShowWindow(); });
            menu.Items.Add("恢复自动连接", null, delegate { automatic.Checked = true; });
            menu.Items.Add("暂停并断开", null, delegate { Pause(); });
            menu.Items.Add("重新连接", null, delegate { receiver.Reconnect(); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(startup);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("退出", null, delegate { exiting = true; Close(); });
            tray.ContextMenuStrip = menu;
            tray.DoubleClick += delegate { ShowWindow(); };
            receiver = new Receiver(this, settings);
            receiver.DevicesChanged += DevicesChanged;
            receiver.StatusChanged += delegate(string text, bool connected)
            {
                status.Text = text;
                if (diagnostics != null) diagnostics.ConnectionStatus = text;
                status.BackColor = connected ? Color.FromArgb(221, 244, 233) : Color.FromArgb(230, 238, 253);
                tray.Text = text.Length > 63 ? text.Substring(0, 63) : text;
            };
            automatic.CheckedChanged += delegate
            {
                if (initializing) return;
                settings.AutoConnect = automatic.Checked;
                settings.Save();
                receiver.AutoChanged();
            };
            startup.CheckedChanged += delegate
            {
                if (initializing) return;
                try
                {
                    Settings.SetStartup(startup.Checked);
                    Log.Write("开机启动=" + startup.Checked);
                }
                catch (Exception ex)
                {
                    initializing = true;
                    startup.Checked = Settings.StartsWithWindows();
                    initializing = false;
                    MessageBox.Show(this, "设置开机启动失败：" + ex.Message, Text);
                    Log.Write(ex.ToString());
                }
            };
            showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\BluetoothAudioReceiver.Show.v1");
            signalRegistration = ThreadPool.RegisterWaitForSingleObject(showSignal, delegate
            {
                if (!IsDisposed && IsHandleCreated)
                {
                    try { BeginInvoke(new Action(ShowWindow)); } catch (InvalidOperationException) { }
                }
            }, null, Timeout.Infinite, false);
            initializing = false;
            Shown += delegate
            {
                Log.Write("应用启动；版本=" + Application.ProductVersion + "；OS=" + Environment.OSVersion + "；CLR=" + Environment.Version + "；程序=" + Application.ExecutablePath + "；日志目录=" + Log.Folder);
                diagnostics = new AudioDiagnostics();
                receiver.Start();
                if (this.startInTray) Hide();
            };
            Resize += delegate { if (WindowState == FormWindowState.Minimized) HideToTray(); };
            FormClosing += OnClosing;
            Microsoft.Win32.SystemEvents.PowerModeChanged += PowerChanged;
            Microsoft.Win32.SystemEvents.SessionEnding += SessionEnding;
        }

        private Button Button(string text, Action action, bool primary)
        {
            var button = new Button { Text = text, AutoSize = true, Height = 34, Padding = new Padding(8, 2, 8, 2), Margin = new Padding(0, 4, 8, 0), FlatStyle = FlatStyle.Flat };
            button.FlatAppearance.BorderSize = 0;
            button.BackColor = primary ? Color.FromArgb(41, 100, 217) : Color.FromArgb(232, 236, 243);
            button.ForeColor = primary ? Color.White : ForeColor;
            button.Click += delegate { action(); };
            return button;
        }
        private void DevicesChanged(ICollection<DeviceInformation> devices)
        {
            var selected = deviceList.SelectedItem as DeviceChoice;
            string selectedId = selected == null ? settings.DeviceId : selected.Id;
            deviceList.BeginUpdate();
            deviceList.Items.Clear();
            foreach (var device in devices)
            {
                int index = deviceList.Items.Add(new DeviceChoice(device));
                if (device.Id == selectedId) deviceList.SelectedIndex = index;
            }
            if (deviceList.SelectedIndex < 0 && deviceList.Items.Count > 0) deviceList.SelectedIndex = 0;
            deviceList.EndUpdate();
        }
        // WinRT properties are not exposed as WinForms PropertyDescriptors.
        private sealed class DeviceChoice
        {
            public string Id { get; private set; }
            public string Name { get; private set; }
            internal DeviceChoice(DeviceInformation device) { Id = device.Id; Name = device.Name; }
            public override string ToString() { return Name; }
        }
        private void UpdateRemembered()
        {
            remembered.Text = "记住的手机：" + (string.IsNullOrEmpty(settings.DeviceName) ? "尚未选择" : settings.DeviceName);
        }
        private void Pause()
        {
            automatic.Checked = false;
            receiver.Pause();
        }
        private void HideToTray()
        {
            Hide();
            Log.Write("窗口已隐藏到托盘，继续后台运行");
        }
        private void ShowWindow()
        {
            if (exiting || IsDisposed) return;
            Show();
            WindowState = FormWindowState.Normal;
            Activate();
        }
        private void PowerChanged(object sender, Microsoft.Win32.PowerModeChangedEventArgs e)
        {
            Log.Write("系统电源事件：" + e.Mode);
            if (e.Mode == Microsoft.Win32.PowerModes.Resume && IsHandleCreated && !exiting)
                BeginInvoke(new Action(delegate { if (!exiting) receiver.Refresh(); }));
        }
        private void SessionEnding(object sender, Microsoft.Win32.SessionEndingEventArgs e)
        {
            exiting = true;
            Log.Write("系统会话结束：" + e.Reason);
        }
        private void OnClosing(object sender, FormClosingEventArgs e)
        {
            if (!exiting && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                HideToTray();
                return;
            }
            exiting = true;
            Microsoft.Win32.SystemEvents.PowerModeChanged -= PowerChanged;
            Microsoft.Win32.SystemEvents.SessionEnding -= SessionEnding;
            signalRegistration.Unregister(null);
            showSignal.Dispose();
            receiver.Dispose();
            if (diagnostics != null) diagnostics.Dispose();
            tray.Visible = false;
            tray.Dispose();
        }
    }
}
