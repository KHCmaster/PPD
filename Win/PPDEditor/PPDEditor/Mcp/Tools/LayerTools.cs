using PPDEditor.Automation;
using PPDEditor.ViewModels.Docks;
using System.ComponentModel;
using System.Linq;
using System.Text.Json.Serialization;
using static PPDEditor.Mcp.Tools.ToolSupport;

namespace PPDEditor.Mcp.Tools
{
    /// <summary>
    /// レイヤーのツールです（layers_*）。
    /// </summary>
    internal static class LayerTools
    {
        public static void Register(ToolRegistry registry)
        {
            registry.Add<NoArgs, LayersListResult>("layers_list", Toolsets.Core, "List layers", ToolFlags.ReadOnly,
                "List the layers from the top of the Layer dock: index, id, name, visibility, mark color, BPM, firstBeat (seconds of beat 0) and BPM offset, display width, grid, beats per bar, mark count, whether selected, and the undo/redo counts.",
                (call, args) => List());
            registry.Add<LayersAddArgs, LayerEditResult>("layers_add", Toolsets.Core, "Add a layer", ToolFlags.None,
                "Add an empty layer (UI: Layer dock > New). Settings default to the current toolbar values. Set the beat grid with bpm and firstBeat (seconds of beat 0, e.g. from audio_analyze). " +
                "The editor cannot undo this; history_undo with the operationId can.",
                (call, args) => Add(call, args));
            registry.Add<LayersUpdateArgs, LayerEditResult>("layers_update", Toolsets.Core, "Change a layer", ToolFlags.Idempotent,
                "Change a layer's name, visibility, mark color, BPM, firstBeat (seconds of beat 0) or BPM offset, display width, grid or beats per bar. Only the given values change; " +
                "changing only bpm keeps firstBeat. The grid, snap and timeMode beats use these values. The editor cannot undo this; history_undo with the operationId can.",
                (call, args) => Update(call, args));
            registry.Add<LayerArgs, LayerEditResult>("layers_delete", Toolsets.Core, "Delete a layer", ToolFlags.Destructive,
                "Delete a layer and its marks (UI: Layer dock > Delete, without the confirmation). The last layer cannot be deleted. history_undo with the operationId restores it.",
                (call, args) => Delete(call, args));
            registry.Add<LayersDuplicateArgs, LayerEditResult>("layers_duplicate", Toolsets.Core, "Duplicate a layer", ToolFlags.None,
                "Copy a layer with its marks and settings; the copy is placed right above it (UI: Layer dock > Duplicate).",
                (call, args) => Duplicate(call, args));
            registry.Add<LayersMoveArgs, LayerEditResult>("layers_move", Toolsets.Core, "Move a layer", ToolFlags.None,
                "Move a layer to another position in the Layer dock (0 = top). Upper layers are drawn on top.",
                (call, args) => Move(call, args));
            registry.Add<LayerArgs, LayerSelectResult>("layers_select", Toolsets.Core, "Select a layer", ToolFlags.Idempotent,
                "Select the layer that the user edits (UI: click the layer). Tools that omit layer use the selected layer.",
                (call, args) => Select(args));
        }

        private static LayersListResult List()
        {
            var layers = Layers;
            return new LayersListResult
            {
                Layers = [.. layers.DisplayLayers.Select(Info)],
                SelectedId = layers.SelectedLayer?.Id,
            };
        }

        public static LayerInfo Info(LayerViewModel layer)
        {
            var sheet = layer.PPDData;
            return new LayerInfo
            {
                Index = Refs.IndexOf(layer),
                Id = layer.Id,
                Name = layer.DisplayName,
                Visible = layer.DisplayVisible,
                Color = ColorText(layer.MarkColor),
                Bpm = sheet.BPM,
                BpmOffset = sheet.BPMStart,
                FirstBeat = System.Math.Round(TimingService.GetOffsetSeconds(sheet.BPM, sheet.BPMStart), 6),
                DisplayWidth = sheet.DisplayWidth,
                Grid = ToGrid(sheet.DisplayMode),
                BeatsPerBar = BeatsPerBar(sheet.BeatType),
                MarkCount = sheet.Data.Sum(row => row.Count),
                Selected = layer.IsSelected,
                UndoCount = sheet.UndoCount,
                RedoCount = sheet.RedoCount,
            };
        }

