using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DoubleCtrl
{
    // 以管理员身份运行的窗口（UIPI）不接受普通权限程序的按键监听、模拟按键和 UI Automation，
    // 只有自己也以管理员身份运行才能翻译它们。
    internal static class Elevation
    {
        public const string Argument = "--elevated";
        private const int ErrorCancelled = 1223; // 用户在 UAC 里点了“否”

        public static readonly bool IsSelf = IsProcessElevated((uint)Process.GetCurrentProcess().Id);

        // 前台窗口权限比自己高：自己没提权、对方提权了。
        public static bool IsBlocked(IntPtr window)
        {
            if (IsSelf || window == IntPtr.Zero) return false;
            uint pid;
            Native.GetWindowThreadProcessId(window, out pid);
            return pid != 0 && IsProcessElevated(pid);
        }

        // 打不开对方的令牌时，多半就是因为它权限更高。
        private static bool IsProcessElevated(uint pid)
        {
            var process = Native.OpenProcessChecked(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (process == IntPtr.Zero) return Marshal.GetLastWin32Error() == Native.ERROR_ACCESS_DENIED;
            try
            {
                IntPtr token;
                if (!Native.OpenProcessToken(process, Native.TOKEN_QUERY, out token))
                    return Marshal.GetLastWin32Error() == Native.ERROR_ACCESS_DENIED;
                try
                {
                    int elevated, size;
                    return Native.GetTokenInformation(token, Native.TokenElevation, out elevated, 4, out size) && elevated != 0;
                }
                finally { Native.CloseHandle(token); }
            }
            finally { Native.CloseHandle(process); }
        }

        // 弹出 UAC 以管理员身份启动自己。返回 false 表示用户拒绝或启动失败。
        // 要接替当前进程时带上 Argument，新进程会等当前进程退出。
        public static bool Start(string args)
        {
            try
            {
                Process.Start(new ProcessStartInfo(Process.GetCurrentProcess().MainModule.FileName, args) { UseShellExecute = true, Verb = "runas" });
                return true;
            }
            catch (Win32Exception e)
            {
                if (e.NativeErrorCode != ErrorCancelled) Log.Crash("elevate failed: " + e);
                return false;
            }
        }

        // 提权后直接打开网址，浏览器也会以管理员身份启动；交给资源管理器打开，用普通权限。
        public static void OpenUrl(string url)
        {
            if (IsSelf) Process.Start("explorer.exe", "\"" + url + "\"");
            else Process.Start(url);
        }
    }
}
