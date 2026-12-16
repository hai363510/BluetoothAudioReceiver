using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Windows.Media.Miracast;

namespace BluetoothAudioReceiver.Casting
{
    internal sealed class MiracastReceiver : IDisposable
    {
        private OwnedProcess owned;
        private readonly Windows.Media.Miracast.MiracastReceiver receiver = new Windows.Media.Miracast.MiracastReceiver();
        private const string AppId = "Microsoft.PPIProjection_cw5n1h2txyewy!Microsoft.PPIProjection";
        private static string ReceiverPath { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"SystemApps\Microsoft.PPIProjection_cw5n1h2txyewy\Receiver.exe"); } }
        [ComImport, Guid("2E941141-7F97-4756-BA1D-9DECDE894A3D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IActivationManager
        {
            void ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string id, [MarshalAs(UnmanagedType.LPWStr)] string arguments, uint options, out uint pid);
            void ActivateForFile(IntPtr items, string verb, out uint pid);
            void ActivateForProtocol(IntPtr items, out uint pid);
        }
        private delegate bool EnumProc(IntPtr window, IntPtr parameter);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc callback, IntPtr parameter);
        [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, EnumProc callback, IntPtr parameter);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder name, int size);
        [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr window, int command);
        internal string Check()
        {
            if (!File.Exists(ReceiverPath)) throw new InvalidOperationException("请先在 Windows 可选功能中安装“无线显示”，然后打开“投影到此电脑”允许接收。");
            var status = receiver.GetStatus();
            if (status.WiFiStatus == MiracastReceiverWiFiStatus.MiracastNotSupported)
                throw new InvalidOperationException("无线网卡或驱动不支持 Miracast 接收；需要支持 Wi-Fi Direct 的无线网卡。");
            if (status.ListeningStatus == MiracastReceiverListeningStatus.DisabledByPolicy)
                throw new InvalidOperationException("Windows 策略禁止接收投屏，请检查“投影到此电脑”设置。");
            return "Wi-Fi: " + status.WiFiStatus + "；接收状态: " + status.ListeningStatus;
        }
        internal void Start()
        {
            if (Running) throw new InvalidOperationException("Miracast 已启动。");
            Stop(); Check();
            foreach (var process in Process.GetProcessesByName("Receiver"))
                using (process)
                    if (string.Equals(process.MainModule.FileName, ReceiverPath, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("Windows 无线显示已由其他程序启动。请先停止原接收服务，再在此启动。");
            object manager = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C")));
            uint pid;
            try { ((IActivationManager)manager).ActivateApplication(AppId, null, 0, out pid); }
            finally { Marshal.FinalReleaseComObject(manager); }
            var launched = Process.GetProcessById((int)pid);
            // Validate the executable before taking lifetime ownership of the returned PID.
            if (!string.Equals(launched.MainModule.FileName, ReceiverPath, StringComparison.OrdinalIgnoreCase))
            { launched.Dispose(); throw new InvalidOperationException("Windows 接收进程与预期路径不符。"); }
            owned = new OwnedProcess(launched);
            Log.Write("Miracast 已启动 PID=" + owned.Id);
        }
        internal bool Running { get { return owned != null && owned.Running; } }
        internal string Poll(bool background)
        {
            if (!Running) return "Miracast 未运行";
            var status = receiver.GetStatus();
            bool visible = !background || (status.ListeningStatus != MiracastReceiverListeningStatus.Listening &&
                status.ListeningStatus != MiracastReceiverListeningStatus.NotListening);
            uint expected = (uint)owned.Id;
            EnumWindows(delegate(IntPtr root, IntPtr parameter)
            {
                var name = new StringBuilder(256);
                GetClassName(root, name, name.Capacity);
                if (name.ToString() != "ApplicationFrameWindow" && name.ToString() != "Windows.UI.Core.CoreWindow") return true;
                uint owner; GetWindowThreadProcessId(root, out owner);
                bool found = owner == expected;
                if (!found) EnumChildWindows(root, delegate(IntPtr child, IntPtr ignored)
                { uint childOwner; GetWindowThreadProcessId(child, out childOwner); found = childOwner == expected; return !found; }, IntPtr.Zero);
                if (found) ShowWindowAsync(root, visible ? 4 : 0);
                return true;
            }, IntPtr.Zero);
            return "Miracast: " + status.ListeningStatus + "；Wi-Fi: " + status.WiFiStatus;
        }
        internal void Stop() { if (owned != null) { owned.Dispose(); owned = null; Log.Write("Miracast 已停止"); } }
        public void Dispose() { Stop(); }
    }
}