        private static LayerEditResult Add(ToolCall call, LayersAddArgs args)
        {
            var layers = Layers;
            var name = string.IsNullOrWhiteSpace(args.Name) ? layers.Texts["LMLayer"] + layers.DisplayLayers.Count : args.Name;
            int? index = args.Index;
            if (index == null && args.AboveSelected == true && layers.SelectedLayer != null)
            {
                index = Refs.IndexOf(layers.SelectedLayer);
            }
            if (index is int i && (i < 0 || i > layers.DisplayLayers.Count))
            {
                throw McpToolException.InvalidArgument(string.Format(Text("McpOutOfRange"), "index", 0, layers.DisplayLayers.Count));
            }
            var layer = layers.AddNewLayer(name, index);
            ApplySettings(layer, args);
            if (args.Select == true)
            {
                layers.SelectLayer(layer);
            }
            Operation(call).AddJournal(new CheckedJournalEntry("layers",
                () => layers.Layers.Contains(layer) && layer.PPDData.Data.All(row => row.Count == 0) && layers.Layers.Length > 1,
                () => layers.DeleteWithoutConfirm(layer)));
            MarkChartChanged();
            return new LayerEditResult { Layer = Info(layer) };
        }

        private static LayerEditResult Update(ToolCall call, LayersUpdateArgs args)
        {
            var layer = Refs.Layer(args.Layer);
            ChangeSettings(call, layer, args, args.Name, args.Visible);
            return new LayerEditResult { Layer = Info(layer) };
        }

        /// <summary>
        /// レイヤーの設定を変え、history_undo で戻せるように記録します。
        /// </summary>
        /// <returns>何か変わったか。</returns>
        public static bool ChangeSettings(ToolCall call, LayerViewModel layer, LayerSettingsArgs args, string name = null, bool? visible = null)
        {
            var before = Snapshot(layer);
            ApplySettings(layer, args);
            if (name != null)
            {
                name = name.Trim().Length == 0 ? "no text" : name;
                layer.DisplayName = name;
                layer.PPDData.DisplayName = name;
            }
            if (visible is bool value)
            {
                layer.DisplayVisible = value;
            }
            var after = Snapshot(layer);
            if (after.Equals(before))
            {
                return false;
            }
            Operation(call).AddJournal(new CheckedJournalEntry("layers",
                () => Layers.Layers.Contains(layer) && Snapshot(layer).Equals(after),
                () => Restore(layer, before)));
            MarkChartChanged();
            RefreshTimeline();
            return true;
        }

        private static void ApplySettings(LayerViewModel layer, LayerSettingsArgs args)
        {
            var sheet = layer.PPDData;
            if (args.BpmOffset != null && args.FirstBeat != null)
            {
                throw McpToolException.InvalidArgument(Text("McpBpmOffsetOrFirstBeat"));
            }
            if (args.FirstBeat is double first && (double.IsNaN(first) || double.IsInfinity(first)))
            {
                throw McpToolException.InvalidArgument(string.Format(Text("McpOutOfRange"), "firstBeat", "-∞", "∞"));
            }
            if (args.Color != null)
            {
                layer.MarkColor = ParseColor(args.Color);
            }
            // BPM だけを変えたときは、拍の 0 の位置（秒）を変えない（BPM のずれは BPM で割るので、そのままだと拍の位置が動く）
            var firstBeat = args.FirstBeat ?? TimingService.GetOffsetSeconds(sheet.BPM, sheet.BPMStart);
            if (args.Bpm is double bpm)
            {
                if (!(bpm > 0 && bpm < 10000))
                {
                    throw McpToolException.InvalidArgument(string.Format(Text("McpInvalidBpm"), bpm));
                }
                layer.BPM = layer.Texts["LMBPM"] + " " + (float)bpm;
                sheet.BPM = (float)bpm;
            }
            if (args.BpmOffset is double offset)
            {
                sheet.BPMStart = (float)offset;
            }
            else if (args.FirstBeat != null || args.Bpm != null)
            {
                sheet.BPMStart = (float)TimingService.ToBpmOffset(firstBeat, sheet.BPM);
            }
            if (args.DisplayWidth is int width)
            {
                if (width < 1)
                {
                    throw McpToolException.InvalidArgument(string.Format(Text("McpOutOfRange"), "displayWidth", 1, int.MaxValue));
                }
                sheet.DisplayWidth = width;
            }
            if (args.Grid is GridDivision grid)
            {
                sheet.DisplayMode = ToLineMode(grid);
            }
            if (args.BeatsPerBar is int beats)
            {
                sheet.BeatType = ToBeatType(beats);
            }
        }

