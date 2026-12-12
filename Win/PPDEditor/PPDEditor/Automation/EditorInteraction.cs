using System.Windows;

namespace PPDEditor.Automation
{
    /// <summary>
    /// ドックなどから、ユーザーに知らせたり確かめたりします。
    /// </summary>
    /// <remarks>
    /// 普段はメッセージボックスを出します。MCP のツールの処理の間（<see cref="InteractionScope.Current"/> があるとき）は、
    /// 画面を出さずに InteractionScope が答えます。
    /// </remarks>
    public static class EditorInteraction
    {
        /// <summary>
        /// 知らせます。
        /// </summary>
        /// <param name="owner">メッセージボックスの持ち主を探す要素（null のときは持ち主なし）。</param>
        public static void ShowMessage(DependencyObject owner, string text)
        {
            var scope = InteractionScope.Current;
            if (scope != null)
            {
                scope.ShowMessage(text);
                return;
            }
            var window = owner == null ? null : Window.GetWindow(owner);
            if (window != null)
            {
                MessageBox.Show(window, text);
            }
            else
            {
                MessageBox.Show(text);
            }
        }

        /// <summary>
        /// OK とキャンセル（yesNo のときは、はいといいえ）で確かめます。
        /// </summary>
        /// <returns>OK かはいのときは true。</returns>
        public static bool Confirm(DependencyObject owner, string text, string caption, bool yesNo = false)
        {
            var scope = InteractionScope.Current;
            if (scope != null)
            {
                return scope.Confirm(text, caption);
            }
            var buttons = yesNo ? MessageBoxButton.YesNo : MessageBoxButton.OKCancel;
            var window = owner == null ? null : Window.GetWindow(owner);
            var result = window != null ? MessageBox.Show(window, text, caption, buttons) : MessageBox.Show(text, caption, buttons);
            return result == MessageBoxResult.OK || result == MessageBoxResult.Yes;
        }

        /// <summary>
        /// 保存するかを、はい、いいえ、キャンセルで聞きます。
        /// </summary>
        /// <returns>はいのときは true、いいえのときは false、キャンセルのときは null。</returns>
        public static bool? AskSave(DependencyObject owner, string text, string caption)
        {
            var scope = InteractionScope.Current;
            if (scope != null)
            {
                return scope.AskSave(text, caption);
            }
            var window = owner == null ? null : Window.GetWindow(owner);
            var result = window != null ? MessageBox.Show(window, text, caption, MessageBoxButton.YesNoCancel) : MessageBox.Show(text, caption, MessageBoxButton.YesNoCancel);
            return result switch
            {
                MessageBoxResult.Yes => true,
                MessageBoxResult.No => false,
                _ => null,
            };
        }
    }
}
