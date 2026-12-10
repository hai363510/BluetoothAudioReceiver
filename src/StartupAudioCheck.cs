namespace BluetoothAudioReceiver
{
    internal sealed class PhoneAudioSample
    {
        internal bool Eligible { get; set; }
        internal bool HasSignal { get; set; }
        internal float Peak { get; set; }
        internal string Detail { get; set; }
    }

    internal sealed class StartupReconnectPolicy
    {
        internal const int DelayMilliseconds = 1000;
        private bool used;

        internal bool TryBegin()
        {
            if (used) return false;
            used = true;
            return true;
        }

        internal void Reset() { used = false; }
    }
}
