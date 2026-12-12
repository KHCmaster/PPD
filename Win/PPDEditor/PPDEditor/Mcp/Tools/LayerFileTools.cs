using PPDEditor.Automation;
using PPDEditor.Command.PPDSheet;
using PPDEditor.ViewModels.Docks;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.Json.Serialization;
using static PPDEditor.Mcp.Tools.ToolSupport;

namespace PPDEditor.Mcp.Tools
{
    /// <summary>
    /// レイヤーをファイルで受け渡すツールです（layers_export、layers_import）。
    /// </summary>
    /// <remarks>
    /// 多くのマークを機械的に処理するときに、マークの JSON を引数や結果に入れずに済むようにする。形は LayerFile と Mcp/Schemas/LayerFile.schema.json。
    /// </remarks>
    internal static class LayerFileTools
    {
        const int MaxSkippedDetails = 20;

        const string FormatSummary =
            "File format (JSON Schema: resource " + McpResources.LayerFileSchemaUri + "): " +
            "{\"format\": \"ppdeditor-layer\", \"version\": 1, \"timeMode\": \"seconds\" or \"beats\", " +
            "\"layer\": {name, bpm, firstBeat, beatsPerBar, grid, displayWidth, color}, \"scope\": {from, to, types} (optional; the part of the layer the file holds), " +
            "\"marks\": [{type, time, endTime (holds), x, y, angle (degrees), id, parameters {key: string}, autoPlaced}]}. Unknown property names are errors. " +
            "autoPlaced (model version of marks the auto placement placed and nobody edited since) is written by layers_export and ignored by layers_import; " +
            "the parameter key __ap__ is reserved for the editor.";

        public static void Register(ToolRegistry registry)
        {
            registry.Add<LayersExportArgs, LayersExportResult>("layers_export", Toolsets.Core, "Write a layer to a file", ToolFlags.Destructive,
                "Write the marks and settings of a layer to a JSON file, for processing many marks with a program instead of reading them as tool results. " +
                "from/to (inclusive) and types limit the marks; they are written as the file's scope. timeMode \"beats\" writes beat numbers on the layer's grid. " +
                "Values are written so that layers_import gives back exactly the same marks (except autoPlaced, which import does not restore). path must be absolute; an existing file is replaced only with overwrite. " +
                FormatSummary,
                (call, args) => Export(args));
            registry.Add<LayersImportArgs, LayersImportResult>("layers_import", Toolsets.Core, "Read marks from a file", ToolFlags.Destructive,
                "Put the marks of a layer file (from layers_export or a program) on a layer as one undo step. " +
                "mode \"replace\" (default) first deletes the layer's marks in the file's scope (the whole layer when the file has no scope), so export, edit the file, import " +
                "changes exactly that part. mode \"merge\" keeps the layer's marks. onConflict decides what happens when another mark of the layer is in the way. " +
                "newLayer puts the marks on a new top layer with the file's settings. applySettings also changes the layer's bpm, firstBeat and other settings to the file's. " +
                "dryRun checks the file and returns the counts without changing anything. The result has counts only, not the marks. " +
                FormatSummary,
                (call, args) => Import(call, args));
        }

        #region 書き出す