        private sealed record LayerState(string Name, bool Visible, System.Drawing.Color Color, string BpmText, float Bpm, float BpmOffset, int DisplayWidth,
            DisplayLineMode Mode, DisplayBeatType BeatType);

        private static LayerState Snapshot(LayerViewModel layer)
        {
            var sheet = layer.PPDData;
            return new LayerState(layer.DisplayName, layer.DisplayVisible, layer.MarkColor, layer.BPM, sheet.BPM, sheet.BPMStart, sheet.DisplayWidth, sheet.DisplayMode, sheet.BeatType);
        }

        private static void Restore(LayerViewModel layer, LayerState state)
        {
            var sheet = layer.PPDData;
            layer.DisplayName = state.Name;
            sheet.DisplayName = state.Name;
            layer.DisplayVisible = state.Visible;
            layer.MarkColor = state.Color;
            layer.BPM = state.BpmText;
            sheet.BPM = state.Bpm;
            sheet.BPMStart = state.BpmOffset;
            sheet.DisplayWidth = state.DisplayWidth;
            sheet.DisplayMode = state.Mode;
            sheet.BeatType = state.BeatType;
            RefreshTimeline();
        }

        private static LayerEditResult Delete(ToolCall call, LayerArgs args)
        {
            var layers = Layers;
            var layer = Refs.Layer(args.Layer);
            if (layers.Layers.Length <= 1)
            {
                throw McpToolException.InvalidArgument(Text("McpLastLayer"));
            }
            var info = Info(layer);
            var saveIndex = System.Array.IndexOf(layers.Layers, layer);
            var wasSelected = layer.IsSelected;
            layers.DeleteWithoutConfirm(layer);
            Operation(call).AddJournal(new CheckedJournalEntry("layers", () => !layers.Layers.Contains(layer), () =>
            {
                layers.Restore(layer, saveIndex);
                if (wasSelected)
                {
                    layers.SelectLayer(layer);
                }
            }, 64 + info.MarkCount * 64L));
            MarkChartChanged();
            return new LayerEditResult { Layer = info };
        }

        private static LayerEditResult Duplicate(ToolCall call, LayersDuplicateArgs args)
        {
            var layers = Layers;
            var source = Refs.Layer(args.Layer);
            var layer = layers.DuplicateLayer(source);
            if (!string.IsNullOrWhiteSpace(args.Name))
            {
                layer.DisplayName = args.Name;
                layer.PPDData.DisplayName = args.Name;
            }
            var undoCount = layer.PPDData.UndoCount;
            Operation(call).AddJournal(new CheckedJournalEntry("layers",
                () => layers.Layers.Contains(layer) && layer.PPDData.UndoCount == undoCount && layers.Layers.Length > 1,
                () => layers.DeleteWithoutConfirm(layer)));
            MarkChartChanged();
            return new LayerEditResult { Layer = Info(layer) };
        }

        private static LayerEditResult Move(ToolCall call, LayersMoveArgs args)
        {
            var layers = Layers;
            var layer = Refs.Layer(args.Layer);
            var count = layers.DisplayLayers.Count;
            if (args.ToIndex < 0 || args.ToIndex >= count)
            {
                throw McpToolException.InvalidArgument(string.Format(Text("McpOutOfRange"), "toIndex", 0, count - 1));
            }
            var from = Refs.IndexOf(layer);
            if (MoveTo(layer, args.ToIndex))
            {
                Operation(call).AddJournal(new CheckedJournalEntry("layers",
                    () => layers.Layers.Contains(layer) && Refs.IndexOf(layer) == args.ToIndex && layers.DisplayLayers.Count == count,
                    () => MoveTo(layer, from)));
                MarkChartChanged();
            }
            return new LayerEditResult { Layer = Info(layer) };
        }

        /// <summary>
        /// レイヤーを、レイヤーのドックで上から <paramref name="index"/> 番目に移します。
        /// </summary>
        private static bool MoveTo(LayerViewModel layer, int index)
        {
            var layers = Layers;
            var count = layers.DisplayLayers.Count;
            var current = Refs.IndexOf(layer);
            if (current == index)
            {
                return false;
            }
            // MoveLayer は行の間の番号（0 がいちばん上の行の上）を受け取る
            layers.MoveLayer(layer, index < current ? index : index + 1);
            RefreshTimeline();
            return count > 0;
        }

