using PPDEditor.Automation;
using PPDEditor.ViewModels.Docks;
using System;
using System.Collections.Generic;
using System.Linq;

namespace PPDEditor.Mcp
{
    /// <summary>
    /// 1 回のツールの呼び出しを、レイヤーごとに 1 つの元に戻す単位にします。途中で失敗したら、すべて元に戻します。
    /// </summary>
    /// <remarks>
    /// UI のスレッドで作ります。初めて触るレイヤーで <see cref="Touch"/> を呼ぶと、そのレイヤーのグループを始め、選択を覚えます。
    /// <see cref="Commit"/> でグループを終えて履歴（<see cref="McpHistory"/>）に記録し、選択を元に戻します。
    /// 譜面のほかの変更（イベントや歌詞など、エディターに元に戻す機能がないもの）は、<see cref="AddJournal"/> で記録します。
    /// </remarks>
    internal sealed class McpOperation : IDisposable
    {
        readonly McpHistory history;
        readonly List<SheetState> sheets = [];
        readonly List<IJournalEntry> journal = [];
        bool finished;

        sealed record SheetState(LayerViewModel Layer, Mark SelectedMark, CustomPoint RecStart, CustomPoint RecEnd);

        public McpOperation(McpHistory history, string toolName, bool mutating)
        {
            this.history = history;
            ToolName = toolName;
            Mutating = mutating;
            Interaction = new InteractionScope();
        }

        public string ToolName { get; }

        public bool Mutating { get; }

        /// <summary>
        /// 問い合わせの代行です。
        /// </summary>
        public InteractionScope Interaction { get; }

        /// <summary>
        /// 変えた選択をそのままにするかです（select: true のとき）。false のときは、終わったあとにユーザーの選択に戻す。
        /// </summary>
        public bool KeepSelection { get; set; }

        /// <summary>
        /// 譜面を変える前に呼びます。レイヤーのグループを始め、選択を覚えます。
        /// </summary>
        public void Touch(LayerViewModel layer)
        {
            if (!Mutating)
            {
                throw new InvalidOperationException("A read-only tool tried to edit a layer.");
            }
            if (sheets.Any(s => s.Layer == layer))
            {
                return;
            }
            var sheet = layer.PPDData;
            sheets.Add(new SheetState(layer, sheet.SelectedMark, sheet.RecStart, sheet.RecEnd));
            sheet.StartGroupCommand("MCP: " + ToolName);
        }

        /// <summary>
        /// エディターに元に戻す機能がない変更を記録します（変更する前の状態を持つ）。
        /// </summary>
        public void AddJournal(IJournalEntry entry)
        {
            journal.Add(entry);
        }

        /// <summary>
        /// 答えられなかった問い合わせがあれば、needs_input にします。
        /// </summary>
        public void ThrowIfUnanswered()
        {
            var question = Interaction.Unanswered;
            if (question != null)
            {
                throw new McpToolException(ErrorCodes.NeedsInput, string.Format(McpToolException.Text("McpNeedsInput"), question.Text),
                    new { kind = question.Kind.ToString(), text = question.Text, caption = question.Caption });
            }
        }

        /// <summary>
        /// グループを終えて記録します。
        /// </summary>
        /// <returns>記録（何も変えなかったときは null）。</returns>
        public OperationRecord Commit()
        {
            finished = true;
            var groups = new List<(LayerViewModel, Command.Command)>();
            foreach (var state in sheets)
            {
                var group = state.Layer.PPDData.EndGroupCommandAndGet();
                if (group != null)
                {
                    groups.Add((state.Layer, group));
                }
            }
            RestoreSelection();
            Refresh();
            if (groups.Count == 0 && journal.Count == 0)
            {
                return null;
            }
            foreach (var entry in journal)
            {
                entry.StartWatching();
            }
            var record = new OperationRecord(history.NextId(), ToolName, groups, [.. journal]);
            history.Add(record);
            return record;
        }

        /// <summary>
        /// 変更をすべて元に戻します。
        /// </summary>
        public void Rollback()
        {
            if (finished)
            {
                return;
            }
            finished = true;
            for (int i = sheets.Count - 1; i >= 0; i--)
            {
                sheets[i].Layer.PPDData.RollbackGroupCommand();
            }
            for (int i = journal.Count - 1; i >= 0; i--)
            {
                try
                {
                    journal[i].Undo();
                }
                catch (Exception)
                {
                    // 戻せなかったものは残す（エラーは元の例外で知らせる）
                }
            }
            KeepSelection = false;
            RestoreSelection();
            Refresh();
        }

        private void RestoreSelection()
        {
            if (KeepSelection)
            {
                return;
            }
            foreach (var state in sheets)
            {
                var sheet = state.Layer.PPDData;
                sheet.RecStart = state.RecStart;
                sheet.RecEnd = state.RecEnd;
                sheet.FocusedMark = FindFocus(sheet, state.SelectedMark);
            }
        }

        /// <summary>
        /// マークの、選択の位置（行と、その行の中の番号）を返します。ないときは [-1, -1]。
        /// </summary>
        public static int[] FindFocus(Command.PPDSheet.PPDSheet sheet, Mark mark)
        {
            if (mark != null)
            {
                var type = (int)mark.Type;
                if (type >= 0 && type < sheet.Data.Length)
                {
                    var index = sheet.Data[type].IndexOfValue(mark);
                    if (index >= 0)
                    {
                        return [type, index];
                    }
                }
            }
            return [-1, -1];
        }

