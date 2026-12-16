using System;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using Windows.Devices.Enumeration;
using Windows.Media.Audio;

namespace BluetoothAudioReceiver
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            if (Array.IndexOf(args, "--diagnose-casting") >= 0)
            {
                DiagnoseCasting();
                return;
            }
            if (Array.IndexOf(args, "--diagnose") >= 0)
            {
                Diagnose();
                return;
            }
            bool first;
            using (var mutex = new Mutex(true, @"Local\BluetoothAudioReceiver.Desktop.v1", out first))
            {
                if (!first)
                {
                    if (Array.IndexOf(args, "--tray") >= 0) return;
                    // A second launch asks the existing tray application to show its window.
                    using (var signal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\BluetoothAudioReceiver.Show.v1")) signal.Set();
                    return;
                }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.ThreadException += delegate(object sender, ThreadExceptionEventArgs e)
                {
                    Log.Write(e.Exception.ToString());
                    MessageBox.Show(e.Exception.Message, "蓝牙音频接收器", MessageBoxButtons.OK, MessageBoxIcon.Error);
                };
                try { Application.Run(new MainForm(Array.IndexOf(args, "--tray") >= 0)); }
                catch (Exception ex)
                {
                    Log.Write(ex.ToString());
                    MessageBox.Show("无法启动：" + ex.Message, "蓝牙音频接收器");
                }
            }
        }

        private static void Diagnose()
        {
            string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "diagnostic.txt");
            try
            {
                string selector = AudioPlaybackConnection.GetDeviceSelector();
                var devices = DeviceInformation.FindAllAsync(selector).AsTask().GetAwaiter().GetResult();
                string text = "OS: " + Environment.OSVersion + "\r\nAudioPlaybackConnection: OK\r\nDevice count: " + devices.Count + "\r\n";
                foreach (var device in devices) text += device.Name + "\r\n";
                text += "\r\n" + AudioDiagnostics.Capture();
                File.WriteAllText(path, text);
            }
            catch (Exception ex)
            {
                File.WriteAllText(path, ex.ToString());
                Environment.ExitCode = 1;
            }
        }

        private static void DiagnoseCasting()
        {
            var settings = Settings.Load();
            string report = "Casting dependency checks (no receivers started)\r\n";
            try
            {
                using (var airplay = new Casting.AirPlayReceiver())
                    report += "AirPlay: " + airplay.Check(new Casting.AirPlayOptions { Name = settings.AirPlayName }) + "\r\n";
            }
            catch (Exception ex) { report += "AirPlay: " + ex.Message + "\r\n"; Environment.ExitCode = 1; }
            try { using (var mirror = new Casting.MiracastReceiver()) report += "Miracast: " + mirror.Check() + "\r\n"; }
            catch (Exception ex) { report += "Miracast: " + ex.Message + "\r\n"; Environment.ExitCode = 1; }
            try { using (var dlna = new Casting.DlnaReceiver()) report += "DLNA: " + dlna.Check() + "\r\n"; }
            catch (Exception ex) { report += "DLNA: " + ex.Message + "\r\n"; Environment.ExitCode = 1; }
            Directory.CreateDirectory(Settings.Folder);
            File.WriteAllText(Path.Combine(Settings.Folder, "casting-diagnostic.txt"), report);
        }
    }
}
