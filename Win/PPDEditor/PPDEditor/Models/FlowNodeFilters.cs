using FlowScriptControl.Classes;
using FlowScriptControl.Controls;
using System.Linq;
using System.Text.RegularExpressions;

namespace PPDEditor.Models
{
    /// <summary>
    /// スクリプトで使えるノード（dlls フォルダーのクラス）と、ノードの絞り込み（PPD、PPDEditor など）を用意します。
    /// </summary>
    static partial class FlowNodeFilters
    {
        static bool registered;

        /// <summary>
        /// ゲームの譜面のスクリプトと MOD で使えるノードのライブラリ（名前空間の先頭）です。
        /// </summary>
        internal static readonly string[] GameLibraries =
        [
            "FlowScriptEngineBasic",
            "FlowScriptEngineBasicExtension",
            "FlowScriptEngineSlimDX",
            "FlowScriptEnginePPD",
            "FlowScriptEngineData",
        ];

        /// <summary>
        /// エディターのコマンドで使えるノードのライブラリ（名前空間の先頭）です。
        /// </summary>
        internal static readonly string[] CommandLibraries =
        [
            "FlowScriptEngineBasic",
            "FlowScriptEngineBasicExtension",
            "FlowScriptEngineSlimDX",
            "FlowScriptEnginePPDEditor",
            "FlowScriptEngineData",
        ];

        /// <summary>
        /// MOD でだけ使えるノードの名前の先頭です（譜面のスクリプトでは使えない）。
        /// </summary>
        internal const string ModNodePrefix = "PPD.Mod";

        /// <summary>
        /// ノードのクラスを読み込み、絞り込みを登録します（2 回目以降は何もしない）。
        /// </summary>
        public static void Register()
        {
            if (registered)
            {
                return;
            }
            registered = true;
            FlowDrawPanel.EnumerateClasses("dlls", ["FlowScriptEngineConsole"]);
            FlowDrawPanel.AddFilter(new NodeFilterInfo("PPD", NamespaceFilters(GameLibraries), null));
            FlowDrawPanel.AddFilter(new NodeFilterInfo("PPD(Script)", NamespaceFilters(GameLibraries), null, null, [PPDModRegex()]));
            FlowDrawPanel.AddFilter(new NodeFilterInfo("PPD(Mod)", NamespaceFilters(GameLibraries), null));
            FlowDrawPanel.AddFilter(new NodeFilterInfo("PPDEditor", NamespaceFilters(CommandLibraries), null));
        }

        private static Regex[] NamespaceFilters(string[] libraries)
        {
            return [.. libraries.Select(NamespaceFilter)];
        }

        private static Regex NamespaceFilter(string ns)
        {
            return new Regex("^" + Regex.Escape(ns) + "\\.");
        }

        [GeneratedRegex("^PPD\\.Mod")]
        private static partial Regex PPDModRegex();
    }
}
