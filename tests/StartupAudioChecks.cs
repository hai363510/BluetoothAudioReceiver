using System;

namespace BluetoothAudioReceiver
{
    internal static class StartupAudioChecks
    {
        private static void Assert(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
        }
        private static void Main()
        {
            var policy = new StartupReconnectPolicy();
            Assert(StartupReconnectPolicy.DelayMilliseconds == 1000, "Initial reconnect interval must be one second");
            Assert(policy.TryBegin(), "First successful connection must request the initialization cycle");
            Assert(!policy.TryBegin(), "Duplicate Opened event must not repeat the cycle");
            Assert(!policy.TryBegin(), "Second successful connection must not disconnect again");
            policy.Reset();
            Assert(policy.TryBegin(), "A new user connection or real device loss must allow a fresh cycle");
            Assert(!policy.TryBegin(), "A fresh cycle must still run only once");
            Console.WriteLine("PASS: 1000ms interval, one initialization cycle, duplicate suppression and new-connection reset");
        }
    }
}