        private static LayersExportResult Export(LayersExportArgs args)
        {
            args.CheckExtension();
            var path = FullPath(args.Path, "path");
            var layer = Refs.Layer(args.Layer);
            var sheet = layer.PPDData;
            if (args.From is double f && args.To is double t && f > t)
            {
                throw McpToolException.InvalidArgument(string.Format(Text("McpInvalidRange"), f, t));
            }
            var settings = Settings(layer);
            BeatGrid? grid = null;
            if (args.TimeMode == TimeMode.Beats)
            {
                if (!(sheet.BPM > 0))
                {
                    throw McpToolException.InvalidArgument(string.Format(Text("McpInvalidBpm"), sheet.BPM));
                }
                grid = BeatGrid.OfEditor(settings.Bpm.Value, settings.FirstBeat.Value);
            }
            var types = args.Types == null || args.Types.Length == 0 ? null : args.Types.Distinct().ToArray();
            var scope = args.From == null && args.To == null && types == null ? null : new LayerFileScope { From = args.From, To = args.To, Types = types };
            double? Seconds(double? value)
            {
                return value is double v && grid is BeatGrid g ? g.ToSeconds(v) : value;
            }
            var from = Seconds(args.From);
            var to = Seconds(args.To);
            var marks = Enumerable.Range(0, sheet.Data.Length)
                .SelectMany(type => sheet.Data[type].Values)
                .Where(m => LayerFile.InScope(Refs.TypeOf(m), m.Time, from, to, types, LayerFile.ScopeToleranceSeconds))
                .OrderBy(m => m.Time).ThenBy(m => (int)m.Type)
                .Select(ToChartMark)
                .ToArray();
            var document = LayerFile.Create(settings, args.TimeMode, scope, marks);
            using var buffer = new MemoryStream();
            LayerFile.Write(buffer, document);
            try
            {
                var directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }
                using var file = new FileStream(path, args.Overwrite == true ? FileMode.Create : FileMode.CreateNew, FileAccess.Write);
                buffer.Position = 0;
                buffer.CopyTo(file);
            }
            catch (IOException) when (args.Overwrite != true && File.Exists(path))
            {
                throw McpToolException.InvalidArgument(string.Format(Text("McpAlreadyExists"), path), new { path });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw new McpToolException(ErrorCodes.IoError, e.Message, new { path });
            }
            return new LayersExportResult
            {
                Path = path,
                Layer = Refs.Summary(layer),
                Count = marks.Length,
                Bytes = buffer.Length,
                TimeMode = args.TimeMode,
                Scope = scope,
            };
        }

        private static LayerFileSettings Settings(LayerViewModel layer)
        {
            var sheet = layer.PPDData;
            var bpm = sheet.BPM;
            return new LayerFileSettings
            {
                Name = layer.DisplayName,
                Bpm = bpm > 0 ? LayerFile.Shortest(bpm, value => (float)value == bpm) : null,
                FirstBeat = bpm > 0 ? LayerFile.FirstBeatOf(bpm, sheet.BPMStart) : null,
                BeatsPerBar = BeatsPerBar(sheet.BeatType),
                Grid = ToGrid(sheet.DisplayMode),
                DisplayWidth = sheet.DisplayWidth,
                Color = ColorText(layer.MarkColor),
            };
        }

        private static ChartMark ToChartMark(Mark mark)
        {
            // 自動配置の印はパラメーターに入れず、autoPlaced で見せる（読み込むときは使わない）
            return new ChartMark(Refs.TypeOf(mark), mark.Time, mark is ExMark hold ? hold.EndTime : null, mark.Position.X, mark.Position.Y, mark.Rotation, mark.ID,
                [.. AutoPlacementFlag.Visible(mark.Parameters)], mark[AutoPlacementFlag.Key]);
        }

        #endregion

        #region 読み込む

