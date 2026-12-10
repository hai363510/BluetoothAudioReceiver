using System;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using Microsoft.Win32;

namespace BluetoothAudioReceiver
{
    [DataContract]
    internal sealed class Settings
    {
        [DataMember] public string DeviceId = "";
        [DataMember] public string DeviceName = "";
        [DataMember] public bool AutoConnect = true;
        internal static readonly string Folder = Environment.GetEnvironmentVariable("BLUETOOTH_RECEIVER_DATA") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BluetoothAudioReceiver");
        internal static readonly string FileName = Path.Combine(Folder, "settings.json");
        internal static Settings Load()
        {
            try
            {
                if (File.Exists(FileName))
                    using (var stream = File.OpenRead(FileName))
                        return (Settings)new DataContractJsonSerializer(typeof(Settings)).ReadObject(stream);
            }
            catch (Exception ex) { Log.Write("读取设置失败，使用默认设置：" + ex.Message); }
            return new Settings();
        }
        internal void Save()
        {
            Directory.CreateDirectory(Folder);
            string temp = FileName + ".tmp";
            using (var stream = File.Create(temp))
                new DataContractJsonSerializer(typeof(Settings)).WriteObject(stream, this);
            if (File.Exists(FileName)) File.Replace(temp, FileName, null);
            else File.Move(temp, FileName);
        }
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunName = "BluetoothAudioReceiver";
        internal static bool StartsWithWindows()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(RunKey))
                return key != null && key.GetValue(RunName) != null;
        }
        internal static void SetStartup(bool enable)
        {
            using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (enable) key.SetValue(RunName, "\"" + System.Windows.Forms.Application.ExecutablePath + "\" --tray");
                else key.DeleteValue(RunName, false);
            }
        }
    }

    internal static class Log
    {
        private static readonly object Gate = new object();
        private static string folder;
        internal static string Folder
        {
            get
            {
                lock (Gate)
                {
                    if (folder == null)
                    {
                        string preferred = Environment.GetEnvironmentVariable("BLUETOOTH_RECEIVER_DATA") ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "logs");
                        try { Directory.CreateDirectory(preferred); folder = preferred; }
                        catch (IOException) { folder = Path.Combine(Settings.Folder, "logs"); Directory.CreateDirectory(folder); }
                        catch (UnauthorizedAccessException) { folder = Path.Combine(Settings.Folder, "logs"); Directory.CreateDirectory(folder); }
                    }
                    return folder;
                }
            }
        }
        internal static void Write(string text)
        {
            try
            {
                lock (Gate)
                {
                    string path = Path.Combine(Folder, "receiver.log");
                    if (File.Exists(path) && new FileInfo(path).Length > 5 * 1024 * 1024)
                    {
                        if (File.Exists(path + ".3")) File.Delete(path + ".3");
                        for (int i = 2; i >= 1; i--)
                            if (File.Exists(path + "." + i)) File.Move(path + "." + i, path + "." + (i + 1));
                        File.Move(path, path + ".1");
                    }
                    File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff ") + "[PID=" + System.Diagnostics.Process.GetCurrentProcess().Id + "] " + text + Environment.NewLine);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
