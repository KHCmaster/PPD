using PPDEditor.Command.PPDSheet;
using PPDEditor.ViewModels.Docks;
using PPDFramework;
using System;
using System.ComponentModel;
using System.Linq;
using System.Text.Json.Serialization;
using static PPDEditor.Mcp.Tools.ToolSupport;

namespace PPDEditor.Mcp.Tools
{
    /// <summary>
    /// 選択と、元に戻すのツールです（selection_*、history_*）。
    /// </summary>
    internal static class SelectionTools
    {
        public static void Register(ToolRegistry registry)
        {
            registry.Add<LayerArgs, SelectionInfo>("selection_get", Toolsets.Core, "Get the selection", ToolFlags.ReadOnly,
                "Get the user's selection on a layer: the selected mark, or the area selection (time range and rows) with the marks in it.",
                (call, args) => Get(Refs.Layer(args.Layer)));
            registry.Add<SelectionSetArgs, SelectionInfo>("selection_set", Toolsets.Core, "Change the selection", ToolFlags.None,
                "Change the selection and select the layer. mode mark: select one mark. mode area: select marks from..to in the rows of types (default: all rows). " +
                "mode none: clear. mode step: select the next or previous mark in the same row (scope row; UI: Tab) or of any type (scope all; UI: Ctrl+D / Ctrl+A). " +
                "seek moves the timeline to the selected mark.",
                (call, args) => Set(args));
            registry.Add<HistoryUndoArgs, HistoryResult>("history_undo", Toolsets.Core, "Undo", ToolFlags.None,
                "Undo on a layer like Ctrl+Z (steps times). With operationId, revert that MCP operation on all layers and docks it changed; " +
                "this fails with not_undoable when something changed it later.",
                (call, args) => Undo(call, args));
            registry.Add<HistoryRedoArgs, HistoryResult>("history_redo", Toolsets.Core, "Redo", ToolFlags.None,
                "Redo on a layer like Ctrl+Y (steps times).",
                (call, args) => Redo(args));
        }

        public static SelectionInfo Get(LayerViewModel layer)
        {
            var sheet = layer.PPDData;
            var selected = sheet.SelectedMark;
            if (selected != null)
            {
                return new SelectionInfo { Layer = Refs.Summary(layer), Kind = "mark", Mark = Refs.ToDto(selected, true) };
            }
            if (sheet.HasAreaSelection)
            {
                var rows = sheet.GetVisibleRows();
                var start = sheet.RecStart;
                var end = sheet.RecEnd;
                var from = Math.Min(start.X, end.X);
                var to = from + Math.Abs(start.X - end.X);
                var top = Math.Min(start.Y, end.Y);
                var bottom = Math.Max(start.Y, end.Y);
                var types = Enumerable.Range(top, bottom - top + 1).Where(i => i >= 0 && i < rows.Length).Select(i => (MarkType)rows[i]).ToArray();
                var marks = sheet.GetAreaData();
                return new SelectionInfo
                {
                    Layer = Refs.Summary(layer),
                    Kind = "area",
                    Area = new AreaInfo { From = from, To = to, Types = types, Count = marks.Length },
                };
            }
            return new SelectionInfo { Layer = Refs.Summary(layer), Kind = "none" };
        }