        private static LayersImportResult Import(ToolCall call, LayersImportArgs args)
        {
            var path = FullPath(args.Path, "path");
            var document = ReadFile(path);
            var newLayer = args.NewLayer == true;
            if (newLayer && args.Layer != null)
            {
                throw McpToolException.InvalidArgument(Text("McpLayerOrNewLayer"));
            }
            var target = newLayer ? null : Refs.Layer(args.Layer);
            var applySettings = newLayer || args.ApplySettings == true;
            var fileSettings = document.Layer;

            // 拍は、ファイルの bpm と firstBeat で秒にする（ないものはレイヤーの値）
            BeatGrid? grid = null;
            if (document.TimeMode == TimeMode.Beats)
            {
                var bpm = fileSettings?.Bpm ?? (target != null && target.PPDData.BPM > 0 ? (double?)target.PPDData.BPM : null);
                var firstBeat = fileSettings?.FirstBeat ?? (target == null ? null : (double?)TimingService.GetOffsetSeconds(target.PPDData.BPM, target.PPDData.BPMStart));
                if (bpm == null || firstBeat == null)
                {
                    throw McpToolException.InvalidArgument(string.Format(Text("McpRequired"), bpm == null ? "layer.bpm" : "layer.firstBeat"));
                }
                grid = BeatGrid.OfEditor(bpm.Value, firstBeat.Value);
                if (!applySettings && target != null && GridDiffers(grid.Value, target.PPDData))
                {
                    call.Messages.Add(Text("McpLayerFileGridDiffers"));
                }
            }
            var marks = LayerFile.ToChartMarks(document, grid);
            var (from, to, types) = LayerFile.ScopeSeconds(document, grid);
            var replace = args.Mode == ImportMode.Replace;
            var renumber = args.Ids == IdMode.Renumber;

            // 置き換えで消すマークと、ほかのマークとの重なりを先に決める（途中で失敗しないように）
            var removed = new HashSet<Mark>();
            var replaced = new HashSet<Mark>();
            var skipped = new List<SkippedMark>();
            var skip = new bool[marks.Length];
            if (target != null)
            {
                var sheet = target.PPDData;
                if (replace)
                {
                    for (int type = 0; type < sheet.Data.Length; type++)
                    {
                        foreach (var mark in sheet.Data[type].Values)
                        {
                            if (LayerFile.InScope((MarkType)type, mark.Time, from, to, types, LayerFile.ScopeToleranceSeconds))
                            {
                                removed.Add(mark);
                            }
                        }
                    }
                }
                var remaining = Enumerable.Range(0, sheet.Data.Length).Select(type => sheet.Data[type].Values.Where(m => !removed.Contains(m)).ToList()).ToArray();
                for (int i = 0; i < marks.Length; i++)
                {
                    var mark = marks[i];
                    var conflicts = Conflicts(remaining[(int)mark.Type], mark.Time, mark.EndTime);
                    if (conflicts.Count == 0)
                    {
                        continue;
                    }
                    switch (args.OnConflict)
                    {
                        case ConflictMode.Skip:
                            skip[i] = true;
                            skipped.Add(new SkippedMark { Index = i, Type = mark.Type, Time = mark.Time, Reason = "conflict" });
                            break;
                        case ConflictMode.Replace:
                            replaced.UnionWith(conflicts);
                            break;
                        default:
                            throw McpToolException.InvalidArgument(string.Format(Text("McpMarkConflict"), mark.Time, mark.Type),
                                new { code = "conflict", layer = target.Id, index = i, type = mark.Type, time = mark.Time, conflicts = conflicts.Select(m => Refs.Key(target, m)).ToArray() });
                    }
                }
            }
            var result = new LayersImportResult
            {
                Layer = target == null ? null : Refs.Summary(target),
                Removed = removed.Count,
                Replaced = replaced.Count,
                Added = marks.Length - skipped.Count,
                Skipped = skipped.Count,
                SkippedMarks = skipped.Count == 0 ? null : [.. skipped.Take(MaxSkippedDetails)],
            };
            if (args.DryRun == true)
            {
                result.DryRun = true;
                return result;
            }

            var layers = Layers;
            var layer = target;
            if (newLayer)
            {
                var name = !string.IsNullOrWhiteSpace(args.Name) ? args.Name : !string.IsNullOrWhiteSpace(fileSettings?.Name) ? fileSettings.Name : layers.Texts["LMLayer"] + layers.DisplayLayers.Count;
                layer = layers.AddNewLayer(name, null);
                Operation(call).AddJournal(new CheckedJournalEntry("layers", () => layers.Layers.Contains(layer) && layers.Layers.Length > 1, () => layers.DeleteWithoutConfirm(layer)));
                MarkChartChanged();
            }
            var target2 = layer.PPDData;
            var operation = Operation(call);
            operation.Touch(layer);
            var toDelete = removed.Concat(replaced).ToArray();
            if (toDelete.Length > 0)
            {
                target2.DeleteMarks(toDelete);
            }
            var added = new List<Mark>(marks.Length);
            var explicitId = false;
            for (int i = 0; i < marks.Length; i++)
            {
                if (skip[i])
                {
                    continue;
                }
                var mark = marks[i];
                var id = renumber ? 0 : mark.Id;
                var spec = new MarkTools.MarkSpec((int)mark.Type, mark.Time, mark.EndTime, mark.X, mark.Y, mark.Rotation, id, mark.Parameters);
                var placed = MarkTools.AddMark(target2, spec, false)
                    ?? throw McpToolException.InvalidArgument(string.Format(Text("McpMarkConflict"), mark.Time, mark.Type), new { code = "conflict", index = i, type = mark.Type, time = mark.Time });
                if (renumber && mark.Id != 0 && placed.ID == 0)
                {
                    target2.AssignID(placed);
                }
                explicitId |= id != 0;
                added.Add(placed);
            }
            if (explicitId)
            {
                WindowUtility.LayerManager.CalculateMaxID();
            }
            if (applySettings && fileSettings != null)
            {
                var settingsArgs = new LayerSettingsArgs
                {
                    Color = fileSettings.Color,
                    Bpm = fileSettings.Bpm,
                    FirstBeat = fileSettings.FirstBeat,
                    DisplayWidth = fileSettings.DisplayWidth,
                    Grid = fileSettings.Grid,
                    BeatsPerBar = fileSettings.BeatsPerBar,
                };
                result.SettingsChanged = LayerTools.ChangeSettings(call, layer, settingsArgs);
            }
            MarkTools.WarnPlacement(call, target2, added, marks.Where((m, i) => !skip[i] && MarkTools.Outside(m.X, m.Y)).Count());
            if (!renumber)
            {
                WarnDuplicateIds(call, added);
            }
            result.Layer = Refs.Summary(layer);
            return result;
        }

