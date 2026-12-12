using FlowScriptEngine;
using PPDEditorCommon;
using System;
using System.Windows.Forms;

namespace FlowScriptEnginePPDEditor
{
    /// <summary>
    /// 自動化で実行しているときに、メッセージやダイアログを画面に出さずに渡します。
    /// </summary>
    internal static class ScriptInteractionHelper
    {
        /// <summary>
        /// 自動化の受け口です（ふつうに実行しているときは null）。
        /// </summary>
        public static IScriptInteraction GetInteraction(FlowSourceObjectBase source)
        {
            return source.Manager != null && source.Manager.Items.TryGetValue(IScriptInteraction.ItemName, out var value) ? value as IScriptInteraction : null;
        }

        /// <summary>
        /// メッセージボックスを出します。自動化のときは画面に出さず、受け口が決めたボタンを返す。
        /// </summary>
        public static DialogResult Show(FlowSourceObjectBase source, string text, string caption, MessageBoxButtons buttons, Func<DialogResult> show)
        {
            var interaction = GetInteraction(source);
            if (interaction == null)
            {
                return show();
            }
            var answer = interaction.ShowMessage(text, caption, buttons.ToString());
            return Enum.TryParse<DialogResult>(answer, out var result) ? result : DialogResult.OK;
        }
    }
}