        private static SelectionInfo Set(SelectionSetArgs args)
        {
            var layer = Refs.Layer(args.Layer);
            var sheet = layer.PPDData;
            Mark seekTo = null;
            switch (args.Mode)
            {
                case SelectionMode.Mark:
                    {
                        var (markLayer, mark) = Refs.Mark(layer, args.Mark ?? throw McpToolException.InvalidArgument(string.Format(Text("McpRequired"), "mark")),
                            Tolerance(args.TimeTolerance));
                        layer = markLayer;
                        sheet = layer.PPDData;
                        sheet.RecStart = new CustomPoint(-1, -1);
                        sheet.RecEnd = new CustomPoint(-1, -1);
                        sheet.FocusedMark = McpOperation.FindFocus(sheet, mark);
                        seekTo = mark;
                        break;
                    }
                case SelectionMode.Area:
                    {
                        var rows = sheet.GetVisibleRows();
                        var indices = args.Types == null || args.Types.Length == 0
                            ? Enumerable.Range(0, rows.Length).ToArray()
                            : args.Types.Select(t => Array.IndexOf(rows, (int)t)).ToArray();
                        if (indices.Length == 0 || indices.Any(i => i < 0))
                        {
                            throw McpToolException.InvalidArgument(Text("McpRowHidden"));
                        }
                        var from = (float)(args.From ?? throw McpToolException.InvalidArgument(string.Format(Text("McpRequired"), "from")));
                        var to = (float)(args.To ?? throw McpToolException.InvalidArgument(string.Format(Text("McpRequired"), "to")));
                        if (!(to > from))
                        {
                            throw McpToolException.InvalidArgument(string.Format(Text("McpInvalidRange"), from, to));
                        }
                        sheet.FocusedMark = [-1, -1];
                        sheet.RecStart = new CustomPoint(from, indices.Min());
                        sheet.RecEnd = new CustomPoint(to, indices.Max());
                        seekTo = sheet.GetAreaData(true).FirstOrDefault();
                        break;
                    }
                case SelectionMode.None:
                    sheet.FocusedMark = [-1, -1];
                    sheet.RecStart = new CustomPoint(-1, -1);
                    sheet.RecEnd = new CustomPoint(-1, -1);
                    break;
                case SelectionMode.Step:
                    {
                        if (sheet.SelectedMark == null)
                        {
                            throw McpToolException.InvalidArgument(Text("McpNoSelectedMark"));
                        }
                        var step = args.Direction == StepDirection.Previous ? -1 : 1;
                        var moved = args.Scope == StepScope.All
                            ? sheet.ShiftSelectedMarkInAll(step, [.. WindowUtility.TimeLineForm.RowManager.InverseRowOrders.Select(i => (ButtonType)i)])
                            : sheet.ShiftSelectedMark(step);
                        if (!moved)
                        {
                            throw McpToolException.NotFound(Text("McpWhatNextMark"));
                        }
                        seekTo = sheet.SelectedMark;
                        break;
                    }
            }
            if (!layer.IsSelected)
            {
                Layers.SelectLayer(layer);
            }
            if (args.Seek == true && seekTo != null)
            {
                SeekNear(sheet, seekTo);
            }
            UpdatePropertyDock();
            Editor.ChangeAreaSelect(sheet.HasAreaSelection);
            RefreshTimeline();
            return Get(layer);
        }

        /// <summary>
        /// マークが見える時間に移ります（Seekmain.SeekToNearSelected と同じ式）。
        /// </summary>
        public static void SeekNear(PPDSheet sheet, Mark mark)
        {
            var editor = Editor;
            var scale = sheet.BPM * editor.SpeedScaleAsFloat / Mark.defaultbpm;
            var time = Math.Max(0, mark.Time - (2 / scale) * editor.Farness);
            WindowUtility.Seekmain.Currenttime = time;
            editor.SeekMovie(time);
        }

        private static HistoryResult Undo(ToolCall call, HistoryUndoArgs args)
        {
            if (args.OperationId != null)
            {
                return UndoOperation(call.Services.History, args.OperationId);
            }
            var layer = Refs.Layer(args.Layer);
            var sheet = layer.PPDData;
            var count = 0;
            for (int i = 0; i < Steps(args.Steps); i++)
            {
                if (!sheet.CanUndo)
                {
                    break;
                }
                sheet.Undo();
                count++;
            }
            AfterHistory();
            return Result(count, layer);
        }

        private static HistoryResult Redo(HistoryRedoArgs args)
        {
            var layer = Refs.Layer(args.Layer);
            var sheet = layer.PPDData;
            var count = 0;
            for (int i = 0; i < Steps(args.Steps); i++)
            {
                if (!sheet.CanRedo)
                {
                    break;
                }
                sheet.Redo();
                count++;
            }
            AfterHistory();
            return Result(count, layer);
        }

        private static int Steps(int? steps)
        {
            var value = steps ?? 1;
            if (value < 1 || value > 1000)
            {
                throw McpToolException.InvalidArgument(string.Format(Text("McpOutOfRange"), "steps", 1, 1000));
            }
            return value;
        }

        private static HistoryResult UndoOperation(McpHistory history, string operationId)
        {
            var record = history.Find(operationId);
            if (record == null)
            {
                throw McpToolException.NotFound(string.Format(Text("McpWhatOperation"), operationId), new { operationId });
            }
            var layers = Layers.Layers;
            var blockers = record.Groups.Where(g => !layers.Contains(g.Layer) || g.Layer.PPDData.IsGrouping || g.Layer.PPDData.LastDoneCommand != g.Group)
                .Select(g => g.Layer.Id)
                .Concat(record.Journal.Where(j => !j.CanUndo).Select(j => j.Target))
                .Distinct()
                .ToArray();
            if (record.Undone || blockers.Length > 0)
            {
                throw new McpToolException(ErrorCodes.NotUndoable, string.Format(Text("McpNotUndoable"), operationId), new { operationId, changedLater = blockers, undone = record.Undone });
            }
            foreach (var (layer, _) in record.Groups)
            {
                layer.PPDData.Undo();
            }
            for (int i = record.Journal.Count - 1; i >= 0; i--)
            {
                record.Journal[i].Undo();
            }
            record.Undone = true;
            AfterHistory();
            return new HistoryResult { Count = 1, Layers = record.LayerIds, Targets = [.. record.Journal.Select(j => j.Target).Distinct()] };
        }

