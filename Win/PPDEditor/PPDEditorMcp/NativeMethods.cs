using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

namespace PPDEditorMcp
{
    /// <summary>
    /// 中継で使う Win32 の関数です。
    /// </summary>
    internal static class NativeMethods
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint serverProcessId);
    }
}
