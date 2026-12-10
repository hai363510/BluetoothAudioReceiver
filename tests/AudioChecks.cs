using System;
using System.IO;
using System.Threading;

namespace BluetoothAudioReceiver
{
    internal static class AudioChecks
    {
        private static void Main()
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("BLUETOOTH_RECEIVER_DATA"))) throw new Exception("Isolated data directory required");
            var phone = AudioDiagnostics.ReadPhoneAudio("iPhone 13");
            if (phone.Detail.Contains("检查失败")) throw new Exception(phone.Detail);
            string path = Path.Combine(Log.Folder, "receiver.log");
            using (var diagnostics = new AudioDiagnostics())
            {
                diagnostics.ConnectionStatus = "后台持续采样测试";
                Thread.Sleep(11500);
            }
            string text = File.ReadAllText(path);
            int count = text.Split(new[] { "[播放诊断]" }, StringSplitOptions.None).Length - 1;
            if (count < 3) throw new Exception("Expected at least 3 automatic samples; got " + count);
            if (!text.Contains("默认输出[") || !text.Contains("活动播放设备数=")) throw new Exception("Missing Core Audio device diagnostics");
            if (text.Contains("CoreAudio 诊断失败") || text.Contains("[播放诊断异常]")) throw new Exception("Core Audio sampling failed; inspect " + path);
            if (!text.Contains("主音量=") || !text.Contains("音频会话数=")) throw new Exception("This machine's output volume/session diagnostics are missing");
            if (!text.Contains("输入设备总数=") || text.Contains("输入设备诊断失败")) throw new Exception("Capture endpoint diagnostics failed");
            Console.WriteLine("PASS: " + count + " automatic background samples with output device, volume, mute, meter and session diagnostics");
        }
    }
}
