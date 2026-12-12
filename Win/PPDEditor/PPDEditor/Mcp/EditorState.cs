using System;
using System.Windows.Input;
using System.Windows.Interop;

namespace PPDEditor.Mcp
{
    /// <summary>
    /// エディターの状態を、WindowUtility から調べます（UI のスレッドで使う）。
    /// </summary>
    internal sealed class EditorState : IEditorState
    {
        public string GetBusyReason()
        {
            if (HasModalWindow())
            {
                return BusyReasons.ModalDialog;
            }
            var editor = WindowUtility.Editor;
            var seekmain = WindowUtility.Seekmain;
            if (editor == null || seekmain == null || editor.MyGame == null)
            {
                return BusyReasons.Starting;
            }
            if (editor.IsCommandRunning)
            {
                return BusyReasons.CommandRunning;
            }
            if (Mouse.Captured != null || seekmain.IsDragging)
            {
                return BusyReasons.Dragging;
            }
            return null;
        }

        public bool HasModalWindow()
        {
            // WPF の ShowDialog の間は IsThreadModal になる。メッセージボックスとファイルの選択では、メインのウィンドウが無効になる
            if (ComponentDispatcher.IsThreadModal)
            {
                return true;
            }
            var main = WindowUtility.MainForm;
            if (main == null)
            {
                return false;
            }
            var handle = new WindowInteropHelper(main).Handle;
            return handle != IntPtr.Zero && !NativeMethods.IsWindowEnabled(handle);
        }

        public bool IsProjectLoaded
        {
            get { return WindowUtility.Editor?.IsProjectLoaded ?? false; }
        }
    }
}