        private static LayerSelectResult Select(LayerArgs args)
        {
            var layer = Refs.Layer(args.Layer);
            Layers.SelectLayer(layer);
            RefreshTimeline();
            return new LayerSelectResult { Layer = Refs.Summary(layer) };
        }
    }

    internal sealed class LayerInfo
    {
        [Description("Index from the top of the Layer dock (0 = top).")]
        public int Index { get; init; }

        [Description("Layer id. Stays the same while the editor runs.")]
        public string Id { get; init; }

        public string Name { get; init; }

        [Description("Whether the layer is shown (hidden layers are not played or saved into the chart).")]
        public bool Visible { get; init; }

        [Description("Mark color on the timeline (#RRGGBB).")]
        public string Color { get; init; }

        public float Bpm { get; init; }

        [Description("BPM offset in the editor's unit: beat 0 is at 60 * bpmOffset / bpm^2 seconds (firstBeat).")]
        public float BpmOffset { get; init; }

        [Description("Time in seconds of beat 0, where the grid starts.")]
        public double FirstBeat { get; init; }

        [Description("Timeline width of one beat in pixels.")]
        public int DisplayWidth { get; init; }

        [Description("Grid division of the timeline (used by snap).")]
        public GridDivision Grid { get; init; }

        [Description("Beats per bar (2-5).")]
        public int BeatsPerBar { get; init; }

        public int MarkCount { get; init; }

        [Description("Whether this is the selected layer.")]
        public bool Selected { get; init; }

        [Description("Undo steps available (Ctrl+Z) on this layer.")]
        public int UndoCount { get; init; }

        public int RedoCount { get; init; }
    }

    internal sealed class LayersListResult
    {
        [Description("Layers from the top of the Layer dock.")]
        public LayerInfo[] Layers { get; init; }

        [Description("Id of the selected layer.")]
        public string SelectedId { get; init; }
    }

    internal class LayerSettingsArgs
    {
        [Description("Mark color on the timeline (#RRGGBB).")]
        public string Color { get; set; }

        public double? Bpm { get; set; }

        [Description("BPM offset in the editor's unit (the toolbar's BPM offset): beat 0 is at 60 * bpmOffset / bpm^2 seconds. Prefer firstBeat.")]
        public double? BpmOffset { get; set; }

        [Description("Time in seconds of beat 0 (sets bpmOffset to firstBeat * bpm^2 / 60). Give this or bpmOffset, not both.")]
        public double? FirstBeat { get; set; }

        [Description("Timeline width of one beat in pixels.")]
        public int? DisplayWidth { get; set; }

        [Description("Grid division of the timeline.")]
        public GridDivision? Grid { get; set; }

        [Description("Beats per bar (2-5).")]
        public int? BeatsPerBar { get; set; }
    }

    internal sealed class LayersAddArgs : LayerSettingsArgs
    {
        [Description("Layer name. Default: \"Layer\" + number.")]
        public string Name { get; set; }

        [Description("Position in the Layer dock (0 = top). Default: top.")]
        public int? Index { get; set; }

        [Description("Put the new layer right above the selected layer (when index is omitted).")]
        public bool? AboveSelected { get; set; }

        [Description("Select the new layer.")]
        public bool? Select { get; set; }
    }

    internal sealed class LayersUpdateArgs : LayerSettingsArgs
    {
        [Description("Layer: index (0 = top) or id like \"L3\". Omit for the selected layer.")]
        public LayerRef Layer { get; set; }

        public string Name { get; set; }

        [Description("Show or hide the layer.")]
        public bool? Visible { get; set; }
    }

    internal sealed class LayersDuplicateArgs
    {
        [Description("Layer to copy: index (0 = top) or id like \"L3\". Omit for the selected layer.")]
        public LayerRef Layer { get; set; }

        [Description("Name of the copy. Default: the name + \" copy\".")]
        public string Name { get; set; }
    }

    internal sealed class LayersMoveArgs
    {
        [Description("Layer: index (0 = top) or id like \"L3\". Omit for the selected layer.")]
        public LayerRef Layer { get; set; }

        [Description("New position in the Layer dock (0 = top).")]
        [JsonRequired]
        public int ToIndex { get; set; }
    }

    internal sealed class LayerEditResult : EditResult
    {
        public LayerInfo Layer { get; set; }
    }

    internal sealed class LayerSelectResult
    {
        public LayerSummary Layer { get; set; }
    }
}