        private void Refresh()
        {
            if (sheets.Count > 0 && WindowUtility.Seekmain != null)
            {
                WindowUtility.Seekmain.DrawAndRefresh();
                Controls.Seekmain.UpdateInfo();
                WindowUtility.Editor?.ChangeAreaSelect(WindowUtility.LayerManager?.SelectedPpdSheet?.HasAreaSelection ?? false);
            }
        }

        public void Dispose()
        {
            if (!finished)
            {
                Rollback();
            }
            Interaction.Dispose();
        }
    }

    /// <summary>
    /// エディターに元に戻す機能がない変更の記録です。
    /// </summary>
    internal interface IJournalEntry
    {
        /// <summary>
        /// 変更した対象の名前です（events、lyrics など）。
        /// </summary>
        string Target { get; }

        /// <summary>
        /// 記録の大きさの目安（バイト）です。
        /// </summary>
        long Size { get; }

        /// <summary>
        /// まだ元に戻せるかです（あとで MCP の外で変更されたら false）。
        /// </summary>
        bool CanUndo { get; }

        /// <summary>
        /// 操作が終わったときに呼びます。これより後の変更を見張ります。
        /// </summary>
        void StartWatching();

        void Undo();
    }

    /// <summary>
    /// ドックの内容を、変更する前の状態に戻す記録です。ドックがあとで変更されたら、戻せないことにします。
    /// </summary>
    /// <param name="target">対象の名前。</param>
    /// <param name="dock">見張るドック（Changed が起きたら戻せない）。null のときは見張らない。</param>
    /// <param name="undo">元に戻す処理。</param>
    /// <param name="size">記録の大きさの目安。</param>
    internal sealed class DockJournalEntry(string target, ViewModels.DockViewModel dock, Action undo, long size) : IJournalEntry
    {
        bool changed;
        bool undoing;

        public string Target { get; } = target;

        public long Size { get; } = size;

        public bool CanUndo
        {
            get { return !changed; }
        }

        public void StartWatching()
        {
            if (dock != null)
            {
                dock.Changed += Dock_Changed;
            }
        }

        private void Dock_Changed(object sender, EventArgs e)
        {
            if (!undoing)
            {
                changed = true;
                dock.Changed -= Dock_Changed;
            }
        }

        public void Undo()
        {
            undoing = true;
            try
            {
                undo();
            }
            finally
            {
                undoing = false;
                changed = true;
                if (dock != null)
                {
                    dock.Changed -= Dock_Changed;
                }
            }
        }
    }

    /// <summary>
    /// 元に戻せるかを関数で調べる記録です（レイヤーの追加や設定など、ドックの Changed で見張れないもの）。
    /// </summary>
    /// <param name="target">対象の名前。</param>
    /// <param name="canUndo">まだ元に戻せるか（対象がまだあり、あとで変わっていないか）。</param>
    /// <param name="undo">元に戻す処理。</param>
    /// <param name="size">記録の大きさの目安。</param>
    internal sealed class CheckedJournalEntry(string target, Func<bool> canUndo, Action undo, long size = 64) : IJournalEntry
    {
        bool undone;

        public string Target { get; } = target;

        public long Size { get; } = size;

        public bool CanUndo
        {
            get { return !undone && canUndo(); }
        }

        public void StartWatching()
        {
        }

        public void Undo()
        {
            try
            {
                undo();
            }
            finally
            {
                undone = true;
            }
        }
    }

    /// <summary>
    /// MCP の操作の記録です。
    /// </summary>
    internal sealed class OperationRecord(string id, string tool, List<(LayerViewModel Layer, Command.Command Group)> groups, List<IJournalEntry> journal)
    {
        public string Id { get; } = id;

        public string Tool { get; } = tool;

        public List<(LayerViewModel Layer, Command.Command Group)> Groups { get; } = groups;

        public List<IJournalEntry> Journal { get; } = journal;

        public bool Undone { get; set; }

        public string[] LayerIds
        {
            get { return [.. Groups.Select(g => g.Layer.Id)]; }
        }

        /// <summary>
        /// エディターの元に戻す（Ctrl+Z）で、すべて戻せるかです。
        /// </summary>
        public bool EditorUndoable
        {
            get { return Journal.Count == 0; }
        }

        public long Size
        {
            get { return Journal.Sum(j => j.Size); }
        }
    }

    /// <summary>
    /// MCP の操作の記録（最近の 50 件か 20 MB まで）です。history_undo の operationId で使います。
    /// </summary>
    internal sealed class McpHistory
    {
        const int MaxCount = 50;
        const long MaxSize = 20 * 1024 * 1024;

        readonly LinkedList<OperationRecord> records = new();
        int lastId;

        // UI のスレッドだけで使う
        public string NextId()
        {
            lastId++;
            return "op-" + lastId;
        }

        public void Add(OperationRecord record)
        {
            records.AddLast(record);
            while (records.Count > MaxCount || (records.Count > 1 && records.Sum(r => r.Size) > MaxSize))
            {
                records.RemoveFirst();
            }
        }

        public OperationRecord Find(string id)
        {
            return records.FirstOrDefault(r => r.Id == id);
        }

        public OperationRecord[] Records
        {
            get { return [.. records]; }
        }
    }
}
