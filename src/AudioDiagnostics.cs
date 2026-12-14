using System;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace BluetoothAudioReceiver
{
    internal sealed class PhoneAudioSample
    {
        internal bool Eligible { get; set; }
        internal float Peak { get; set; }
        internal string Detail { get; set; }
    }

    // Read-only Core Audio snapshots. Never changes volumes, routes or devices.
    internal sealed class AudioDiagnostics : IDisposable
    {
        private readonly Timer timer;
        private int busy;
        private int disposed;
        internal volatile string ConnectionStatus = "尚未连接";
        internal AudioDiagnostics()
        {
            timer = new Timer(delegate { Sample(); }, null, 0, 5000);
        }
        private void Sample()
        {
            if (Interlocked.CompareExchange(ref busy, 1, 0) != 0) return;
            try
            {
                if (Interlocked.CompareExchange(ref disposed, 0, 0) == 0)
                    Log.Write("[播放诊断] 连接状态=" + ConnectionStatus + Environment.NewLine + Capture());
            }
            catch (Exception ex) { Log.Write("[播放诊断异常] " + ex); }
            finally { Interlocked.Exchange(ref busy, 0); }
        }
        public void Dispose()
        {
            Interlocked.Exchange(ref disposed, 1);
            timer.Dispose();
        }
        internal static string Capture()
        {
            var text = new StringBuilder();
            object owner = null;
            IMMDeviceCollection collection = null;
            try
            {
                owner = new MMDeviceEnumerator();
                var enumerator = (IMMDeviceEnumerator)owner;
                for (int role = 0; role < 3; role++)
                {
                    IMMDevice device = null;
                    try
                    {
                        Check(enumerator.GetDefaultAudioEndpoint(0, role, out device));
                        string id;
                        Check(device.GetId(out id));
                        text.AppendLine("默认输出[" + new[] { "控制台", "多媒体", "通信" }[role] + "]=" + Name(device) + "；ID=" + id);
                    }
                    catch (Exception ex) { text.AppendLine("默认输出[" + role + "]读取失败：" + Error(ex)); }
                    finally { Release(device); }
                }
                Check(enumerator.EnumAudioEndpoints(0, 1, out collection));
                uint count;
                Check(collection.GetCount(out count));
                text.AppendLine("活动播放设备数=" + count);
                for (uint i = 0; i < count; i++)
                {
                    IMMDevice device = null;
                    try
                    {
                        Check(collection.Item(i, out device));
                        string id;
                        Check(device.GetId(out id));
                        text.AppendLine("播放设备=" + Name(device) + "；ID=" + id);
                        Endpoint(device, text);
                        Sessions(device, text);
                    }
                    catch (Exception ex) { text.AppendLine("播放设备诊断失败：" + Error(ex)); }
                    finally { Release(device); }
                }
                CaptureInputs(enumerator, text);
                text.AppendLine("说明：电平是采样瞬时值；其他程序也可能贡献电平。单次零值或未枚举到会话，不能证明 iPhone 未发送音频。");
            }
            catch (Exception ex) { text.AppendLine("CoreAudio 诊断失败：" + Error(ex)); }
            finally { Release(collection); Release(owner); }
            return text.ToString();
        }
        private static void CaptureInputs(IMMDeviceEnumerator enumerator, StringBuilder text)
        {
            IMMDeviceCollection inputs = null;
            try
            {
                // Include disabled and unplugged endpoints: their state is useful for A2DP diagnosis.
                Check(enumerator.EnumAudioEndpoints(1, 15, out inputs));
                uint count;
                Check(inputs.GetCount(out count));
                int bluetoothCount = 0;
                text.AppendLine("输入设备总数=" + count + "；状态 1活动/2禁用/4不存在/8未插入");
                for (uint i = 0; i < count; i++)
                {
                    IMMDevice device = null;
                    try
                    {
                        Check(inputs.Item(i, out device));
                        string name = Name(device), id;
                        uint state;
                        Check(device.GetId(out id));
                        Check(device.GetState(out state));
                        bool bluetooth = name.IndexOf("A2DP", StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf("iPhone", StringComparison.OrdinalIgnoreCase) >= 0;
                        text.AppendLine((bluetooth ? "蓝牙音频输入=" : "其他输入设备=") + name + "；状态=" + state + "；ID=" + id);
                        if (!bluetooth) continue;
                        bluetoothCount++;
                        if (state == 1)
                        {
                            Endpoint(device, text, "输入");
                            Sessions(device, text);
                        }
                    }
                    catch (Exception ex) { text.AppendLine("输入设备[" + i + "]读取失败：" + Error(ex)); }
                    finally { Release(device); }
                }
                text.AppendLine("识别到的 iPhone/A2DP 输入设备数=" + bluetoothCount + "（按设备名称识别，零个不能单独证明蓝牙音频通路不存在）");
            }
            catch (Exception ex) { text.AppendLine("输入设备诊断失败：" + Error(ex)); }
            finally { Release(inputs); }
        }
        internal static PhoneAudioSample ReadPhoneAudio(string phoneName)
        {
            object owner = null;
            IMMDeviceCollection devices = null;
            int matches = 0, eligible = 0;
            float peakMaximum = 0;
            bool blocked = false;
            try
            {
                if (string.IsNullOrWhiteSpace(phoneName)) return new PhoneAudioSample { Detail = "目标手机名称为空" };
                owner = new MMDeviceEnumerator();
                Check(((IMMDeviceEnumerator)owner).EnumAudioEndpoints(0, 1, out devices));
                uint deviceCount;
                Check(devices.GetCount(out deviceCount));
                for (uint i = 0; i < deviceCount; i++)
                {
                    IMMDevice device = null;
                    object manager = null, endpointVolume = null;
                    IAudioSessionEnumerator sessions = null;
                    try
                    {
                        Check(devices.Item(i, out device));
                        manager = Activate(device, typeof(IAudioSessionManager2).GUID);
                        Check(((IAudioSessionManager2)manager).GetSessionEnumerator(out sessions));
                        int count;
                        Check(sessions.GetCount(out count));
                        for (int j = 0; j < count; j++)
                        {
                            IAudioSessionControl raw = null;
                            try
                            {
                                Check(sessions.GetSession(j, out raw));
                                string name;
                                Check(raw.GetDisplayName(out name));
                                if (string.IsNullOrEmpty(name) || name.IndexOf(phoneName, StringComparison.OrdinalIgnoreCase) < 0 || name.IndexOf("A2DP", StringComparison.OrdinalIgnoreCase) < 0) continue;
                                matches++;
                                int state;
                                float volume, peak, outputVolume;
                                bool mute, outputMute;
                                Check(raw.GetState(out state));
                                Check(((ISimpleAudioVolume)raw).GetMasterVolume(out volume));
                                Check(((ISimpleAudioVolume)raw).GetMute(out mute));
                                Check(((IAudioMeterInformation)raw).GetPeakValue(out peak));
                                peakMaximum = Math.Max(peakMaximum, peak);
                                if (endpointVolume == null) endpointVolume = Activate(device, typeof(IAudioEndpointVolume).GUID);
                                Check(((IAudioEndpointVolume)endpointVolume).GetMasterVolumeLevelScalar(out outputVolume));
                                Check(((IAudioEndpointVolume)endpointVolume).GetMute(out outputMute));
                                if (mute || outputMute || volume <= 0 || outputVolume <= 0) blocked = true;
                                if (state == 1 && !mute && !outputMute && volume > 0 && outputVolume > 0) eligible++;
                            }
                            finally { Release(raw); }
                        }
                    }
                    finally { Release(sessions); Release(endpointVolume); Release(manager); Release(device); }
                }
                return new PhoneAudioSample
                {
                    Peak = matches == 1 && eligible == 1 && !blocked ? peakMaximum : 0,
                    Eligible = matches == 1 && eligible == 1 && !blocked,
                    Detail = "目标=" + phoneName + "；匹配A2DP会话=" + matches + "；活动且未静音会话=" + eligible + "；静音或零音量=" + blocked + "；目标峰值=" + peakMaximum.ToString("F6", CultureInfo.InvariantCulture)
                };
            }
            catch (Exception ex) { return new PhoneAudioSample { Detail = "手机会话检查失败：" + Error(ex) }; }
            finally { Release(devices); Release(owner); }
        }
        private static void Endpoint(IMMDevice device, StringBuilder text, string direction = "输出")
        {
            object volumeObject = null, meterObject = null;
            try
            {
                volumeObject = Activate(device, typeof(IAudioEndpointVolume).GUID);
                var volume = (IAudioEndpointVolume)volumeObject;
                float level;
                bool mute;
                Check(volume.GetMasterVolumeLevelScalar(out level));
                Check(volume.GetMute(out mute));
                text.AppendLine("  主音量=" + Percent(level) + "；静音=" + mute);
                meterObject = Activate(device, typeof(IAudioMeterInformation).GUID);
                float peak;
                Check(((IAudioMeterInformation)meterObject).GetPeakValue(out peak));
                text.AppendLine("  " + direction + "瞬时峰值=" + peak.ToString("F6", CultureInfo.InvariantCulture));
            }
            catch (Exception ex) { text.AppendLine("  音量/电平读取失败：" + Error(ex)); }
            finally { Release(meterObject); Release(volumeObject); }
        }
        private static void Sessions(IMMDevice device, StringBuilder text)
        {
            object managerObject = null;
            IAudioSessionEnumerator sessions = null;
            try
            {
                managerObject = Activate(device, typeof(IAudioSessionManager2).GUID);
                Check(((IAudioSessionManager2)managerObject).GetSessionEnumerator(out sessions));
                int count;
                Check(sessions.GetCount(out count));
                text.AppendLine("  音频会话数=" + count);
                for (int i = 0; i < count; i++)
                {
                    IAudioSessionControl raw = null;
                    try
                    {
                        Check(sessions.GetSession(i, out raw));
                        var session = (IAudioSessionControl2)raw;
                        int state;
                        uint pid;
                        string name, identifier;
                        Check(session.GetState(out state));
                        Check(session.GetProcessId(out pid));
                        Check(session.GetDisplayName(out name));
                        Check(session.GetSessionIdentifier(out identifier));
                        string process = "unknown";
                        if (pid == 0) process = "system/cross-process";
                        else
                        {
                            try { using (var p = Process.GetProcessById((int)pid)) process = p.ProcessName; }
                            catch (Exception) { }
                        }
                        float volume, peak;
                        bool mute;
                        var simple = (ISimpleAudioVolume)session;
                        Check(simple.GetMasterVolume(out volume));
                        Check(simple.GetMute(out mute));
                        int meterResult = ((IAudioMeterInformation)session).GetPeakValue(out peak);
                        text.AppendLine("    会话 PID=" + pid + "；进程=" + process + "；名称=" + name + "；状态=" + state + "(0闲置/1活动/2过期)；音量=" + Percent(volume) + "；静音=" + mute + "；瞬时峰值=" + (meterResult >= 0 ? peak.ToString("F6", CultureInfo.InvariantCulture) : "HRESULT=0x" + meterResult.ToString("X8")) + "；会话ID=" + identifier);
                    }
                    catch (Exception ex) { text.AppendLine("    会话[" + i + "]读取失败：" + Error(ex)); }
                    finally { Release(raw); }
                }
            }
            catch (Exception ex) { text.AppendLine("  枚举音频会话失败：" + Error(ex)); }
            finally { Release(sessions); Release(managerObject); }
        }
        private static string Name(IMMDevice device)
        {
            IPropertyStore store = null;
            var value = new PropVariant();
            try
            {
                Check(device.OpenPropertyStore(0, out store));
                var key = new PropertyKey { FormatId = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), PropertyId = 14 };
                Check(store.GetValue(ref key, out value));
                return value.Type == 31 ? Marshal.PtrToStringUni(value.Pointer) : "(未提供名称)";
            }
            finally { PropVariantClear(ref value); Release(store); }
        }
        private static object Activate(IMMDevice device, Guid id)
        {
            object result;
            Check(device.Activate(ref id, 23, IntPtr.Zero, out result));
            return result;
        }
        private static string Percent(float value) { return (value * 100).ToString("F1", CultureInfo.InvariantCulture) + "%"; }
        private static string Error(Exception ex) { return "HRESULT=0x" + ex.HResult.ToString("X8") + "；" + ex.Message; }
        private static void Check(int hr) { Marshal.ThrowExceptionForHR(hr); }
        private static void Release(object value) { if (value != null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value); }
        [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PropVariant value);
        [StructLayout(LayoutKind.Sequential)] private struct PropertyKey { internal Guid FormatId; internal uint PropertyId; }
        [StructLayout(LayoutKind.Explicit, Size = 24)] private struct PropVariant { [FieldOffset(0)] internal ushort Type; [FieldOffset(8)] internal IntPtr Pointer; }

        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] private class MMDeviceEnumerator { }
        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int flow, uint mask, out IMMDeviceCollection devices);
            [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
        }
        [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceCollection
        {
            [PreserveSig] int GetCount(out uint count);
            [PreserveSig] int Item(uint index, out IMMDevice device);
        }
        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            [PreserveSig] int Activate(ref Guid id, uint context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object result);
            [PreserveSig] int OpenPropertyStore(uint access, out IPropertyStore store);
            [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
            [PreserveSig] int GetState(out uint state);
        }
        [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyStore
        {
            [PreserveSig] int GetCount(out uint count);
            [PreserveSig] int GetAt(uint index, out PropertyKey key);
            [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
        }
        [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioEndpointVolume
        {
            [PreserveSig] int RegisterControlChangeNotify(IntPtr callback);
            [PreserveSig] int UnregisterControlChangeNotify(IntPtr callback);
            [PreserveSig] int GetChannelCount(out uint count);
            [PreserveSig] int SetMasterVolumeLevel(float value, IntPtr context);
            [PreserveSig] int SetMasterVolumeLevelScalar(float value, IntPtr context);
            [PreserveSig] int GetMasterVolumeLevel(out float value);
            [PreserveSig] int GetMasterVolumeLevelScalar(out float value);
            [PreserveSig] int SetChannelVolumeLevel(uint channel, float value, IntPtr context);
            [PreserveSig] int SetChannelVolumeLevelScalar(uint channel, float value, IntPtr context);
            [PreserveSig] int GetChannelVolumeLevel(uint channel, out float value);
            [PreserveSig] int GetChannelVolumeLevelScalar(uint channel, out float value);
            [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, IntPtr context);
            [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
        }
        [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioMeterInformation { [PreserveSig] int GetPeakValue(out float peak); }
        [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionManager2
        {
            [PreserveSig] int GetAudioSessionControl(IntPtr guid, uint flags, out IntPtr control);
            [PreserveSig] int GetSimpleAudioVolume(IntPtr guid, uint flags, out IntPtr volume);
            [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessions);
        }
        [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionEnumerator
        {
            [PreserveSig] int GetCount(out int count);
            [PreserveSig] int GetSession(int index, out IAudioSessionControl session);
        }
        [ComImport, Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionControl
        {
            [PreserveSig] int GetState(out int state);
            [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string name);
            [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr context);
            [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string path);
            [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string path, IntPtr context);
            [PreserveSig] int GetGroupingParam(out Guid guid);
            [PreserveSig] int SetGroupingParam(ref Guid guid, IntPtr context);
            [PreserveSig] int RegisterAudioSessionNotification(IntPtr callback);
            [PreserveSig] int UnregisterAudioSessionNotification(IntPtr callback);
        }
        [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionControl2
        {
            [PreserveSig] int GetState(out int state);
            [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string name);
            [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr context);
            [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string path);
            [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string path, IntPtr context);
            [PreserveSig] int GetGroupingParam(out Guid guid);
            [PreserveSig] int SetGroupingParam(ref Guid guid, IntPtr context);
            [PreserveSig] int RegisterAudioSessionNotification(IntPtr callback);
            [PreserveSig] int UnregisterAudioSessionNotification(IntPtr callback);
            [PreserveSig] int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
            [PreserveSig] int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
            [PreserveSig] int GetProcessId(out uint pid);
        }
        [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ISimpleAudioVolume
        {
            [PreserveSig] int SetMasterVolume(float value, IntPtr context);
            [PreserveSig] int GetMasterVolume(out float value);
            [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, IntPtr context);
            [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
        }
    }
}
