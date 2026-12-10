using System;
using System.IO;

namespace BluetoothAudioReceiver
{
    internal static class LoggingChecks
    {
        private static void Assert(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
        }
        private static void Main()
        {
            Assert(!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("BLUETOOTH_RECEIVER_DATA")), "Tests require isolated data directory");
            var original = new Settings { DeviceId = "test-device", DeviceName = "测试 iPhone", AutoConnect = false };
            original.Save();
            var loaded = Settings.Load();
            Assert(loaded.DeviceId == original.DeviceId && loaded.DeviceName == original.DeviceName && !loaded.AutoConnect, "Settings round-trip failed");
            original.AutoConnect = true;
            original.Save();
            Assert(Settings.Load().AutoConnect, "Atomic settings replacement failed");
            File.WriteAllText(Settings.FileName, "invalid json");
            Assert(Settings.Load().AutoConnect, "Corrupt settings fallback failed");
            Log.Write(new string('x', 5 * 1024 * 1024 + 1));
            Log.Write("after rotation");
            string path = Path.Combine(Settings.Folder, "receiver.log");
            Assert(File.Exists(path + ".1"), "Log rotation did not preserve previous file");
            Assert(File.ReadAllText(path).Contains("after rotation"), "New log entry missing after rotation");
            Assert(new FileInfo(path).Length < 1024, "Current log was not reset by rotation");
            Log.Write("中文日志与 HRESULT=0x80004005");
            Assert(File.ReadAllText(path).Contains("中文日志"), "UTF-8 log round-trip failed");
            Console.WriteLine("PASS: settings round-trip, atomic replacement, corrupt settings fallback, log rotation, UTF-8 logging");
        }
    }
}