        private static LayerFileDocument ReadFile(string path)
        {
            if (!File.Exists(path))
            {
                throw McpToolException.NotFound(path, new { path });
            }
            try
            {
                var length = new FileInfo(path).Length;
                if (length > LayerFile.MaxBytes)
                {
                    throw McpToolException.InvalidArgument(string.Format(Text("McpLayerFileTooLarge"), path, length / (1024 * 1024), LayerFile.MaxBytes / (1024 * 1024)));
                }
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                return LayerFile.Read(stream);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw new McpToolException(ErrorCodes.IoError, e.Message, new { path });
            }
        }

        private static bool GridDiffers(BeatGrid grid, PPDSheet sheet)
        {
            return grid.Bpm != sheet.BPM || grid.FirstBeat != TimingService.GetOffsetSeconds(sheet.BPM, sheet.BPMStart);
        }

        /// <summary>
        /// その種類のマーク（時間の順）のうち、<paramref name="time"/> に置くと重なるものを返します（MarkTools.FindConflicts と同じ決め方を、二分探索で）。
        /// </summary>
        private static List<Mark> Conflicts(List<Mark> row, float time, float? endTime)
        {
            var found = new List<Mark>();
            int low = 0, high = row.Count;
            while (low < high)
            {
                var middle = (low + high) / 2;
                if (row[middle].Time < time)
                {
                    low = middle + 1;
                }
                else
                {
                    high = middle;
                }
            }
            // 前のマークがホールドで、その中に入る
            if (low > 0 && row[low - 1] is ExMark hold && time <= hold.EndTime)
            {
                found.Add(row[low - 1]);
            }
            // 同じ時間か、置くホールドの中に始まりがある
            var end = endTime ?? time;
            for (int i = low; i < row.Count && row[i].Time <= end; i++)
            {
                found.Add(row[i]);
            }
            return found;
        }

        // 置いたマークの ID を、ほかのマークも使っていたら知らせる（スクリプトが ID でマークを探すので）
        private static void WarnDuplicateIds(ToolCall call, List<Mark> added)
        {
            var ids = added.Where(m => m.ID != 0).Select(m => m.ID).ToHashSet();
            if (ids.Count == 0)
            {
                return;
            }
            var mine = added.ToHashSet();
            var used = new HashSet<uint>();
            foreach (var layer in Layers.Layers)
            {
                foreach (var row in layer.PPDData.Data)
                {
                    foreach (var mark in row.Values)
                    {
                        if (mark.ID != 0 && !mine.Contains(mark) && ids.Contains(mark.ID))
                        {
                            used.Add(mark.ID);
                        }
                    }
                }
            }
            var count = added.Count(m => used.Contains(m.ID));
            if (count > 0)
            {
                call.Messages.Add(string.Format(Text("McpDuplicateIds"), count));
            }
        }

