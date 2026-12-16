using System;
using BluetoothAudioReceiver.Casting;

namespace BluetoothAudioReceiver
{
    internal static class DlnaLifecycleChecks
    {
        private static void Main()
        {
            try { Run(); }
            catch (Exception error)
            {
                for (Exception item = error; item != null; item = item.InnerException)
                    Console.Error.WriteLine(item.GetType().FullName + ": " + item.Message);
                Environment.ExitCode = 1;
            }
        }
        private static void Run()
        {
            using (var receiver = new DlnaReceiver())
            {
                receiver.Check();
                receiver.Start("DLNA component check", "127.0.0.1", 0);
                if (!receiver.Running) throw new Exception("Worker readiness handshake failed");
                receiver.Stop();
                if (receiver.Running) throw new Exception("Worker was not released");
            }
            Console.WriteLine("PASS: bundled DLNA worker readiness, JSON protocol, loopback HTTP startup and graceful stop");
        }
    }
}
