using System;
using System.Collections.Generic;

namespace PPDEditor.Automation
{
    /// <summary>
    /// 問い合わせの種類です。
    /// </summary>
    public enum InteractionKind
    {
        Confirm,
        AskSave,
        OpenFile,
        SaveFile,
        Dialog,
    }

    /// <summary>
    /// 保存するかの問い合わせへの答えです。
    /// </summary>
    public enum SaveAnswer
    {
        Save,
        Discard,
        Cancel,
    }

    /// <summary>
    /// 答えられなかった問い合わせです。
    /// </summary>
    /// <param name="Kind">問い合わせの種類。</param>
    /// <param name="Text">聞かれた内容（ダイアログのときは ViewModel の型の名前）。</param>
    /// <param name="Caption">見出し。</param>
    public sealed record UnansweredQuestion(InteractionKind Kind, string Text, string Caption);

    /// <summary>
    /// 画面を出さずに、ユーザーへの知らせと問い合わせに答える範囲です（MCP のツールの処理の間に使う）。
    /// </summary>
    /// <remarks>
    /// UI のスレッドで作り、Dispose で終えます。入れ子にできます（内側が優先）。
    /// 知らせ（ShowMessage）は表示せずに <see cref="Messages"/> に入れます。
    /// 問い合わせは、設定した答え方で答えます。答え方がないか、答え方が null を返したときは、キャンセルと答えて
    /// <see cref="Unanswered"/> に記録します（ツールは needs_input を返す）。
    /// </remarks>
    public sealed class InteractionScope : IDisposable
    {
        [ThreadStatic]
        static InteractionScope current;

        readonly InteractionScope previous;
        bool disposed;

        /// <summary>
        /// 今の範囲です（ないときは null で、画面を出す）。
        /// </summary>
        public static InteractionScope Current
        {
            get { return current; }
        }

        public InteractionScope()
        {
            previous = current;
            current = this;
        }

        /// <summary>
        /// 表示しなかった知らせです。
        /// </summary>
        public List<string> Messages { get; } = [];

        /// <summary>
        /// 答えられなかった最初の問い合わせです。
        /// </summary>
        public UnansweredQuestion Unanswered { get; private set; }

        /// <summary>
        /// OK とキャンセル（はいといいえ）の確認に答えます（引数は内容と見出し）。null を返すと答えられなかったことになる。
        /// </summary>
        public Func<string, string, bool?> OnConfirm { get; set; }

        /// <summary>
        /// 保存するかの問い合わせに答えます。null を返すと答えられなかったことになる。
        /// </summary>
        public Func<string, string, SaveAnswer?> OnAskSave { get; set; }

        /// <summary>
        /// 開くファイルを答えます（引数はフィルター）。null を返すと答えられなかったことになる。
        /// </summary>
        public Func<string, string> OnOpenFile { get; set; }

        /// <summary>
        /// 保存するファイルを答えます（引数はフィルターと既定のファイル名）。null を返すと答えられなかったことになる。
        /// </summary>
        public Func<string, string, string> OnSaveFile { get; set; }

        /// <summary>
        /// ダイアログの ViewModel に値を入れて、OK（true）かキャンセル（false）かを答えます。null を返すと答えられなかったことになる。
        /// </summary>
        public Func<object, bool?> OnDialog { get; set; }

        public void ShowMessage(string text)
        {
            Messages.Add(text);
        }

        public bool Confirm(string text, string caption)
        {
            var answer = OnConfirm?.Invoke(text, caption);
            if (answer == null)
            {
                Record(InteractionKind.Confirm, text, caption);
                return false;
            }
            return answer.Value;
        }

        /// <returns>保存するときは true、保存しないときは false、キャンセルのときは null。</returns>
        public bool? AskSave(string text, string caption)
        {
            var answer = OnAskSave?.Invoke(text, caption);
            if (answer == null)
            {
                Record(InteractionKind.AskSave, text, caption);
                return null;
            }
            return answer switch
            {
                SaveAnswer.Save => true,
                SaveAnswer.Discard => false,
                _ => null,
            };
        }

        public string OpenFile(string filter)
        {
            var path = OnOpenFile?.Invoke(filter);
            if (path == null)
            {
                Record(InteractionKind.OpenFile, filter, null);
            }
            return path;
        }

        public string SaveFile(string filter, string fileName)
        {
            var path = OnSaveFile?.Invoke(filter, fileName);
            if (path == null)
            {
                Record(InteractionKind.SaveFile, filter, fileName);
            }
            return path;
        }

        public bool ShowDialog(object viewModel)
        {
            var answer = OnDialog?.Invoke(viewModel);
            if (answer == null)
            {
                Record(InteractionKind.Dialog, viewModel?.GetType().Name, null);
                return false;
            }
            return answer.Value;
        }

        private void Record(InteractionKind kind, string text, string caption)
        {
            Unanswered ??= new UnansweredQuestion(kind, text, caption);
        }

        public void Dispose()
        {
            if (disposed)
            {
                return;
            }
            disposed = true;
            if (current == this)
            {
                current = previous;
            }
        }
    }
}
