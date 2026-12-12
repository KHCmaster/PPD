using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace UITests
{
    /// <summary>
    /// アプリのウィンドウを Win32 で調べます。
    /// </summary>
    /// <remarks>
    /// UI Automation でウィンドウを調べると、アプリの UI のスレッドに問い合わせるので、
    /// UI のスレッドが忙しいアプリ（PPDEditor のゲームのループなど）では時間がかかる。Win32 ならすぐに分かる。
    /// </remarks>
    static class NativeWindows
    {
        const uint GW_OWNER = 4;

        /// <summary>
        /// プロセスの、見えているトップレベルのウィンドウ（所有者のあるものも含む）です。
        /// </summary>
        public static List<IntPtr> OfProcess(int processId)
        {
            var result = new List<IntPtr>();
            EnumWindows((handle, _) =>
            {
                if (GetWindowThreadProcessId(handle, out var pid) != 0 && pid == processId && IsWindowVisible(handle))
                {
                    result.Add(handle);
                }
                return true;
            }, IntPtr.Zero);
            return result;
        }

        public static string GetTitle(IntPtr handle)
        {
            var builder = new StringBuilder(512);
            return GetWindowText(handle, builder, builder.Capacity) > 0 ? builder.ToString() : "";
        }

        public static IntPtr GetOwner(IntPtr handle)
        {
            return GetWindow(handle, GW_OWNER);
        }

        public static bool IsEnabled(IntPtr handle)
        {
            return IsWindowEnabled(handle);
        }

        /// <summary>
        /// タイトルバーのあるウィンドウかどうか（ポップアップのメニューなどを除くため）。
        /// </summary>
        public static bool HasCaption(IntPtr handle)
        {
            const int GWL_STYLE = -16;
            const long WS_CAPTION = 0x00C00000;
            return (GetWindowLongPtr(handle, GWL_STYLE).ToInt64() & WS_CAPTION) == WS_CAPTION;
        }

        /// <summary>
        /// ウィンドウを閉じます（閉じるボタンと同じ。ダイアログではキャンセルになる）。
        /// </summary>
        public static void Close(IntPtr handle)
        {
            const uint WM_CLOSE = 0x0010;
            PostMessage(handle, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        }

        /// <summary>
        /// ウィンドウのある画面の DPI の倍率です（96 DPI のときが 1）。アプリの中の位置（WPF の単位）を、画面のピクセルにする倍率。
        /// </summary>
        /// <remarks>
        /// ウィンドウの DPI（GetDpiForWindow）は、モニターごとの DPI に対応していないアプリでは、システムの DPI（サインインしたときの画面の倍率）になる。
        /// 画面の倍率がそれと違う（サインインした後に倍率を変えた、倍率の違う画面に出した）ときは、Windows がウィンドウを拡大して表示するので、
        /// どのアプリでも、アプリの中の位置を画面のピクセルにする倍率は画面の DPI で決まる（テストのプロセスはモニターごとの DPI に対応しているので、本当の値が分かる）。
        /// </remarks>
        public static double GetScale(IntPtr handle)
        {
            const uint MONITOR_DEFAULTTONEAREST = 2;
            const int MDT_EFFECTIVE_DPI = 0;
            var monitor = MonitorFromWindow(handle, MONITOR_DEFAULTTONEAREST);
            if (monitor != IntPtr.Zero && GetDpiForMonitor(monitor, MDT_EFFECTIVE_DPI, out var monitorDpi, out _) == 0 && monitorDpi != 0)
            {
                return monitorDpi / 96.0;
            }
            var dpi = GetDpiForWindow(handle);
            return dpi == 0 ? 1 : dpi / 96.0;
        }

        delegate bool EnumWindowsProc(IntPtr handle, IntPtr lParam);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

        [DllImport("user32.dll")]
        static extern uint GetWindowThreadProcessId(IntPtr handle, out int processId);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool IsWindowVisible(IntPtr handle);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool IsWindowEnabled(IntPtr handle);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int GetWindowText(IntPtr handle, StringBuilder text, int maxCount);

        [DllImport("user32.dll")]
        static extern IntPtr GetWindow(IntPtr handle, uint command);

        [DllImport("user32.dll")]
        static extern IntPtr GetWindowLongPtr(IntPtr handle, int index);

        [DllImport("user32.dll")]
        static extern uint GetDpiForWindow(IntPtr handle);

        [DllImport("user32.dll")]
        static extern IntPtr MonitorFromWindow(IntPtr handle, uint flags);

        [DllImport("shcore.dll")]
        static extern int GetDpiForMonitor(IntPtr monitor, int dpiType, out uint dpiX, out uint dpiY);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool PostMessage(IntPtr handle, uint message, IntPtr wParam, IntPtr lParam);
    }
}
