using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using BluetoothAudioReceiver.Casting;

namespace BluetoothAudioReceiver
{
    internal static class CastingChecks
    {
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr CommandLineToArgvW(string command, out int count);
        [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr pointer);
        private static void Assert(bool condition, string message) { if (!condition) throw new Exception(message); }
        private static void Main()
        {
            foreach (string name in new[] { "My PC", "name\"quoted", @"C:\trailing\", "中文 名称", @"a\""b" })
            {
                var options = new AirPlayOptions { Name = name, Port = 35000, Fullscreen = true };
                int count;
                IntPtr args = CommandLineToArgvW("uxplay.exe " + AirPlayReceiver.Arguments(options), out count);
                try { Assert(Marshal.PtrToStringUni(Marshal.ReadIntPtr(args, 2 * IntPtr.Size)) == name, "Windows argument quoting changed name"); }
                finally { LocalFree(args); }
            }
            foreach (int port in new[] { 0, 1023, 65534, 65535 })
            {
                bool failed = false;
                try { new AirPlayOptions { Name = "test", Port = port }.Validate(); }
                catch (ArgumentException) { failed = true; }
                Assert(failed, "Invalid port accepted");
            }
            using (var occupied = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
            {
                occupied.ExclusiveAddressUse = true; occupied.Bind(new IPEndPoint(IPAddress.Any, 0));
                int port = ((IPEndPoint)occupied.LocalEndPoint).Port;
                if (port <= 65533)
                {
                    bool failed = false;
                    try { AirPlayReceiver.CheckPorts(port); } catch (SocketException) { failed = true; }
                    Assert(failed, "Occupied port accepted");
                }
            }
            string ping = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "ping.exe");
            using (var unrelated = Process.Start(new ProcessStartInfo(ping, "127.0.0.1 -n 30") { UseShellExecute = false, CreateNoWindow = true }))
            {
                try
                {
                    var child = Process.Start(new ProcessStartInfo(ping, "127.0.0.1 -n 30") { UseShellExecute = false, CreateNoWindow = true });
                    int childId = child.Id;
                    using (var owned = new OwnedProcess(child)) Assert(owned.Running, "Owned process was not running");
                    bool alive;
                    try { using (var check = Process.GetProcessById(childId)) alive = !check.HasExited; }
                    catch (ArgumentException) { alive = false; }
                    Assert(!alive, "Owned child survived stop");
                    Assert(!unrelated.HasExited, "Unrelated process was stopped");
                }
                finally { if (!unrelated.HasExited) { unrelated.Kill(); unrelated.WaitForExit(); } }
            }
            File.WriteAllText(Settings.FileName, "{\"DeviceId\":\"old-phone\",\"DeviceName\":\"old\",\"AirPlayPath\":\"C:/obsolete/uxplay.exe\",\"AirPlayPort\":36000,\"AirPlayFullscreen\":false}");
            var old = Settings.Load();
            Assert(old.DeviceId == "old-phone" && old.MiracastBackground, "Old settings lost defaults");
            old.AirPlayName = "test receiver"; old.MiracastBackground = false;
            old.Save();
            var loaded = Settings.Load();
            Assert(loaded.AirPlayName == old.AirPlayName && !loaded.MiracastBackground, "Casting settings did not round-trip");
            Assert(!File.ReadAllText(Settings.FileName).Contains("AirPlayPath"), "Obsolete runtime path was retained");
            Assert(!File.ReadAllText(Settings.FileName).Contains("AirPlayPort") && !File.ReadAllText(Settings.FileName).Contains("AirPlayFullscreen"), "Obsolete options were retained");
            var defaults = new AirPlayOptions { Name = "test receiver" };
            Assert(defaults.Port == 35000 && defaults.Fullscreen && AirPlayReceiver.Arguments(defaults).EndsWith(" -fs"), "Default AirPlay settings changed");
            Console.WriteLine("PASS: Windows argument escaping, port validation/conflict, owned process cleanup/isolation, old settings and casting settings");
        }
    }
}
