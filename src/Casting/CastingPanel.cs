using System;
using System.Diagnostics;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace BluetoothAudioReceiver.Casting
{
    internal sealed class CastingPanel : TabControl
    {
        private readonly Settings settings;
        private readonly AirPlayReceiver airplay = new AirPlayReceiver();
        private MiracastReceiver miracast;
        private readonly TextBox path = new TextBox { Dock = DockStyle.Fill };
        private readonly TextBox name = new TextBox { Dock = DockStyle.Fill };
        private readonly NumericUpDown port = new NumericUpDown { Minimum = 1024, Maximum = 65533, Width = 100 };
        private readonly CheckBox fullscreen = new CheckBox { Text = "全屏显示", AutoSize = true };
        private readonly CheckBox background = new CheckBox { Text = "空闲时隐藏接收窗口，连接时显示", AutoSize = true };
        private readonly Label airStatus = Status();
        private readonly Label mirrorStatus = Status();
        private readonly Timer timer = new Timer { Interval = 500 };
        private Button airStart, airStop, mirrorStart, mirrorStop;
        private bool busy, closing;

        internal CastingPanel(Settings settings)
        {
            this.settings = settings;
            Dock = DockStyle.Fill;
            path.Text = settings.AirPlayPath ?? "";
            name.Text = string.IsNullOrWhiteSpace(settings.AirPlayName) ? "MyPC-AirPlay" : settings.AirPlayName;
            port.Value = settings.AirPlayPort >= 1024 && settings.AirPlayPort <= 65533 ? settings.AirPlayPort : 35000;
            fullscreen.Checked = settings.AirPlayFullscreen;
            background.Checked = settings.MiracastBackground;
            var air = Page("苹果投屏 · AirPlay");
            Add(air, new Label { Text = "iPhone / iPad / Mac：连接同一局域网，在控制中心选择“屏幕镜像”。", AutoSize = true });
            Add(air, new Label { Text = "UxPlay 程序路径（留空使用随程序部署的运行库）", AutoSize = true });
            var picker = new TableLayoutPanel { Dock = DockStyle.Top, Height = 36, ColumnCount = 2 };
            picker.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            picker.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 80));
            picker.Controls.Add(path, 0, 0);
            picker.Controls.Add(MakeButton("选择…", delegate
            {
                using (var dialog = new OpenFileDialog { Filter = "UxPlay|uxplay.exe", CheckFileExists = true })
                    if (dialog.ShowDialog(this) == DialogResult.OK) path.Text = dialog.FileName;
            }), 1, 0);
            Add(air, picker);
            Add(air, new Label { Text = "苹果设备列表中的名称", AutoSize = true });
            Add(air, name);
            var options = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 38, WrapContents = false };
            options.Controls.Add(new Label { Text = "起始端口", AutoSize = true, Padding = new Padding(0, 5, 0, 0) });
            options.Controls.Add(port); options.Controls.Add(fullscreen); Add(air, options);
            var airButtons = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 42 };
            airStart = MakeButton("启动", async delegate { await Execute(airStatus, delegate { var o = SaveAirPlay(); airplay.Start(o); return "AirPlay 进程已启动；请在苹果设备中连接并验证画面和声音。"; }); });
            airStop = MakeButton("停止", async delegate { await Execute(airStatus, delegate { airplay.Stop(); return "AirPlay 已停止"; }); });
            airButtons.Controls.Add(airStart); airButtons.Controls.Add(airStop);
            airButtons.Controls.Add(MakeButton("检查依赖", async delegate { await Execute(airStatus, delegate { return airplay.Check(SaveAirPlay()); }); }));
            Add(air, airButtons); Add(air, airStatus);
            Add(air, new Label { Text = "依赖 UxPlay + GStreamer；首次请配置运行库。应用不自动更改防火墙。\r\n启动或检查通过不代表手机已连接。不支持 AirDrop、DRM 内容或 AirPlay 2 多房间音频。", AutoSize = true });

            var mirror = Page("无线投屏 · Miracast");
            Add(mirror, new Label { Text = "Windows 发送端按 Win+K；Android 使用支持 Miracast 的无线投屏入口。\r\n需要无线显示可选组件、Wi-Fi Direct 网卡和驱动；设备名称由 Windows 决定。", AutoSize = true });
            Add(mirror, background);
            var mirrorButtons = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 42 };
            mirrorStart = MakeButton("启动", async delegate { await Execute(mirrorStatus, delegate { Mirror().Start(); return Mirror().Check(); }); });
            mirrorStop = MakeButton("停止", async delegate { await Execute(mirrorStatus, delegate { if (miracast != null) miracast.Stop(); return "Miracast 已停止"; }); });
            mirrorButtons.Controls.Add(mirrorStart); mirrorButtons.Controls.Add(mirrorStop);
            mirrorButtons.Controls.Add(MakeButton("检查支持", async delegate { await Execute(mirrorStatus, delegate { return Mirror().Check(); }); }));
            mirrorButtons.Controls.Add(MakeButton("投影设置", delegate { OpenSettings("ms-settings:project"); }));
            mirrorButtons.Controls.Add(MakeButton("安装组件", delegate { OpenSettings("ms-settings:optionalfeatures"); }));
            Add(mirror, mirrorButtons); Add(mirror, mirrorStatus);
            Add(mirror, new Label { Text = "连接确认和 PIN 按 Windows 设置执行。请保持 Wi-Fi 开启和桌面用户登录。\r\n只支持 Google Cast 的设备无法使用 Miracast；苹果设备请使用 AirPlay 页面。\r\n如原 ServerManager 已运行接收服务，请先在原管理页面停止，再从本程序启动。", AutoSize = true });
            background.CheckedChanged += delegate { settings.MiracastBackground = background.Checked; settings.Save(); };
            timer.Tick += delegate
            {
                if (busy || closing) return;
                try
                {
                    if (miracast != null && miracast.Running) mirrorStatus.Text = miracast.Poll(background.Checked);
                    else if (mirrorStop.Enabled) mirrorStatus.Text = "Miracast 进程已退出，请检查后重新启动。";
                    if (!airplay.Running && airStop.Enabled) airStatus.Text = "AirPlay 进程已退出，请查看日志后重新启动。";
                }
                catch (Exception ex) { mirrorStatus.Text = ex.Message; }
                UpdateButtons();
            };
            UpdateButtons(); timer.Start();
        }
        private AirPlayOptions SaveAirPlay()
        {
            // Capture and persist UI values before entering a worker thread.
            return new AirPlayOptions { Executable = settings.AirPlayPath, Name = settings.AirPlayName, Port = settings.AirPlayPort, Fullscreen = settings.AirPlayFullscreen };
        }
        private MiracastReceiver Mirror() { return miracast ?? (miracast = new MiracastReceiver()); }
        private async Task Execute(Label status, Func<string> action)
        {
            if (busy || closing) return;
            settings.AirPlayPath = path.Text.Trim(); settings.AirPlayName = name.Text.Trim();
            settings.AirPlayPort = (int)port.Value; settings.AirPlayFullscreen = fullscreen.Checked;
            busy = true; Enabled = false; status.Text = "正在处理…";
            try
            {
                settings.Save();
                string result = await Task.Run(action);
                if (!closing) status.Text = result;
            }
            catch (Exception ex) { Log.Write("投屏操作失败：" + ex); if (!closing) status.Text = ex.Message; }
            finally
            {
                busy = false;
                if (closing) { airplay.Dispose(); if (miracast != null) miracast.Dispose(); }
                else { Enabled = true; UpdateButtons(); }
            }
        }
        private void UpdateButtons()
        {
            airStart.Enabled = !airplay.Running; airStop.Enabled = airplay.Running;
            mirrorStart.Enabled = miracast == null || !miracast.Running;
            mirrorStop.Enabled = !mirrorStart.Enabled;
            path.Enabled = name.Enabled = port.Enabled = fullscreen.Enabled = !airplay.Running;
        }
        private void OpenSettings(string uri)
        {
            try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "Windows 设置"); }
        }
        private TableLayoutPanel Page(string title)
        {
            var page = new TabPage(title) { BackColor = Color.White, Padding = new Padding(16), AutoScroll = true };
            var layout = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); page.Controls.Add(layout); TabPages.Add(page); return layout;
        }
        private static void Add(TableLayoutPanel panel, Control control)
        {
            control.Margin = new Padding(0, 0, 0, 10);
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize)); panel.Controls.Add(control, 0, panel.RowCount++);
        }
        private static Label Status() { return new Label { Text = "未启动", AutoSize = true, MaximumSize = new Size(620, 0), ForeColor = Color.FromArgb(36, 75, 130) }; }
        private static Button MakeButton(string text, Action action)
        { var button = new Button { Text = text, AutoSize = true, Margin = new Padding(0, 0, 8, 0) }; button.Click += delegate { action(); }; return button; }
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                closing = true; timer.Stop(); timer.Dispose();
                if (!busy) { airplay.Dispose(); if (miracast != null) miracast.Dispose(); }
            }
            base.Dispose(disposing);
        }
    }
}
