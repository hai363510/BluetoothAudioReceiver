using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace BluetoothAudioReceiver.Casting
{
    // A private job owns only the process explicitly handed to it, never a process name.
    internal sealed class OwnedProcess : IDisposable
    {
        private Process process;
        private IntPtr job;
        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateJobObject(IntPtr attributes, string name);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetInformationJobObject(IntPtr job, int kind, ref JobInfo info, uint size);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
        [StructLayout(LayoutKind.Sequential)] private struct Limits
        {
            public long ProcessTime, JobTime;
            public uint Flags;
            public UIntPtr MinimumWorkingSet, MaximumWorkingSet;
            public uint ActiveProcesses;
            public UIntPtr Affinity;
            public uint Priority, Scheduling;
        }
        [StructLayout(LayoutKind.Sequential)] private struct Counters { public ulong ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes; }
        [StructLayout(LayoutKind.Sequential)] private struct JobInfo
        {
            public Limits Basic;
            public Counters IO;
            public UIntPtr ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
        }
        internal OwnedProcess(Process process)
        {
            this.process = process;
            try
            {
                job = CreateJobObject(IntPtr.Zero, null);
                if (job == IntPtr.Zero) throw new Win32Exception();
                var info = new JobInfo();
                info.Basic.Flags = 0x2000; // KILL_ON_JOB_CLOSE, including application crashes.
                if (!SetInformationJobObject(job, 9, ref info, (uint)Marshal.SizeOf(info)) ||
                    !AssignProcessToJobObject(job, process.Handle)) throw new Win32Exception();
            }
            catch { Dispose(); throw; }
        }
        internal bool Running { get { return process != null && !process.HasExited; } }
        internal int Id { get { return process.Id; } }
        public void Dispose()
        {
            if (job != IntPtr.Zero) { CloseHandle(job); job = IntPtr.Zero; }
            if (process == null) return;
            try { if (!process.HasExited) { process.Kill(); process.WaitForExit(3000); } }
            catch (InvalidOperationException) { }
            finally { process.Dispose(); process = null; }
        }
    }
}
