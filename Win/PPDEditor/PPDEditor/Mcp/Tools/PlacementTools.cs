using BezierCaliculator;
using PPDEditor.Models;
using PPDEditor.ViewModels;
using PPDEditor.ViewModels.Docks;
using PPDPlacement;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using static PPDEditor.Mcp.Tools.ToolSupport;
using PointF = System.Drawing.PointF;

namespace PPDEditor.Mcp.Tools
{
    /// <summary>
    /// 位置と角度（posdat）、ジオメトリ（曲線に並べる）、自動配置のツールです。
    /// </summary>
    internal static class PlacementTools
    {
        const string PosAndAngleDir = "posdat";
        // ジオメトリのキャンバスでは、ゲームの画面（800x450）を半分の大きさで (100, 50) に描く
        const float CanvasLeft = 100;
        const float CanvasTop = 50;

        public static void Register(ToolRegistry registry)
        {
            registry.Add<NoArgs, PosAngleListResult>("posangle_list", Toolsets.Chart, "List position patterns", ToolFlags.ReadOnly | ToolFlags.NoProject,
                "List the saved position and angle patterns (PosAndAngle dock, posdat folder) and the dock's symmetry settings.",
                (call, args) => ListPosAngle());
            registry.Add<PosAngleApplyArgs, PosAngleApplyResult>("posangle_apply", Toolsets.Chart, "Apply a position pattern", ToolFlags.None,
                "Set the positions (and angles) of a saved pattern on a layer's marks in time order: after_selection starts at the selected mark, before_selection " +
                "goes backward from it, in_area_forward / in_area_backward use the marks in the selected range. symmetry mirrors the pattern by a point or a line.",
                (call, args) => ApplyPosAngle(call, args));
            registry.Add<PosAngleManageArgs, PosAngleListResult>("posangle_manage", Toolsets.Chart, "Manage position patterns", ToolFlags.Destructive | ToolFlags.NoProject,
                "action save: save the positions (and angles with withAngle) of the marks chosen by where as pattern name. delete: delete pattern name. reload: re-read the folder.",
                (call, args) => ManagePosAngle(args));

            registry.Add<NoArgs, GeometryResult>("geometry_get", Toolsets.Chart, "Get the geometry curve", ToolFlags.ReadOnly,
                "Get the Geometry dock: the Bezier curve (points in game coordinates, 800x450), spacing and angle modes, grid, and where geometry_apply would put " +
                "the selected range's marks of the selected layer.",
                (call, args) => GetGeometry());
            registry.Add<GeometrySetArgs, GeometryResult>("geometry_set", Toolsets.Chart, "Change the geometry curve", ToolFlags.None,
                "Change the Geometry dock: points replaces the curve; action generate makes a circle (or a polygon with polygonCount), clear / undo / redo edit the curve, " +
                "start_transform / end_transform / reset_transform control the transform mode, delete removes the point selected in the dock. " +
                "Also sets intervalMode, angleMode, fixedDistance, grid and applyMoved.",
                (call, args) => SetGeometry(args));
            registry.Add<LayerArgs, PosAngleApplyResult>("geometry_apply", Toolsets.Chart, "Place marks along the curve", ToolFlags.None,
                "Move the marks in a layer's selected range onto the geometry curve (and turn them along it unless angleMode is none), like the dock's Apply.",
                (call, args) => ApplyGeometry(call, args));

            registry.Add<NoArgs, AutoPlaceSettingsResult>("autoplace_get_settings", Toolsets.Chart, "Get auto placement settings", ToolFlags.ReadOnly,
                "Get the auto placement settings (saved per difficulty in the project) and the last result.",
                (call, args) => GetAutoPlaceSettings());
            registry.Add<AutoPlaceSettings, AutoPlaceSettingsEditResult>("autoplace_set_settings", Toolsets.Chart, "Change auto placement settings", ToolFlags.Idempotent,
                "Change auto placement settings: difficulty (0-99), seed, newSeedEachTime, temperature (0-2), holdRules, useInputHolds, keepGroups, hideSourceLayer.",
                (call, args) => SetAutoPlaceSettings(call, args));
            registry.AddAsync<AutoPlaceArgs, AutoPlaceResult>("autoplace_run", Toolsets.Chart, "Run auto placement", ToolFlags.OpenWorld,
                "Place notes with the learned model at the timings of a layer's marks. target selection replaces the marks in the selected range; layer puts notes for " +
                "all marks on a new layer above. The model may be downloaded on first use. wait false returns a job. history_undo with operationId reverts it.",
                RunAutoPlaceAsync, longRunning: true);
        }

