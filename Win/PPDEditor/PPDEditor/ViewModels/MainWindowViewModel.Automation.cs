using PPDEditor.Command.PPDSheet;
using PPDEditor.Models;
using PPDEditor.ViewModels.Docks;
using PPDPlacement;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace PPDEditor.ViewModels
{
    // MCP などの自動化から使う入口。UI と同じ処理を、画面を出さずに行う（問い合わせには Automation.InteractionScope が答える）
    public partial class MainWindowViewModel
    {
        AutomationCommandRun automationRun;
        bool closeWithoutAsking;

        /// <summary>
        /// 確かめずにウィンドウを閉じます（PPD とコマンドの終了と、保存するかは、呼ぶ前に済ませる）。
        /// </summary>
        internal void CloseWithoutAsking()
        {
            closeWithoutAsking = true;
            view.Close();
        }

        /// <summary>
        /// 保存していない変更があるかです。
        /// </summary>
        internal static bool HasUnsavedChanges
        {
            get { return IsNotSaved; }
        }

        /// <summary>
        /// 保存していない部分の名前です（marks、sounds、ini、lyrics、resources、scripts、events）。
        /// </summary>
        internal static string[] UnsavedParts
        {
            get
            {
                var parts = new List<string>();
                if (TimeLine.IsContentChanged)
                {
                    parts.Add("marks");
                }
                if (Sounds.IsContentChanged)
                {
                    parts.Add("sounds");
                }
                if (IniWriter.IsContentChanged)
                {
                    parts.Add("ini");
                }
                if (Kasi.IsContentChanged)
                {
                    parts.Add("lyrics");
                }
                if (Resources.IsContentChanged)
                {
                    parts.Add("resources");
                }
                if (Scripts.IsContentChanged)
                {
                    parts.Add("scripts");
                }
                if (Events.IsContentChanged)
                {
                    parts.Add("events");
                }
                return [.. parts];
            }
        }

        /// <summary>
        /// プロジェクトを開きます（開くのメニューと同じ。保存するかと、古い形式を変換するかの問い合わせがある）。
        /// </summary>
        internal void OpenProjectFrom(string path)
        {
            CheckReadProject(path);
        }

        /// <summary>
        /// 上書き保存します。プロジェクトのファイルがないときは false を返します。
        /// </summary>
        internal bool OverwriteProjectQuietly()
        {
            return TryOverwriteProject();
        }

        /// <summary>
        /// 名前を付けて保存します（プロジェクトのファイルの場所を変える）。
        /// </summary>
        internal void SaveProjectTo(string path)
        {
            path = WithExtension(Path.GetFullPath(path), ".ppdproj");
            projectFileName = Path.GetFileName(path);
            projectFileDir = Path.GetDirectoryName(path);
            SaveProject();
            UpdateProjectState();
            ChangeWindowText();
            AddRecentProject(CurrentProjectFilePath);
            SaveRecentProjects();
        }

        /// <summary>
        /// PPD を終了させます（動いていなければ何もしない）。確認の問い合わせがある。
        /// </summary>
        /// <returns>終了させたか、動いていなかったときは true。</returns>
        internal bool StopGame()
        {
            return CheckProcess();
        }

        /// <summary>
        /// 実行しているコマンドを止めます（実行していなければ何もしない）。確認の問い合わせがある。
        /// </summary>
        internal bool StopRunningCommand()
        {
            var run = automationRun;
            var stopped = CheckExecutor();
            if (stopped && run != null && currentExecutor == null)
            {
                // 止めたコマンドは Finished が来ないので、ここで終える（IsCommandRunning は CheckExecutor で戻す）
                automationRun = null;
                run.Cancel();
            }
            return stopped;
        }

        /// <summary>
        /// コマンド（FlowScript）を実行します。終わったときにエラーをメッセージボックスに出さず、結果で返します。
        /// </summary>
        /// <param name="scriptPath">スクリプトのパス。</param>
        /// <param name="apply">スクリプトの変更をレイヤーに反映する処理を包むもの（MCP は 1 つの操作として記録する）。null のときはそのまま反映する。</param>
        /// <returns>実行の状態。ファイルがないときは null。</returns>
        internal AutomationCommandRun ExecuteScriptForAutomation(string scriptPath, Action<IReadOnlyList<PPDSheet>, Action> apply)
        {
            if (!File.Exists(scriptPath))
            {
                return null;
            }
            var run = new AutomationCommandRun(Path.GetFullPath(scriptPath), Layers.Sheets, apply);
            automationRun = run;
            ExecuteScript(scriptPath);
            return run;
        }

        /// <summary>
        /// 自動配置の準備をします（UI のスレッド）。対象のマークと設定を集めます。
        /// </summary>
        /// <param name="source">対象のレイヤー。</param>
        /// <param name="inSelection">選択範囲のマークを置き換えるか（false のときは、レイヤーのすべてのマークのタイミングで新しいレイヤーに置く）。</param>
        /// <param name="error">準備できないときの理由。</param>
        /// <param name="invalidSettings">設定の値が正しくなくて準備できないときに true。</param>
        /// <returns>準備できないときは null。</returns>
        internal AutoPlacementPlan PrepareAutoPlacement(LayerViewModel source, bool inSelection, out string error, out bool invalidSettings)
        {
            error = null;
            invalidSettings = false;
            var sheet = source.PPDData;
            var marks = !inSelection ? sheet.GetSortedData() : sheet.HasAreaSelection ? sheet.GetAreaData() : [];
            if (marks.Length == 0)
            {
                error = Texts[inSelection ? "APNoMarksInSelection" : "APNoMarks"];
                return null;
            }
            var settings = AutoPlacementDock.ViewModel.CreateSettings(sheet.BPM, out error);
            if (settings == null)
            {
                invalidSettings = true;
                return null;
            }
            var input = AutoPlacement.CreateInput(sheet, marks);
            // 選択範囲に置くときは、前後のマークに続くように決める
            var context = inSelection ? AutoPlacement.SelectContext(sheet.GetSortedData(), input) : [];
            var request = AutoPlacement.CreateRequest(input.Timings, settings, Events.ChangeData.Select(pair => (pair.Key, pair.Value.SlideScale)),
                context.Select(AutoPlacement.ToContext));
            return new AutoPlacementPlan(source, inSelection, settings, input, request, AutoPlacement.CreateOptions(settings), PlacementModelFile.Default);
        }

        /// <summary>
        /// 自動配置でノーツを決めます（UI のスレッドでなくてよい）。
        /// </summary>
        internal static Task<List<NoteOutput>> RunAutoPlacementAsync(AutoPlacementPlan plan, Action<string, double?> report, CancellationToken cancellationToken)
        {
            return AutoPlacement.RunAsync(plan.ModelFile, plan.Request, plan.Options, report, cancellationToken);
        }

        /// <summary>
        /// 決めたノーツを置きます（UI のスレッド）。準備のあとにレイヤーかマークが消えていたら、置かずに理由を返します。
        /// </summary>
        /// <param name="beforeEdit">レイヤーを変える前に呼ぶ（MCP は元に戻す単位を始める）。</param>
        internal AutoPlacementResult ApplyAutoPlacement(AutoPlacementPlan plan, List<NoteOutput> notes, Action<LayerViewModel> beforeEdit)
        {
            var source = plan.Source;
            var sheet = source.PPDData;
            if (!Layers.ViewModel.Layers.Contains(source))
            {
                return new AutoPlacementResult(null, 0, 0, 0, null, "layer");
            }
            if (plan.InSelection && plan.Input.Replaced.Any(m => sheet.Data[(int)m.Type].IndexOfValue(m) < 0))
            {
                return new AutoPlacementResult(null, 0, 0, 0, null, "marks");
            }
            List<Mark> placed;
            string status;
            LayerViewModel target;
            if (plan.InSelection)
            {
                target = source;
                beforeEdit?.Invoke(source);
                placed = AutoPlacement.AddNotes(sheet, notes, plan.Request, plan.Input.Timings, plan.Input.Replaced, plan.ModelFile.Version);
                // 範囲は選んだままなので、プロパティには置き換えた後の範囲のマークを出す（消したマークを出したままにしない）
                SetMarksInfo(sheet.GetAreaData());
                status = String.Format(Texts["APReplaced"], plan.Input.Replaced.Length, placed.Count);
            }
            else
            {
                target = Layers.ViewModel.InsertLayerAbove(source, String.Format(Texts["APLayerName"], plan.Settings.Difficulty, plan.Settings.Seed));
                beforeEdit?.Invoke(target);
                placed = AutoPlacement.AddNotes(target.PPDData, notes, plan.Request, plan.Input.Timings, version: plan.ModelFile.Version);
                if (plan.Settings.HideSourceLayer)
                {
                    source.DisplayVisible = false;
                }
                status = String.Format(Texts["APDone"], target.DisplayName, placed.Count);
            }
            if (placed.Count < notes.Count)
            {
                status += Environment.NewLine + String.Format(Texts["APSkipped"], notes.Count - placed.Count);
            }
            WindowUtility.Seekmain.DrawAndRefresh();
            // 結果はドックに出す（置くたびにメッセージを閉じなくてよいように）
            AutoPlacementDock.ViewModel.Status = status;
            return new AutoPlacementResult(target, plan.InSelection ? plan.Input.Replaced.Length : 0, placed.Count, notes.Count - placed.Count, status, null);
        }
    }

    /// <summary>
    /// 自動化から実行したコマンドの状態です。
    /// </summary>
    internal sealed class AutomationCommandRun(string scriptPath, PPDSheet[] sheets, Action<IReadOnlyList<PPDSheet>, Action> apply) : PPDEditorCommon.IScriptInteraction
    {
        /// <summary>
        /// 記録するメッセージの数の上限です。
        /// </summary>
        public const int MaxMessages = 100;

        readonly TaskCompletionSource<bool> finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        readonly List<string> messages = [];
        int droppedMessages;

        /// <summary>
        /// スクリプトが出そうとしたメッセージ（画面には出さない）です。
        /// </summary>
        public IReadOnlyList<string> Messages
        {
            get
            {
                lock (messages)
                {
                    return droppedMessages > 0 ? [.. messages, $"... {droppedMessages} more"] : [.. messages];
                }
            }
        }

        string PPDEditorCommon.IScriptInteraction.ShowMessage(string text, string caption, string buttons)
        {
            var answer = DefaultAnswer(buttons);
            AddMessage((string.IsNullOrEmpty(caption) ? "" : "[" + caption + "] ") + text + (buttons is null or "OK" ? "" : " (answered " + answer + ")"));
            return answer;
        }

        bool PPDEditorCommon.IScriptInteraction.ShowSettingDialog(string title)
        {
            AddMessage("[Dialog] " + title + " (answered OK with the default values)");
            return true;
        }

        void AddMessage(string message)
        {
            lock (messages)
            {
                if (messages.Count < MaxMessages)
                {
                    messages.Add(message);
                }
                else
                {
                    droppedMessages++;
                }
            }
        }

        /// <summary>
        /// 画面に出さないときに選ぶボタン（最初のボタン）です。
        /// </summary>
        internal static string DefaultAnswer(string buttons)
        {
            return buttons switch
            {
                "YesNo" or "YesNoCancel" => "Yes",
                "AbortRetryIgnore" => "Abort",
                "RetryCancel" => "Retry",
                "CancelTryContinue" => "Cancel",
                _ => "OK",
            };
        }

        public string ScriptPath { get; } = scriptPath;

        /// <summary>
        /// スクリプトに渡したレイヤー（表示しているもの）の譜面です。
        /// </summary>
        public PPDSheet[] Sheets { get; } = sheets;

        /// <summary>
        /// スクリプトのエラーです（ないときは null）。
        /// </summary>
        public string ErrorText { get; private set; }

        /// <summary>
        /// 終わったら true、止めたら false になります。
        /// </summary>
        public Task<bool> Finished
        {
            get { return finished.Task; }
        }

        /// <summary>
        /// スクリプトのエラーの一覧です（どのノードで起きたか）。
        /// </summary>
        public IReadOnlyList<FlowScript.ScriptError> Errors { get; private set; } = [];

        internal void SetError(string text, IReadOnlyList<FlowScript.ScriptError> errors)
        {
            ErrorText = text;
            Errors = errors ?? [];
        }

        internal void Apply(Action applyChanges)
        {
            if (apply != null)
            {
                apply(Sheets, applyChanges);
            }
            else
            {
                applyChanges();
            }
        }

        internal void Complete()
        {
            finished.TrySetResult(true);
        }

        internal void Cancel()
        {
            finished.TrySetResult(false);
        }
    }

    /// <summary>
    /// 準備した自動配置です。
    /// </summary>
    internal sealed record AutoPlacementPlan(LayerViewModel Source, bool InSelection, AutoPlacementSettings Settings, AutoPlacementInput Input,
        GenerateRequest Request, GenerateOptions Options, PlacementModelFile ModelFile);

    /// <summary>
    /// 自動配置の結果です。
    /// </summary>
    /// <param name="Layer">置いたレイヤー。</param>
    /// <param name="Replaced">置き換えた（消した）マークの数。</param>
    /// <param name="Placed">置いたマークの数。</param>
    /// <param name="Skipped">置けなかったノーツの数。</param>
    /// <param name="Status">ドックに出した結果。</param>
    /// <param name="Missing">置けなかったときの理由（layer: レイヤーがない、marks: 置き換えるマークがない）。置けたときは null。</param>
    internal sealed record AutoPlacementResult(LayerViewModel Layer, int Replaced, int Placed, int Skipped, string Status, string Missing);
}
