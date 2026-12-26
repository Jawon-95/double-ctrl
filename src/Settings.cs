using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace DoubleCtrl
{
    internal static class Paths
    {
        public static readonly string Data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DoubleCtrl");
        public static readonly string Config = Path.Combine(Data, "config.json");
        public static readonly string DebugLog = Path.Combine(Data, "debug.log");
        public static readonly string CrashLog = Path.Combine(Data, "crash.log");
    }

    internal sealed class Settings
    {
        public bool StartHidden { get; set; }
        public string Le { get; set; }
        public string Theme { get; set; }
        public bool HintShown { get; set; }
        public bool RunAsAdmin { get; set; }

        public static Settings Load()
        {
            try
            {
                if (File.Exists(Paths.Config))
                {
                    var settings = new JavaScriptSerializer().Deserialize<Settings>(File.ReadAllText(Paths.Config, Encoding.UTF8));
                    if (settings != null) return settings.Normalized();
                }
            }
            catch (Exception e) { Log.Write("settings: " + e.Message); }
            return new Settings().Normalized();
        }

        public void Save()
        {
            Directory.CreateDirectory(Paths.Data);
            File.WriteAllText(Paths.Config, new JavaScriptSerializer().Serialize(this), Encoding.UTF8);
        }

        private Settings Normalized()
        {
            Le = DictClient.NormalizePair(Le);
            if (string.IsNullOrEmpty(Theme)) Theme = DoubleCtrl.Theme.System;
            return this;
        }
    }

    // 普通模式写注册表 Run 键。管理员模式下 Run 键启动的程序拿不到管理员权限，
    // 改用“使用最高权限运行”的计划任务，开机时直接以管理员身份启动，不弹 UAC。
    internal static class AutoStart
    {
        public const string Argument = "--autostart";
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ValueName = "DoubleCtrl";
        private const string TaskName = "DoubleCtrl";

        // 是否用管理员模式自启，启动时和切换管理员模式时设置。
        public static bool Admin;
        private static bool? _taskExists;

        private static string Exe
        {
            get { return Process.GetCurrentProcess().MainModule.FileName; }
        }

        public static bool IsEnabled
        {
            get { return RunKeyExists || TaskExists; }
        }

        private static bool RunKeyExists
        {
            get
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunKey))
                    return key != null && key.GetValue(ValueName) != null;
            }
        }

        private static bool TaskExists
        {
            get
            {
                if (_taskExists == null) _taskExists = Schtasks("/Query /TN " + TaskName);
                return _taskExists.Value;
            }
        }

        public static void Set(bool enabled)
        {
            // 没提权时建不了最高权限的任务，先保持原样，提权后启动时会再校正。
            bool useTask = enabled && Admin && Elevation.IsSelf;
            if (enabled && Admin && !Elevation.IsSelf && TaskExists) return;
            using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (enabled && !useTask) key.SetValue(ValueName, "\"" + Exe + "\" " + Argument);
                else key.DeleteValue(ValueName, false);
            }
            if (useTask) CreateTask();
            else if (TaskExists) _taskExists = !Schtasks("/Delete /TN " + TaskName + " /F");
        }

        // exe 被移动后自启路径会失效，切换管理员模式后方式也要跟着换，每次启动校正。
        public static void Refresh()
        {
            if (IsEnabled) Set(true);
        }

        private static void CreateTask()
        {
            string user = System.Security.Principal.WindowsIdentity.GetCurrent().Name;
            string xml = "<?xml version=\"1.0\" encoding=\"UTF-16\"?>"
                + "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">"
                + "<Triggers><LogonTrigger><Enabled>true</Enabled><UserId>" + Escape(user) + "</UserId></LogonTrigger></Triggers>"
                + "<Principals><Principal id=\"Author\"><UserId>" + Escape(user) + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>"
                + "<Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>"
                + "<StopIfGoingOnBatteries>false</StopIfGoingOnBatteries><ExecutionTimeLimit>PT0S</ExecutionTimeLimit><Priority>4</Priority></Settings>"
                + "<Actions Context=\"Author\"><Exec><Command>" + Escape(Exe) + "</Command><Arguments>" + Argument + "</Arguments></Exec></Actions></Task>";
            string file = Path.Combine(Path.GetTempPath(), "DoubleCtrl.task.xml");
            try
            {
                File.WriteAllText(file, xml, Encoding.Unicode);
                _taskExists = Schtasks("/Create /TN " + TaskName + " /XML \"" + file + "\" /F");
            }
            finally { File.Delete(file); }
        }

        private static string Escape(string text)
        {
            return System.Security.SecurityElement.Escape(text);
        }

        private static bool Schtasks(string args)
        {
            try
            {
                var info = new ProcessStartInfo("schtasks.exe", args) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
                using (var process = Process.Start(info))
                {
                    process.StandardOutput.ReadToEnd();
                    string error = process.StandardError.ReadToEnd();
                    process.WaitForExit();
                    if (process.ExitCode != 0 && !args.StartsWith("/Query")) Log.Crash("schtasks " + args + ": " + error.Trim());
                    return process.ExitCode == 0;
                }
            }
            catch (Exception e)
            {
                Log.Crash("schtasks " + args + ": " + e.Message);
                return false;
            }
        }
    }

    internal static class Log
    {
        public static bool Enabled;
        private static readonly object Gate = new object();

        // 不受 --debug 控制：用户遇到问题时才有东西可查。只记录异常，不含选中的文字。
        public static void Crash(object error)
        {
            try
            {
                lock (Gate)
                {
                    Directory.CreateDirectory(Paths.Data);
                    File.AppendAllText(Paths.CrashLog, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + error + Environment.NewLine + Environment.NewLine, Encoding.UTF8);
                }
            }
            catch (IOException) { }
        }

        public static void Write(string message)
        {
            if (!Enabled) return;
            lock (Gate)
            {
                Directory.CreateDirectory(Paths.Data);
                File.AppendAllText(Paths.DebugLog, DateTime.Now.ToString("HH:mm:ss.fff ") + message + Environment.NewLine, Encoding.UTF8);
            }
        }
    }
}
