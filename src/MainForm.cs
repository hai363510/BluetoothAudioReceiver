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
        private readonly Casting.CastingPanel casting;
        private AudioDiagnostics diagnostics;
        private readonly NotifyIcon tray;
        private readonly ComboBox deviceList = new ComboBox();
        private readonly Label status = new Label();
        private readonly AudioLevelControl audioLevel = new AudioLevelControl();
        private readonly Button connect;
        private readonly Button disconnect;
        private readonly ToolStripMenuItem trayDisconnect;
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
            Text = "蓝牙音频与投屏接收器";
            Font = new Font("Microsoft YaHei UI", 10F);
            BackColor = Color.White;
            ForeColor = Color.Black;
            ClientSize = new Size(400, 350);
            MinimumSize = new Size(416, 389);
            StartPosition = FormStartPosition.CenterScreen;
            Icon = SystemIcons.Application;
            AutoScaleMode = AutoScaleMode.Dpi;

            var layout = CompactView.Layout();
            var tabs = new TabControl { Dock = DockStyle.Fill };
            var bluetoothPage = new TabPage("蓝牙音频") { BackColor = Color.White };
            bluetoothPage.Controls.Add(layout);
            tabs.TabPages.Add(bluetoothPage);
            casting = new Casting.CastingPanel(settings);
            casting.AddPagesTo(tabs);
            Controls.Add(tabs);
            status.Text = "正在启动…";
            status.Dock = DockStyle.Fill;
            status.TextAlign = ContentAlignment.MiddleCenter;
            status.BackColor = Color.White;
            status.AutoEllipsis = true;
            CompactView.Row(layout, status, 48);
            CompactView.Row(layout, null, 8);
            deviceList.DropDownStyle = ComboBoxStyle.DropDownList;
            deviceList.DisplayMember = "Name";
            deviceList.Width = 220;
            deviceList.FlatStyle = FlatStyle.Flat;
            deviceList.DrawMode = DrawMode.OwnerDrawFixed;
            deviceList.ItemHeight = 40;
            deviceList.Font = new Font(Font, FontStyle.Bold);
            deviceList.BackColor = CompactView.TileColor;
            deviceList.AccessibleName = "已配对的手机 / 音频源";
            deviceList.DrawItem += delegate(object sender, DrawItemEventArgs e)
            {
                bool tile = (e.State & DrawItemState.ComboBoxEdit) != 0;
                using (var brush = new SolidBrush(tile || (e.State & DrawItemState.Selected) != 0 ? CompactView.TileColor : Color.White))
                    e.Graphics.FillRectangle(brush, e.Bounds);
                string text = e.Index >= 0 ? "♫  " + deviceList.Items[e.Index] : "选择手机";
                TextRenderer.DrawText(e.Graphics, text, deviceList.Font, e.Bounds, Color.Black,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            };
            CompactView.Row(layout, deviceList, 50);
            CompactView.Row(layout, null, 20);
            connect = CompactView.Button("连接", async delegate
            {
                var selected = deviceList.SelectedItem as DeviceChoice;
                if (selected == null) { MessageBox.Show(this, "请先在 Windows 蓝牙设置中配对手机，列表会自动更新。", Text); return; }
                await receiver.ConnectAsync(selected.Id, selected.Name);
            });
            disconnect = CompactView.Button("断开", delegate { receiver.Disconnect(); });
            disconnect.Enabled = false;
            CompactView.Row(layout, connect, 40);
            CompactView.Row(layout, disconnect, 40);
            audioLevel.Size = new Size(220, 60);
            audioLevel.Visible = false;
            CompactView.Row(layout, audioLevel, 68);
            startup.CheckOnClick = true;
            startup.Checked = Settings.StartsWithWindows();

            tray = new NotifyIcon { Icon = Icon, Text = Text, Visible = true };
            var menu = new ContextMenuStrip();
            menu.Items.Add("显示主窗口", null, delegate { ShowWindow(); });
            trayDisconnect = new ToolStripMenuItem("断开", null, delegate { receiver.Disconnect(); }) { Enabled = false };
            menu.Items.Add(trayDisconnect);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(startup);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("退出", null, delegate { exiting = true; Close(); });
            tray.ContextMenuStrip = menu;
            tray.DoubleClick += delegate { ShowWindow(); };
            receiver = new Receiver(this, settings);
            receiver.DevicesChanged += DevicesChanged;
            receiver.StatusChanged += delegate(string text, ConnectionState state)
            {
                bool connected = state == ConnectionState.Connected;
                bool disconnected = state == ConnectionState.Disconnected;
                status.Text = text;
                audioLevel.SetSource(connected ? settings.DeviceName : null);
                audioLevel.Visible = connected;
                connect.Enabled = disconnected;
                disconnect.Enabled = !disconnected;
                trayDisconnect.Enabled = !disconnected;
                deviceList.Enabled = disconnected;
                if (diagnostics != null) diagnostics.ConnectionStatus = text;
                status.BackColor = Color.White;
                tray.Text = text.Length > 63 ? text.Substring(0, 63) : text;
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
            casting.Dispose();
            if (diagnostics != null) diagnostics.Dispose();
            tray.Visible = false;
            tray.Dispose();
        }
    }
}