        #endregion
    }

    /// <summary>
    /// 読み込みの仕方です。
    /// </summary>
    internal enum ImportMode
    {
        [JsonStringEnumMemberName("replace")]
        Replace,
        [JsonStringEnumMemberName("merge")]
        Merge,
    }

    /// <summary>
    /// 読み込むマークの ID の扱いです。
    /// </summary>
    internal enum IdMode
    {
        [JsonStringEnumMemberName("keep")]
        Keep,
        [JsonStringEnumMemberName("renumber")]
        Renumber,
    }

    internal sealed class LayersExportArgs : IMcpPathArgs
    {
        public IEnumerable<McpPathRequest> GetPaths()
        {
            CheckExtension();
            yield return new("path", Path, McpPathKind.WriteFile);
        }

        /// <summary>
        /// 拡張子が .json であることを確かめます（ほかの種類のファイル、たとえば実行できるファイルを書かせないため）。
        /// </summary>
        public void CheckExtension()
        {
            if (!string.IsNullOrWhiteSpace(Path) && !Path.TrimEnd('.', ' ').EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            {
                throw McpToolException.InvalidArgument(string.Format(McpToolException.Text("McpExtensionRequired"), ".json", Path), new { path = Path });
            }
        }

        [JsonRequired]
        [Description("Absolute path of the file to write. The extension must be .json. Missing folders are created.")]
        public string Path { get; set; }

        [Description("Layer: index (0 = top) or id like \"L3\". Omit for the selected layer.")]
        public LayerRef Layer { get; set; }

        [Description("Only marks that start at or after this time (seconds, or beats with timeMode beats).")]
        public double? From { get; set; }

        [Description("Only marks that start at or before this time.")]
        public double? To { get; set; }

        [Description("Only these mark types.")]
        public MarkType[] Types { get; set; }

        [Description("Unit of the times in the file: seconds (default) or beats on the layer's grid.")]
        public TimeMode TimeMode { get; set; }

        [Description("Replace an existing file.")]
        public bool? Overwrite { get; set; }
    }

    internal sealed class LayersExportResult
    {
        public string Path { get; init; }

        public LayerSummary Layer { get; init; }

        [Description("Number of marks written.")]
        public int Count { get; init; }

        [Description("Size of the file in bytes.")]
        public long Bytes { get; init; }

        public TimeMode TimeMode { get; init; }

        [Description("Scope written to the file. Absent when the file holds the whole layer.")]
        public LayerFileScope Scope { get; init; }
    }

    internal sealed class LayersImportArgs : IMcpPathArgs
    {
        public IEnumerable<McpPathRequest> GetPaths()
        {
            yield return new("path", Path, McpPathKind.Read);
        }

        [JsonRequired]
        [Description("Absolute path of the layer file.")]
        public string Path { get; set; }

        [Description("Layer to change: index (0 = top) or id like \"L3\". Omit for the selected layer.")]
        public LayerRef Layer { get; set; }

        [Description("Put the marks on a new top layer with the file's settings, instead of an existing layer.")]
        public bool? NewLayer { get; set; }

        [Description("newLayer: name of the new layer (default: the file's layer.name).")]
        public string Name { get; set; }

        [Description("replace (default): delete the layer's marks in the file's scope first. merge: keep them.")]
        public ImportMode Mode { get; set; }

        [Description("When another mark of the layer is at the same place: error (default; nothing changes), replace (delete it), skip (leave out the file's mark).")]
        public ConflictMode OnConflict { get; set; }

        [Description("Also change the layer's settings (bpm, firstBeat, beatsPerBar, grid, displayWidth, color) to the file's. Always on with newLayer.")]
        public bool? ApplySettings { get; set; }

        [Description("keep (default): use the IDs in the file. renumber: give marks that have an ID a new one (use it when the file came from another layer, so IDs are not shared).")]
        public IdMode Ids { get; set; }

        [Description("Check the file and return the counts without changing anything.")]
        public bool? DryRun { get; set; }
    }

    internal sealed class LayersImportResult : EditResult
    {
        [Description("The layer that was changed or created (absent in a dry run with newLayer).")]
        public LayerSummary Layer { get; set; }

        [Description("Marks deleted because they were in the file's scope (mode replace).")]
        public int Removed { get; set; }

        [Description("Other marks deleted because they were in the way (onConflict replace).")]
        public int Replaced { get; set; }

        [Description("Marks added from the file.")]
        public int Added { get; set; }

        [Description("Marks of the file left out (onConflict skip).")]
        public int Skipped { get; set; }

        [Description("The first left-out marks (index in the file's marks).")]
        public SkippedMark[] SkippedMarks { get; set; }

        [Description("Whether the layer's settings changed (applySettings or newLayer).")]
        public bool? SettingsChanged { get; set; }

        [Description("true when nothing was changed because of dryRun.")]
        public bool? DryRun { get; set; }
    }
}