        private static void AfterHistory()
        {
            UpdatePropertyDock();
            var sheet = Layers.SelectedPpdSheet;
            if (sheet != null)
            {
                Editor.ChangeAreaSelect(sheet.HasAreaSelection);
            }
            RefreshTimeline();
        }

        private static HistoryResult Result(int count, LayerViewModel layer)
        {
            return new HistoryResult
            {
                Count = count,
                Layers = [layer.Id],
                UndoCount = layer.PPDData.UndoCount,
                RedoCount = layer.PPDData.RedoCount,
            };
        }
    }

    internal enum SelectionMode
    {
        [JsonStringEnumMemberName("mark")]
        Mark,
        [JsonStringEnumMemberName("area")]
        Area,
        [JsonStringEnumMemberName("none")]
        None,
        [JsonStringEnumMemberName("step")]
        Step,
    }

    internal enum StepDirection
    {
        [JsonStringEnumMemberName("next")]
        Next,
        [JsonStringEnumMemberName("previous")]
        Previous,
    }

    internal enum StepScope
    {
        [JsonStringEnumMemberName("row")]
        Row,
        [JsonStringEnumMemberName("all")]
        All,
    }

    internal sealed class AreaInfo
    {
        [Description("Start time in seconds.")]
        public float From { get; init; }

        [Description("End time in seconds.")]
        public float To { get; init; }

        [Description("Selected rows (types), top to bottom in the timeline.")]
        public MarkType[] Types { get; init; }

        [Description("Number of marks in the area.")]
        public int Count { get; init; }
    }

    internal sealed class SelectionInfo
    {
        public LayerSummary Layer { get; init; }

        [Description("none, mark or area.")]
        public string Kind { get; init; }

        [Description("The selected mark (kind mark).")]
        public MarkDto Mark { get; init; }

        [Description("The area selection (kind area).")]
        public AreaInfo Area { get; init; }
    }

    internal sealed class SelectionSetArgs
    {
        [Description("Layer: index (0 = top) or id like \"L3\". Omit for the selected layer.")]
        public LayerRef Layer { get; set; }

        [JsonRequired]
        public SelectionMode Mode { get; set; }

        [Description("mode mark: the mark.")]
        public MarkRef Mark { get; set; }

        [Description("mode area: start time in seconds.")]
        public double? From { get; set; }

        [Description("mode area: end time in seconds.")]
        public double? To { get; set; }

        [Description("mode area: rows to select; the area spans from the first to the last of them in timeline order. Default: all rows.")]
        public MarkType[] Types { get; set; }

        [Description("mode step: next (default) or previous.")]
        public StepDirection Direction { get; set; }

        [Description("mode step: row (same type, default) or all (any type).")]
        public StepScope Scope { get; set; }

        [Description("Move the timeline to the selected mark.")]
        public bool? Seek { get; set; }

        [Description("Seconds within which a mark time matches when it is not exact (default 0.0005).")]
        public double? TimeTolerance { get; set; }
    }

    internal sealed class HistoryUndoArgs
    {
        [Description("Layer: index (0 = top) or id like \"L3\". Omit for the selected layer.")]
        public LayerRef Layer { get; set; }

        [Description("Number of steps (default 1).")]
        public int? Steps { get; set; }

        [Description("Revert this MCP operation (operationId of an earlier result) instead of the layer's last steps.")]
        public string OperationId { get; set; }
    }

    internal sealed class HistoryRedoArgs
    {
        [Description("Layer: index (0 = top) or id like \"L3\". Omit for the selected layer.")]
        public LayerRef Layer { get; set; }

        [Description("Number of steps (default 1).")]
        public int? Steps { get; set; }
    }

    internal sealed class HistoryResult
    {
        [Description("Steps undone or redone (1 for an operation).")]
        public int Count { get; init; }

        [Description("Ids of the layers that changed.")]
        public string[] Layers { get; init; }

        [Description("Docks reverted by operationId (events, lyrics, layers, ...).")]
        public string[] Targets { get; init; }

        [Description("Undo steps left on the layer.")]
        public int? UndoCount { get; init; }

        [Description("Redo steps on the layer.")]
        public int? RedoCount { get; init; }
    }
}