        #region 位置と角度

        private static PosAndAngleViewModel PosAngle
        {
            get { return WindowUtility.PosAndAngleLoaderSaver.ViewModel; }
        }

        private static string PosAngleFolder
        {
            get { return Path.GetFullPath(PosAndAngleDir); }
        }

        private static string[] PosAngleFiles()
        {
            Directory.CreateDirectory(PosAngleFolder);
            return Directory.GetFiles(PosAngleFolder);
        }

        private static PosAngleListResult ListPosAngle()
        {
            var files = new List<PosAngleFileDto>();
            foreach (var path in PosAngleFiles())
            {
                try
                {
                    var infos = PosAndAngleInfo.Load(path);
                    files.Add(new PosAngleFileDto { Name = Path.GetFileNameWithoutExtension(path), Count = infos.Length, HasAngle = infos.Any(i => i.Rotation.HasValue) });
                }
                catch (Exception)
                {
                    // 読めないファイル
                    files.Add(new PosAngleFileDto { Name = Path.GetFileNameWithoutExtension(path), Unreadable = true });
                }
            }
            var dock = PosAngle;
            return new PosAngleListResult
            {
                Folder = PosAngleFolder,
                Patterns = [.. files],
                DockSymmetry = new SymmetryArgs
                {
                    Mode = (SymmetryMode)(int)dock.ApplyMode,
                    Point = new PointDto { X = ParseInt(dock.PointX), Y = ParseInt(dock.PointY) },
                    LineStart = new PointDto { X = ParseInt(dock.LineX1), Y = ParseInt(dock.LineY1) },
                    LineEnd = new PointDto { X = ParseInt(dock.LineX2), Y = ParseInt(dock.LineY2) },
                    SymmetricAngle = dock.SymmetricAngle,
                },
            };
        }

        private static float ParseInt(string text)
        {
            return int.TryParse(text, out var value) ? value : 0;
        }

        private static string FindPattern(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                throw Required("name");
            }
            return PosAngleFiles().FirstOrDefault(p => string.Equals(Path.GetFileNameWithoutExtension(p), name, StringComparison.OrdinalIgnoreCase))
                ?? throw McpToolException.NotFound(name, new { name, folder = PosAngleFolder });
        }

        private static (bool Reverse, bool InArea) Where(PosAngleWhere? where)
        {
            return (where ?? PosAngleWhere.AfterSelection) switch
            {
                PosAngleWhere.BeforeSelection => (true, false),
                PosAngleWhere.InAreaForward => (false, true),
                PosAngleWhere.InAreaBackward => (true, true),
                _ => (false, false),
            };
        }

        private static PosAngleApplyResult ApplyPosAngle(ToolCall call, PosAngleApplyArgs args)
        {
            var path = FindPattern(args.Name);
            PosAndAngleInfo[] infos;
            try
            {
                infos = PosAndAngleInfo.Load(path);
            }
            catch (Exception e)
            {
                throw new McpToolException(ErrorCodes.IoError, e.Message, new { path });
            }
            var hasAngle = infos.Any(i => i.Rotation.HasValue);
            var symmetry = args.Symmetry ?? new SymmetryArgs();
            var point = symmetry.Point ?? new PointDto { X = 400, Y = 225 };
            var lineStart = symmetry.LineStart ?? new PointDto { X = 0, Y = 225 };
            var lineEnd = symmetry.LineEnd ?? new PointDto { X = 800, Y = 225 };
            if (symmetry.Mode == SymmetryMode.Line && lineStart.X == lineEnd.X && lineStart.Y == lineEnd.Y)
            {
                throw McpToolException.InvalidArgument(string.Format(Text("McpRequired"), "lineStart != lineEnd"));
            }
            var (positions, angles) = PosAndAngleTransform.Apply(infos, (PosAndAngleApplyMode)(int)(symmetry.Mode ?? SymmetryMode.None),
                new(point.X, point.Y), new(lineStart.X, lineStart.Y), new(lineEnd.X, lineEnd.Y), symmetry.SymmetricAngle == true, hasAngle);
            var layer = Refs.Layer(args.Layer);
            var (reverse, inArea) = Where(args.Where);
            Operation(call).Touch(layer);
            if (!layer.PPDData.SetData(positions, angles, reverse, inArea ? 1 : 0, (args.WithAngle ?? true) && hasAngle))
            {
                throw McpToolException.InvalidArgument(Text(inArea ? "McpNoAreaSelection" : "McpNoSelectedMark"));
            }
            MarkChartChanged();
            UpdatePropertyDock();
            return new PosAngleApplyResult { Count = infos.Length, Layer = Refs.Summary(layer) };
        }

