using PPDEditor.Automation;
using PPDEditor.ViewModels;
using System.Windows;

namespace PPDEditor.Mcp
{
    /// <summary>
    /// メインのウィンドウの画面の機能を包みます。MCP のツールの処理の間（<see cref="InteractionScope.Current"/> があるとき）は、
    /// 画面を出さずに InteractionScope が答えます。
    /// </summary>
    /// <param name="inner">本物の画面（メインのウィンドウ）。</param>
    internal sealed class ScopedMainWindowView(IMainWindowView inner) : IMainWindowView
    {
        private static InteractionScope Scope
        {
            get { return InteractionScope.Current; }
        }

        public void ShowMessage(string text)
        {
            if (Scope is { } scope)
            {
                scope.ShowMessage(text);
                return;
            }
            inner.ShowMessage(text);
        }

        public bool Confirm(string text, string caption, bool warning = false)
        {
            return Scope is { } scope ? scope.Confirm(text, caption) : inner.Confirm(text, caption, warning);
        }

        public bool? AskSave(string text, string caption, bool okCancel)
        {
            return Scope is { } scope ? scope.AskSave(text, caption) : inner.AskSave(text, caption, okCancel);
        }

        public string OpenFile(string filter, string fileName)
        {
            return Scope is { } scope ? scope.OpenFile(filter) : inner.OpenFile(filter, fileName);
        }

        public string SaveFile(string filter, string fileName, string initialDirectory = null)
        {
            return Scope is { } scope ? scope.SaveFile(filter, fileName) : inner.SaveFile(filter, fileName, initialDirectory);
        }

        public bool ShowDialog(object viewModel)
        {
            return Scope is { } scope ? scope.ShowDialog(viewModel) : inner.ShowDialog(viewModel);
        }

        public void ShowInExplorer(string path)
        {
            // MCP の処理では、エクスプローラーを開かない（出力先は結果で返す）
            if (Scope == null)
            {
                inner.ShowInExplorer(path);
            }
        }

        public void ToggleDock(DockKind kind)
        {
            inner.ToggleDock(kind);
        }

        public bool IsDockShown(DockKind kind)
        {
            return inner.IsDockShown(kind);
        }

        public void SetDocksFixed(bool value)
        {
            inner.SetDocksFixed(value);
        }

        public void LoadLayout(string path)
        {
            inner.LoadLayout(path);
        }

        public void ShowSaveDone()
        {
            // MCP の処理では、保存の知らせのウィンドウを出さない（フォーカスを奪わないように）
            if (Scope == null)
            {
                inner.ShowSaveDone();
            }
        }

        public (Rect Bounds, bool Maximized) Placement
        {
            get { return inner.Placement; }
        }

        public void Close()
        {
            inner.Close();
        }
    }
}
