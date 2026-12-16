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
        private readonly System.Collections.Generic.List<TabPage> pages = new System.Collections.Generic.List<TabPage>();
        private readonly AirPlayReceiver airplay = new AirPlayReceiver();
        private MiracastReceiver miracast;
        private readonly TextBox name = new TextBox { Width = 196, BorderStyle = BorderStyle.None, TextAlign = HorizontalAlignment.Center, BackColor = CompactView.TileColor };
        private readonly CheckBox background = new CheckBox { Text = "后台待机", AutoSize = true };
        private readonly Label airStatus = Status();
        private readonly Label mirrorStatus = Status();
        private readonly Timer timer = new Timer { Interval = 500 };
        private Button airStart, airStop, mirrorStart, mirrorStop;
        private bool busy, closing;

        internal CastingPanel(Settings settings)
        {
            this.settings = settings;
            Font = new Font("Microsoft YaHei UI", 10F);
            Dock = DockStyle.Fill;
            name.Text = string.IsNullOrWhiteSpace(settings.AirPlayName) ? "MyPC-AirPlay" : settings.AirPlayName;
            background.Checked = settings.MiracastBackground;
            var air = Page("AirPlay");
            airStatus.Text = "AirPlay · 未启动";
            CompactView.Row(air, airStatus, 48);
            CompactView.Row(air, null, 8);
            var nameTile = new Panel { Size = new Size(220, 50), BackColor = CompactView.TileColor };
            name.Font = new Font(Font, FontStyle.Bold);
            name.Location = new Point(12, 14);
            name.AccessibleName = "苹果设备列表中的名称";
            nameTile.Controls.Add(name);
            CompactView.Row(air, nameTile, 50);
            CompactView.Row(air, null, 20);
            airStart = MakeButton("启动投屏", async delegate { await Execute(airStatus, delegate { var o = SaveAirPlay(); airplay.Start(o); return "已启动，请在苹果设备中选择屏幕镜像"; }); });
            airStop = MakeButton("停止", async delegate { await Execute(airStatus, delegate { airplay.Stop(); return "AirPlay 已停止"; }); });
            CompactView.Row(air, airStart, 40);
            CompactView.Row(air, airStop, 40);
            var airLinks = CompactView.Links();
            airLinks.Controls.Add(CompactView.Link("检查", async delegate { await Execute(airStatus, delegate { return airplay.Check(SaveAirPlay()); }); }));
            CompactView.Row(air, airLinks, 36);

            var mirror = Page("Miracast");
            mirrorStatus.Text = "Miracast · 未启动";
            CompactView.Row(mirror, mirrorStatus, 48);
            CompactView.Row(mirror, null, 8);
            CompactView.Row(mirror, new Label { Text = Environment.MachineName, Size = new Size(220, 50),
                BackColor = CompactView.TileColor, TextAlign = ContentAlignment.MiddleCenter, Font = new Font(Font, FontStyle.Bold) }, 50);
            CompactView.Row(mirror, null, 20);
            mirrorStart = MakeButton("启动投屏", async delegate { await Execute(mirrorStatus, delegate { Mirror().Start(); return Mirror().Check(); }); });
            mirrorStop = MakeButton("停止", async delegate { await Execute(mirrorStatus, delegate { if (miracast != null) miracast.Stop(); return "Miracast 已停止"; }); });
            CompactView.Row(mirror, mirrorStart, 40);
            CompactView.Row(mirror, mirrorStop, 40);
            CompactView.Row(mirror, background, 30);
            var mirrorLinks = CompactView.Links();
            mirrorLinks.Controls.Add(CompactView.Link("检查", async delegate { await Execute(mirrorStatus, delegate { return Mirror().Check(); }); }));
            mirrorLinks.Controls.Add(CompactView.Link("投影设置", delegate { OpenSettings("ms-settings:project"); }));
            mirrorLinks.Controls.Add(CompactView.Link("安装组件", delegate { OpenSettings("ms-settings:optionalfeatures"); }));
            CompactView.Row(mirror, mirrorLinks, 30);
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
            return new AirPlayOptions { Name = settings.AirPlayName };
        }
        private MiracastReceiver Mirror() { return miracast ?? (miracast = new MiracastReceiver()); }
        private async Task Execute(Label status, Func<string> action)
        {
            if (busy || closing) return;
            settings.AirPlayName = name.Text.Trim();
            busy = true;
            foreach (var page in pages) page.Enabled = false;
            status.Text = "正在处理…";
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
                else { foreach (var page in pages) page.Enabled = true; UpdateButtons(); }
            }
        }
        private void UpdateButtons()
        {
            airStart.Enabled = !airplay.Running; airStop.Enabled = airplay.Running;
            mirrorStart.Enabled = miracast == null || !miracast.Running;
            mirrorStop.Enabled = !mirrorStart.Enabled;
            name.Enabled = !airplay.Running;
        }
        private void OpenSettings(string uri)
        {
            try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "Windows 设置"); }
        }
        internal void AddPagesTo(TabControl tabs)
        {
            while (TabPages.Count > 0) tabs.TabPages.Add(TabPages[0]);
        }
        private TableLayoutPanel Page(string title)
        {
            var page = new TabPage(title) { BackColor = Color.White };
            pages.Add(page);
            var layout = CompactView.Layout();
            page.Controls.Add(layout); TabPages.Add(page); return layout;
        }
        private static Label Status() { return CompactView.Status("未启动"); }
        private static Button MakeButton(string text, Action action)
        { return CompactView.Button(text, action); }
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
