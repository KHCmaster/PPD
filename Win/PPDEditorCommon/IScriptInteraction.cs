namespace PPDEditorCommon
{
    /// <summary>
    /// コマンドのスクリプトが出すメッセージや設定のダイアログを、画面に出さずに受け取ります（MCP などの自動化で実行したとき）。
    /// スクリプトの Items に <see cref="ItemName"/> の名前で入れる。ないときは、ノードはふつうに画面に出す。
    /// </summary>
    public interface IScriptInteraction
    {
        /// <summary>
        /// Items に入れるときの名前です。
        /// </summary>
        public const string ItemName = "ScriptInteraction";

        /// <summary>
        /// メッセージボックスの代わりに呼ばれます（スクリプトのスレッドから）。
        /// </summary>
        /// <param name="text">本文。</param>
        /// <param name="caption">タイトル（ないときは null）。</param>
        /// <param name="buttons">ボタンの組（System.Windows.Forms.MessageBoxButtons の名前。OK、YesNo など）。</param>
        /// <returns>押したことにするボタン（System.Windows.Forms.DialogResult の名前。OK、Yes など）。</returns>
        string ShowMessage(string text, string caption, string buttons);

        /// <summary>
        /// 設定のダイアログの代わりに呼ばれます（スクリプトのスレッドから）。
        /// </summary>
        /// <param name="title">ダイアログの名前。</param>
        /// <returns>OK を押したことにするなら true（値は既定のまま）。</returns>
        bool ShowSettingDialog(string title);
    }
}