        private static PosAngleListResult ManagePosAngle(PosAngleManageArgs args)
        {
            switch (args.Action)
            {
                case PosAngleAction.Save:
                    {
                        if (string.IsNullOrWhiteSpace(args.Name) || args.Name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                        {
                            throw McpToolException.InvalidArgument(string.Format(Text("McpInvalidName"), args.Name));
                        }
                        var path = Path.Combine(PosAngleFolder, args.Name + ".txt");
                        var existing = PosAngleFiles().FirstOrDefault(p => string.Equals(Path.GetFileNameWithoutExtension(p), args.Name, StringComparison.OrdinalIgnoreCase));
                        if (existing != null && args.Overwrite != true)
                        {
                            throw McpToolException.InvalidArgument(string.Format(Text("McpAlreadyExists"), args.Name), new { path = existing });
                        }
                        var layer = Refs.Layer(args.Layer);
                        var (reverse, inArea) = Where(args.Where);
                        if (!layer.PPDData.GetSortedData(reverse, inArea, out Mark[] marks) || marks == null || marks.Length == 0)
                        {
                            throw McpToolException.InvalidArgument(Text(inArea ? "McpNoAreaSelection" : "McpNoSelectedMark"));
                        }
                        var withAngle = args.WithAngle ?? true;
                        var infos = marks.Select(m => withAngle ? new PosAndAngleInfo(m.Position, m.Rotation) : new PosAndAngleInfo(m.Position)).ToArray();
                        try
                        {
                            if (existing != null)
                            {
                                File.Delete(existing);
                            }
                            PosAndAngleInfo.Save(infos, path);
                        }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                        {
                            throw new McpToolException(ErrorCodes.IoError, e.Message, new { path });
                        }
                        break;
                    }
                case PosAngleAction.Delete:
                    {
                        var path = FindPattern(args.Name);
                        try
                        {
                            File.Delete(path);
                        }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                        {
                            throw new McpToolException(ErrorCodes.IoError, e.Message, new { path });
                        }
                        break;
                    }
            }
            PosAngle.ReloadCommand.Execute(null);
            return ListPosAngle();
        }

        #endregion

        #region ジオメトリ

        private static GeometryCreatorViewModel Geometry
        {
            get { return WindowUtility.GeometryCreator.ViewModel; }
        }

        private static BezierDrawControl.BezierController Controller(GeometryCreatorViewModel geometry)
        {
            return geometry.Controller ?? throw new McpToolException(ErrorCodes.NotRendering, Text("McpNotRendering"));
        }

        private static PointDto ToGame(PointF point)
        {
            return new PointDto { X = (point.X - CanvasLeft) * 2, Y = (point.Y - CanvasTop) * 2 };
        }

        private static PointF ToCanvas(PointDto point)
        {
            return new PointF(point.X / 2 + CanvasLeft, point.Y / 2 + CanvasTop);
        }

        private static GeometryResult GetGeometry()
        {
            var geometry = Geometry;
            var controller = Controller(geometry);
            var grid = geometry.SquareGrid;
            var result = new GeometryResult
            {
                Points = [.. controller.BCPS.Select(p => new BezierPointDto
                {
                    X = ToGame(p.Second).X,
                    Y = ToGame(p.Second).Y,
                    In = p.ValidFirst ? ToGame(p.First) : null,
                    Out = p.ValidThird ? ToGame(p.Third) : null,
                })],
                Transforming = controller.IsTransformMode,
                IntervalMode = (GeometryInterval)(int)geometry.IntervalMode,
                AngleMode = (GeometryAngle)(int)geometry.AngleMode,
                FixedDistance = geometry.FixedDistance,
                ApplyMoved = geometry.ApplyMoved,
                Grid = new GeometryGrid
                {
                    Enabled = geometry.SquareGridEnabled,
                    Width = grid.Width * 2,
                    Height = grid.Height * 2,
                    OffsetX = grid.OffsetX * 2,
                    OffsetY = grid.OffsetY * 2,
                },
            };
            var layer = Layers.SelectedLayer;
            if (layer != null && controller.BCPSCount >= 2)
            {
                var marks = layer.PPDData.GetAreaData();
                var (positions, directions) = GeometryPlacement.Compute(controller.BCPS, [.. marks.Select(m => m.Time)], geometry.IntervalMode, geometry.AngleMode,
                    layer.PPDData.BPM, geometry.FixedDistance);
                result.Preview = [.. Enumerable.Range(0, Math.Min(marks.Length, positions.Length)).Select(i => new PointDto
                {
                    X = Math.Clamp((positions[i].X - CanvasLeft) * 2, 0, 800),
                    Y = Math.Clamp((positions[i].Y - CanvasTop) * 2, 0, 450),
                })];
            }
            return result;
        }

        private static GeometryResult SetGeometry(GeometrySetArgs args)
        {
            var geometry = Geometry;
            var controller = Controller(geometry);
            if (args.Points != null)
            {
                if (controller.IsTransformMode)
                {
                    throw McpToolException.InvalidArgument(Text("McpGeometryTransforming"));
                }
                if (args.Points.Any(p => p == null || p.X is not float || p.Y is not float))
                {
                    throw Required("points[].x, y");
                }
                controller.BCPS = [.. args.Points.Select(p => new BezierControlPoint
                {
                    Second = ToCanvas(new PointDto { X = p.X.Value, Y = p.Y.Value }),
                    First = p.In == null ? ToCanvas(new PointDto { X = p.X.Value, Y = p.Y.Value }) : ToCanvas(p.In),
                    Third = p.Out == null ? ToCanvas(new PointDto { X = p.X.Value, Y = p.Y.Value }) : ToCanvas(p.Out),
                    ValidFirst = p.In != null,
                    ValidThird = p.Out != null,
                })];
            }
            if (args.IntervalMode is GeometryInterval interval)
            {
                geometry.IntervalMode = (GeometryIntervalMode)(int)interval;
            }
            if (args.AngleMode is GeometryAngle angle)
            {
                geometry.AngleMode = (GeometryAngleMode)(int)angle;
            }
            if (args.FixedDistance is int distance)
            {
                if (distance <= 0)
                {
                    throw McpToolException.InvalidArgument(string.Format(Text("McpPositive"), "fixedDistance"));
                }
                geometry.FixedDistance = distance;
            }
            if (args.ApplyMoved is bool applyMoved)
            {
                geometry.ApplyMoved = applyMoved;
            }
            if (args.Grid != null)
            {
                var grid = geometry.SquareGrid;
                var width = args.Grid.Width ?? grid.Width * 2;
                var height = args.Grid.Height ?? grid.Height * 2;
                if (width < 2 || height < 2)
                {
                    throw McpToolException.InvalidArgument(string.Format(Text("McpOutOfRange"), "grid", 2, 800));
                }
                geometry.SquareGrid = new SquareGrid
                {
                    Width = width / 2,
                    Height = height / 2,
                    OffsetX = (args.Grid.OffsetX ?? grid.OffsetX * 2) / 2,
                    OffsetY = (args.Grid.OffsetY ?? grid.OffsetY * 2) / 2,
                    GridColor = grid.GridColor,
                };
                if (args.Grid.Enabled is bool enabled)
                {
                    geometry.SquareGridEnabled = enabled;
                }
            }
            switch (args.Action)
            {
                case GeometryAction.Generate:
                    {
                        var count = args.PolygonCount;
                        if (count is int sides && sides < 3)
                        {
                            throw McpToolException.InvalidArgument(string.Format(Text("McpOutOfRange"), "polygonCount", 3, 100));
                        }
                        geometry.CreatePolygon = count != null;
                        if (count != null)
                        {
                            geometry.PolygonCount = count.Value.ToString(CultureInfo.CurrentCulture);
                        }
                        geometry.GenerateCommand.Execute(null);
                        break;
                    }
                case GeometryAction.Clear:
                    geometry.ClearCommand.Execute(null);
                    break;
                case GeometryAction.Undo:
                    geometry.UndoCommand.Execute(null);
                    break;
                case GeometryAction.Redo:
                    geometry.RedoCommand.Execute(null);
                    break;
                case GeometryAction.StartTransform:
                    geometry.StartTransformCommand.Execute(null);
                    break;
                case GeometryAction.EndTransform:
                    geometry.EndTransformCommand.Execute(null);
                    break;
                case GeometryAction.ResetTransform:
                    geometry.ResetTransformCommand.Execute(null);
                    break;
                case GeometryAction.Delete:
                    geometry.DeleteCommand.Execute(null);
                    break;
            }
            geometry.Redraw();
            return GetGeometry();
        }

        private static PosAngleApplyResult ApplyGeometry(ToolCall call, LayerArgs args)
        {
            var geometry = Geometry;
            var controller = Controller(geometry);
            if (controller.BCPSCount < 2)
            {
                throw McpToolException.InvalidArgument(Text("McpGeometryNoCurve"));
            }
            var layer = Refs.Layer(args.Layer);
            var sheet = layer.PPDData;
            var marks = sheet.GetAreaData();
            if (marks.Length < 2)
            {
                throw McpToolException.InvalidArgument(Text("McpNoAreaSelection"));
            }
            var (positions, directions) = GeometryPlacement.Compute(controller.BCPS, [.. marks.Select(m => m.Time)], geometry.IntervalMode, geometry.AngleMode,
                sheet.BPM, geometry.FixedDistance);
            Operation(call).Touch(layer);
            sheet.ApplyTrans(positions, directions, geometry.AngleMode != GeometryAngleMode.None);
            MarkChartChanged();
            UpdatePropertyDock();
            return new PosAngleApplyResult { Count = Math.Min(marks.Length, positions.Length), Layer = Refs.Summary(layer) };
        }

        #endregion

        #region 自動配置

        private static AutoPlacementViewModel AutoPlace
        {
            get { return WindowUtility.AutoPlacementDock.ViewModel; }
        }

        private static AutoPlaceSettingsResult GetAutoPlaceSettings()
        {
            var dock = AutoPlace;
            return new AutoPlaceSettingsResult
            {
                Difficulty = float.TryParse(dock.Difficulty, out var difficulty) ? difficulty : null,
                Seed = ulong.TryParse(dock.Seed, out var seed) ? seed : null,
                NewSeedEachTime = dock.NewSeedEachTime,
                Temperature = float.TryParse(dock.Temperature, out var temperature) ? temperature : null,
                HoldRules = dock.HoldRules,
                UseInputHolds = dock.UseInputHolds,
                KeepGroups = dock.KeepGroups,
                HideSourceLayer = dock.HideSourceLayer,
                Status = string.IsNullOrEmpty(dock.Status) ? null : dock.Status,
            };
        }

        private static AutoPlaceSettingsEditResult SetAutoPlaceSettings(ToolCall call, AutoPlaceSettings args)
        {
            if (args.Difficulty is float difficulty && !(difficulty >= 0 && difficulty <= 99))
            {
                throw McpToolException.InvalidArgument(string.Format(Text("McpOutOfRange"), "difficulty", 0, 99));
            }
            if (args.Temperature is float temperature && !(temperature >= 0 && temperature <= 2))
            {
                throw McpToolException.InvalidArgument(string.Format(Text("McpOutOfRange"), "temperature", 0, 2));
            }
            var dock = AutoPlace;
            var before = dock.GetProjectSettings();
            var snapshot = (dock.Difficulty, dock.Seed, dock.NewSeedEachTime, dock.Temperature, dock.HoldRules, dock.UseInputHolds, dock.KeepGroups, dock.HideSourceLayer);
            if (args.Difficulty is float newDifficulty)
            {
                dock.Difficulty = newDifficulty.ToString(CultureInfo.CurrentCulture);
            }
            if (args.Seed is ulong newSeed)
            {
                dock.Seed = newSeed.ToString(CultureInfo.CurrentCulture);
            }
            if (args.NewSeedEachTime is bool newSeedEachTime)
            {
                dock.NewSeedEachTime = newSeedEachTime;
            }
            if (args.Temperature is float newTemperature)
            {
                dock.Temperature = newTemperature.ToString(CultureInfo.CurrentCulture);
            }
            if (args.HoldRules is bool holdRules)
            {
                dock.HoldRules = holdRules;
            }
            if (args.UseInputHolds is bool useInputHolds)
            {
                dock.UseInputHolds = useInputHolds;
            }
            if (args.KeepGroups is bool keepGroups)
            {
                dock.KeepGroups = keepGroups;
            }
            if (args.HideSourceLayer is bool hideSourceLayer)
            {
                dock.HideSourceLayer = hideSourceLayer;
            }
            var after = dock.GetProjectSettings();
            if (!before.SequenceEqual(after))
            {
                Operation(call).AddJournal(new CheckedJournalEntry("autoplace", () => dock.GetProjectSettings().SequenceEqual(after), () =>
                {
                    (dock.Difficulty, dock.Seed, dock.NewSeedEachTime, dock.Temperature, dock.HoldRules, dock.UseInputHolds, dock.KeepGroups, dock.HideSourceLayer) = snapshot;
                }));
                // 設定はプロジェクトに保存する
                MarkChartChanged();
            }
            return new AutoPlaceSettingsEditResult { Settings = GetAutoPlaceSettings() };
        }

        private static async Task<AutoPlaceResult> RunAutoPlaceAsync(ToolCall call, AutoPlaceArgs args)
        {
            var services = call.Services;
            var dispatcher = services.Dispatcher;
            var inSelection = args.Target != AutoPlaceTarget.Layer;
            var plan = await dispatcher.RunAsync(call.Tool.Name, true, () =>
            {
                if (!dispatcher.State.IsProjectLoaded)
                {
                    throw McpToolException.NoProject();
                }
                var source = Refs.Layer(args.Layer);
                return Editor.PrepareAutoPlacement(source, inSelection, out var error, out var invalidSettings)
                    ?? throw McpToolException.InvalidArgument(error, new { invalidSettings });
            }, call.CancellationToken).ConfigureAwait(false);

            if (args.Wait == false)
            {
                var job = services.Jobs.Start(call.Tool.Name, async job => await RunPlanAsync(services, plan,
                    (message, value) => job.Report(value ?? 0, value == null ? null : 1, message), job.CancellationToken).ConfigureAwait(false));
                return new AutoPlaceResult { JobId = job.Id };
            }
            return await RunPlanAsync(services, plan, (message, value) => _ = call.ReportProgressAsync(value ?? 0, value == null ? null : 1, message), call.CancellationToken).ConfigureAwait(false);
        }

        private static async Task<AutoPlaceResult> RunPlanAsync(McpServices services, AutoPlacementPlan plan, Action<string, double?> report, CancellationToken cancellationToken)
        {
            List<NoteOutput> notes;
            try
            {
                notes = await MainWindowViewModel.RunAutoPlacementAsync(plan, report, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw EditorDispatcher.Canceled();
            }
            catch (Exception e) when (e is not McpToolException)
            {
                throw new McpToolException(ErrorCodes.Internal, string.Format(Text("APFailed"), e.Message), new { type = e.GetType().Name }, e);
            }
            return await services.Dispatcher.RunAsync("autoplace_run", true, () => ApplyPlan(services, plan, notes), CancellationToken.None).ConfigureAwait(false);
        }

        // 決めたノーツを置いて、1 つの操作として記録する（UI のスレッド）
        private static AutoPlaceResult ApplyPlan(McpServices services, AutoPlacementPlan plan, List<NoteOutput> notes)
        {
            using var operation = new McpOperation(services.History, "autoplace_run", true);
            var source = plan.Source;
            var wasVisible = source.DisplayVisible;
            var result = Editor.ApplyAutoPlacement(plan, notes, operation.Touch);
            if (result.Missing != null)
            {
                throw McpToolException.InvalidArgument(Text(result.Missing == "layer" ? "McpAutoPlaceLayerGone" : "McpAutoPlaceMarksGone"));
            }
            if (!plan.InSelection && result.Layer != null)
            {
                var layers = Layers;
                var layer = result.Layer;
                if (wasVisible && !source.DisplayVisible)
                {
                    operation.AddJournal(new CheckedJournalEntry("layers", () => layers.Layers.Contains(source) && !source.DisplayVisible, () => source.DisplayVisible = true));
                }
                operation.AddJournal(new CheckedJournalEntry("layers", () => layers.Layers.Contains(layer) && layers.Layers.Length > 1, () => layers.DeleteWithoutConfirm(layer)));
            }
            MarkChartChanged();
            var record = operation.Commit();
            return new AutoPlaceResult
            {
                Layer = result.Layer == null ? null : Refs.Summary(result.Layer),
                Replaced = result.Replaced,
                Placed = result.Placed,
                Skipped = result.Skipped,
                Status = result.Status,
                OperationId = record?.Id,
                Undo = record == null ? null : new UndoInfo { Layers = record.LayerIds, Undoable = record.EditorUndoable },
                Messages = operation.Interaction.Messages.Count > 0 ? [.. operation.Interaction.Messages] : null,
            };
        }

        #endregion
    }

    #region 引数と結果

    internal sealed class PointDto
    {
        public float X { get; set; }

        public float Y { get; set; }
    }

    internal enum SymmetryMode
    {
        [JsonStringEnumMemberName("none")]
        None,
        [JsonStringEnumMemberName("point")]
        Point,
        [JsonStringEnumMemberName("line")]
        Line,
    }

    internal sealed class SymmetryArgs
    {
        [Description("none (as saved), point (mirror through point) or line (mirror across the line from lineStart to lineEnd).")]
        public SymmetryMode? Mode { get; set; }

        [Description("Center for point symmetry (default 400, 225).")]
        public PointDto Point { get; set; }

        public PointDto LineStart { get; set; }

        public PointDto LineEnd { get; set; }

        [Description("Mirror the angles too.")]
        public bool? SymmetricAngle { get; set; }
    }

    internal sealed class PosAngleFileDto
    {
        public string Name { get; init; }

        public int Count { get; init; }

        public bool HasAngle { get; init; }

        public bool? Unreadable { get; init; }
    }

    internal sealed class PosAngleListResult
    {
        public string Folder { get; init; }

        public PosAngleFileDto[] Patterns { get; init; }

        [Description("Symmetry currently set in the dock.")]
        public SymmetryArgs DockSymmetry { get; init; }
    }

    internal enum PosAngleWhere
    {
        [JsonStringEnumMemberName("after_selection")]
        AfterSelection,
        [JsonStringEnumMemberName("before_selection")]
        BeforeSelection,
        [JsonStringEnumMemberName("in_area_forward")]
        InAreaForward,
        [JsonStringEnumMemberName("in_area_backward")]
        InAreaBackward,
    }

    internal sealed class PosAngleApplyArgs
    {
        [Description("Pattern name from posangle_list.")]
        public string Name { get; set; }

        [Description("Layer: index (0 = top) or id like \"L3\". Omit for the selected layer.")]
        public LayerRef Layer { get; set; }

        [Description("Which marks (default after_selection).")]
        public PosAngleWhere? Where { get; set; }

        public SymmetryArgs Symmetry { get; set; }

        [Description("Also set the angles when the pattern has them (default true).")]
        public bool? WithAngle { get; set; }
    }

    internal sealed class PosAngleApplyResult : EditResult
    {
        [Description("Number of positions applied (at most the number of marks).")]
        public int Count { get; init; }

        public LayerSummary Layer { get; init; }
    }

    internal enum PosAngleAction
    {
        [JsonStringEnumMemberName("save")]
        Save,
        [JsonStringEnumMemberName("delete")]
        Delete,
        [JsonStringEnumMemberName("reload")]
        Reload,
    }

    internal sealed class PosAngleManageArgs
    {
        public PosAngleAction Action { get; set; }

        [Description("Pattern name.")]
        public string Name { get; set; }

        [Description("save: layer of the marks (default: selected).")]
        public LayerRef Layer { get; set; }

        [Description("save: which marks (default after_selection).")]
        public PosAngleWhere? Where { get; set; }

        [Description("save: save the angles too (default true).")]
        public bool? WithAngle { get; set; }

        public bool? Overwrite { get; set; }
    }

    internal enum GeometryInterval
    {
        [JsonStringEnumMemberName("time")]
        Time,
        [JsonStringEnumMemberName("even1")]
        Even1,
        [JsonStringEnumMemberName("even2")]
        Even2,
        [JsonStringEnumMemberName("fixed_distance")]
        FixedDistance,
    }

    internal enum GeometryAngle
    {
        [JsonStringEnumMemberName("tangent1")]
        Tangent1,
        [JsonStringEnumMemberName("tangent2")]
        Tangent2,
        [JsonStringEnumMemberName("normal1")]
        Normal1,
        [JsonStringEnumMemberName("normal2")]
        Normal2,
        [JsonStringEnumMemberName("none")]
        None,
    }

    internal sealed class BezierPointDto
    {
        public float? X { get; set; }

        public float? Y { get; set; }

        [Description("Incoming control handle, if any.")]
        public PointDto In { get; set; }

        [Description("Outgoing control handle, if any.")]
        public PointDto Out { get; set; }
    }

    internal sealed class GeometryGrid
    {
        public bool? Enabled { get; set; }

        [Description("Cell size in game pixels.")]
        public int? Width { get; set; }

        public int? Height { get; set; }

        public int? OffsetX { get; set; }

        public int? OffsetY { get; set; }
    }

    internal sealed class GeometryResult
    {
        [Description("Curve points in game coordinates (800x450). A closed curve repeats the first point at the end.")]
        public BezierPointDto[] Points { get; init; }

        public bool Transforming { get; init; }

        [Description("Spacing: time (by mark times), even1 / even2 (equal steps, without / with a gap at the end), fixed_distance (fixedDistance per beat).")]
        public GeometryInterval IntervalMode { get; init; }

        [Description("Mark angle along the curve, or none to keep angles.")]
        public GeometryAngle AngleMode { get; init; }

        public int FixedDistance { get; init; }

        [Description("Apply to the marks each time the curve moves in the dock.")]
        public bool ApplyMoved { get; init; }

        public GeometryGrid Grid { get; init; }

        [Description("Positions geometry_apply would give the selected range's marks of the selected layer.")]
        public PointDto[] Preview { get; set; }
    }

    internal enum GeometryAction
    {
        [JsonStringEnumMemberName("generate")]
        Generate,
        [JsonStringEnumMemberName("clear")]
        Clear,
        [JsonStringEnumMemberName("undo")]
        Undo,
        [JsonStringEnumMemberName("redo")]
        Redo,
        [JsonStringEnumMemberName("start_transform")]
        StartTransform,
        [JsonStringEnumMemberName("end_transform")]
        EndTransform,
        [JsonStringEnumMemberName("reset_transform")]
        ResetTransform,
        [JsonStringEnumMemberName("delete")]
        Delete,
    }

    internal sealed class GeometrySetArgs
    {
        [Description("Replace the curve with these points.")]
        public BezierPointDto[] Points { get; set; }

        public GeometryAction? Action { get; set; }

        [Description("generate: number of polygon corners (omit for a circle).")]
        public int? PolygonCount { get; set; }

        public GeometryInterval? IntervalMode { get; set; }

        public GeometryAngle? AngleMode { get; set; }

        [Description("Distance per beat in canvas pixels for fixed_distance.")]
        public int? FixedDistance { get; set; }

        public GeometryGrid Grid { get; set; }

        public bool? ApplyMoved { get; set; }
    }

    internal class AutoPlaceSettings
    {
        [Description("Target difficulty level, 0-99.")]
        public float? Difficulty { get; set; }

        public ulong? Seed { get; set; }

        [Description("Use a new random seed each run.")]
        public bool? NewSeedEachTime { get; set; }

        [Description("Randomness, 0-2.")]
        public float? Temperature { get; set; }

        [Description("Apply the hold rules.")]
        public bool? HoldRules { get; set; }

        [Description("Keep holds of the input marks.")]
        public bool? UseInputHolds { get; set; }

        [Description("Keep marks of the same time together.")]
        public bool? KeepGroups { get; set; }

        [Description("Hide the source layer after placing on a new layer.")]
        public bool? HideSourceLayer { get; set; }
    }

    internal sealed class AutoPlaceSettingsResult : AutoPlaceSettings
    {
        [Description("Result of the last run.")]
        public string Status { get; init; }
    }

    internal sealed class AutoPlaceSettingsEditResult : EditResult
    {
        public AutoPlaceSettingsResult Settings { get; init; }
    }

    internal enum AutoPlaceTarget
    {
        [JsonStringEnumMemberName("selection")]
        Selection,
        [JsonStringEnumMemberName("layer")]
        Layer,
    }

    internal sealed class AutoPlaceArgs
    {
        [Description("Layer: index (0 = top) or id like \"L3\". Omit for the selected layer.")]
        public LayerRef Layer { get; set; }

        [Description("selection (default): replace the marks in the selected range. layer: place on a new layer.")]
        public AutoPlaceTarget? Target { get; set; }

        [Description("Wait for the result (default true).")]
        public bool? Wait { get; set; }
    }

    internal sealed class AutoPlaceResult : EditResult
    {
        [Description("Layer that got the notes.")]
        public LayerSummary Layer { get; init; }

        public int Replaced { get; init; }

        public int Placed { get; init; }

        [Description("Notes that could not be placed (same button and time, or inside a hold).")]
        public int Skipped { get; init; }

        public string Status { get; init; }

        [Description("Job to follow with jobs_get (wait false).")]
        public string JobId { get; init; }
    }

    #endregion
}
