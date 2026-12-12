using PPDEditor.Command.PPDSheet;
using PPDEditor.ViewModels.Docks;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text.Json.Serialization;
using static PPDEditor.Mcp.Tools.ToolSupport;

namespace PPDEditor.Mcp.Tools
{
    /// <summary>
    /// マークのツールです（marks_*）。
    /// </summary>
    internal static class MarkTools
    {
        const int DefaultObjectLimit = 500;
        const int DefaultCompactLimit = 2000;

        public static void Register(ToolRegistry registry)
        {
            registry.Add<MarksListArgs, MarksListResult>("marks_list", Toolsets.Core, "List marks", ToolFlags.ReadOnly,
                "List the marks of a layer in time order (then type order). Filter with from/to (seconds, inclusive) and types, or give target. " +
                "Use format \"compact\" for long lists: rows of [type, time, x, y, angle, endTime, id, autoPlaced] (+ parameters). Page with cursor/nextCursor. " +
                "autoPlaced is the model version on marks that the auto placement placed and that have not been edited since (null otherwise). " +
                "timeMode \"beats\" adds the beat numbers on the layer's grid (beat, endBeat) and reads from/to as beats.",
                (call, args) => List(args));
            registry.Add<MarksAddArgs, MarksAddResult>("marks_add", Toolsets.Core, "Add marks", ToolFlags.None,
                "Add marks (up to 5000) to a layer as one undo step. Omitted x, y, angle default to 400, 225, 0 (as a double-click in the timeline). " +
                "Give endTime for a hold. With timeMode \"beats\", time and endTime are beat numbers converted with the layer BPM and BPM offset. " +
                "snap \"grid\" rounds times to the layer's grid. onConflict decides what happens when the place is taken (same type at the same time, or inside a hold).",
                (call, args) => Add(call, args));
            registry.Add<MarksUpdateArgs, MarksUpdateResult>("marks_update", Toolsets.Core, "Change marks", ToolFlags.None,
                "Change marks one by one (applied in order, one undo step per layer): type, time, endTime (make or resize a hold), removeHold, x, y, angle, id. " +
                "Fails without changing anything if a new place is taken.",
                (call, args) => Update(call, args));
            registry.Add<MarksDeleteArgs, MarksCountResult>("marks_delete", Toolsets.Core, "Delete marks", ToolFlags.Destructive,
                "Delete the target marks (one undo step per layer).",
                (call, args) => Delete(call, args));
            registry.Add<MarksTransformArgs, MarksCountResult>("marks_transform", Toolsets.Core, "Move or rotate marks", ToolFlags.None,
                "Change the position or angle of the target marks. op: move (dx, dy; like the arrow keys), rotate (deltaAngle), set_position (x and/or y), " +
                "set_angle (angle), mirror (axis vertical/horizontal/point around centerX/centerY, withAngle), interpolate_position, interpolate_angle_cw, " +
                "interpolate_angle_ccw (between the first and last target mark; UI: timeline menu), copy_previous_angle, copy_previous_position (from the previous mark of the same type; UI: Ctrl+R, Ctrl+Q).",
                (call, args) => Transform(call, args));
            registry.Add<MarksShiftArgs, MarksShiftResult>("marks_shift_time", Toolsets.Core, "Shift marks in time", ToolFlags.None,
                "Move the target marks in time by delta (seconds, or beats with timeMode \"beats\"). Holds keep their length.",
                (call, args) => Shift(call, args));
            registry.Add<MarksSnapArgs, MarksShiftResult>("marks_snap_to_grid", Toolsets.Core, "Snap marks to the grid", ToolFlags.None,
                "Move the target marks to the nearest line of the layer's grid (UI: Edit > Force fit). Holds keep their length. target defaults to the whole layer.",
                (call, args) => SnapToGrid(call, args));
            registry.Add<MarksHoldArgs, MarksAddResult>("marks_hold", Toolsets.Core, "Make or split a hold", ToolFlags.None,
                "action fuse: join two marks of the same type into a hold from the first to the second (UI: Ctrl+F). action defuse: split a hold into marks at its start and end (UI: Ctrl+Shift+F).",
                (call, args) => Hold(call, args));
            registry.Add<MarksSwapArgs, EditResult>("marks_swap_types", Toolsets.Core, "Swap mark types", ToolFlags.None,
                "Swap all marks of two types on a layer, e.g. every Circle becomes Cross and every Cross becomes Circle (UI: Edit > Swap lines).",
                (call, args) => Swap(call, args));
            registry.Add<MarksIdsArgs, MarksCountResult>("marks_ids", Toolsets.Core, "Assign or remove mark IDs", ToolFlags.None,
                "action assign: give new IDs to the target marks that have none (reassign: true gives new IDs to all of them). action unassign: remove the IDs; " +
                "marks with parameters need removeParameters: true (the auto placement mark, autoPlaced, is removed with the ID). Scripts find marks by ID.",
                (call, args) => Ids(call, args));
            registry.Add<MarksParametersArgs, MarksCountResult>("marks_set_parameters", Toolsets.Core, "Set mark parameters", ToolFlags.None,
                "Set (set: {key: value}) or remove (remove: [key]) parameters of the target marks. A mark without an ID gets one (as in the Property dock). " +
                "The key __ap__ is reserved for the editor (it is shown as autoPlaced) and cannot be set or removed.",
                (call, args) => Parameters(call, args));
            registry.Add<MarksClipboardArgs, MarksClipboardResult>("marks_clipboard", Toolsets.Core, "Copy and paste marks", ToolFlags.None,
                "The editor's mark copy buffer. action copy: copy the target marks (UI: Ctrl+C). action paste: paste with the first mark at time, starting at the row of type " +
                "(default: the row of the first copied mark); times snap when the toolbar's fix is on, as with a double-click paste. action clear: empty the buffer (UI: Ctrl+Shift+C).",
                (call, args) => Clipboard(call, args));
            registry.Add<MarksCheckArgs, MarksCheckResult>("marks_check", Toolsets.Core, "Check the chart", ToolFlags.ReadOnly,
                "Find marks that would be a problem in play: after the end of the song (after_end), of a type whose row the timeline hides in this project " +
                "(hidden_type; e.g. arrows in AC charts), closer than 1/60 s to the previous mark of the same type (too_close), within overlapDistance px of a mark " +
                "shown at the same time (overlap; marks at the default 400, 225 overlap), or at the screen edge (edge). " +
                "Checks the visible layers together, as the game plays them, or one layer. Run it after adding or moving many marks.",
                (call, args) => Check(args));
        }

        #region 調べる

        private static MarksCheckResult Check(MarksCheckArgs args)
        {
            var layers = args.Layer != null ? [Refs.Layer(args.Layer)] : Layers.DisplayLayers.Where(l => l.DisplayVisible).ToArray();
            var distance = args.OverlapDistance ?? 40;
            var window = args.OverlapWindow ?? 1.0;
            if (!(distance >= 0) || !(window >= 0))
            {
                throw McpToolException.InvalidArgument(string.Format(Text("McpOutOfRange"), "overlapDistance, overlapWindow", 0, "∞"));
            }
            var limit = Math.Clamp(args.Limit ?? 100, 1, 1000);
            var from = args.From ?? double.MinValue;
            var to = args.To ?? double.MaxValue;
            var events = WindowUtility.EventManager?.ViewModel;
            var marks = new List<CheckedMark>();
            foreach (var layer in layers)
            {
                foreach (var mark in layer.PPDData.Data.SelectMany(row => row.Values))
                {
                    // 範囲の前のマークも、重なりと近すぎるかの相手として入れる
                    var end = mark is ExMark hold ? hold.EndTime : mark.Time;
                    if (end >= from - window - 1 && mark.Time <= to)
                    {
                        var noteType = events?.GetEvent(mark.Time)?.NoteType;
                        marks.Add(new CheckedMark(layer.Id, Refs.TypeOf(mark), mark.Time, mark is ExMark exMark ? exMark.EndTime : null, mark.Position.X, mark.Position.Y,
                            noteType is PPDFramework.NoteType.AC or PPDFramework.NoteType.ACFT));
                    }
                }
            }
            var length = Editor.MyGame != null ? Editor.MovieLength : 0;
            var sheet = (layers.FirstOrDefault() ?? Layers.SelectedLayer)?.PPDData;
            var visible = sheet?.GetVisibleRows().Select(t => (MarkType)t).ToArray();
            var problems = ChartChecker.Check(marks, new ChartCheckOptions
            {
                MovieLength = length,
                VisibleTypes = visible,
                OverlapDistance = distance,
                OverlapWindow = window,
            }).Where(p => p.Mark.Time >= from && p.Mark.Time <= to && (args.Codes == null || args.Codes.Contains(p.Code))).ToArray();
            return new MarksCheckResult
            {
                Checked = marks.Count(m => m.Time >= from && m.Time <= to),
                Layers = [.. layers.Select(Refs.Summary)],
                MovieLength = Math.Round(length, 3),
                TimelineTypes = visible,
                Counts = problems.GroupBy(p => p.Code).ToDictionary(g => g.Key, g => g.Count()),
                Problems = [.. problems.Take(limit)],
                Truncated = problems.Length > limit ? true : null,
            };
        }

        #endregion

        #region 一覧

        private static MarksListResult List(MarksListArgs args)
        {
            var layer = Refs.Layer(args.Layer);
            var sheet = layer.PPDData;
            var beats = args.TimeMode == TimeMode.Beats;
            // 拍から変換した秒は、同じ拍に置いたマークの時間（float）と少しずれることがあるので、範囲を少し広げる
            var margin = beats ? 0.0001 : 0;
            var rangeFrom = args.From == null ? double.MinValue : ToSeconds(args.From.Value, args.TimeMode, sheet) - margin;
            var rangeTo = args.To == null ? double.MaxValue : ToSeconds(args.To.Value, args.TimeMode, sheet) + margin;
            IEnumerable<Mark> marks;
            if (args.Target != null)
            {
                marks = Refs.TargetInLayer(layer, args.Target, Tolerance(args.TimeTolerance)).OrderBy(m => m.Time).ThenBy(m => (int)m.Type);
                if (args.From != null || args.To != null || args.Types != null)
                {
                    marks = marks.Where(m => m.Time >= rangeFrom && m.Time <= rangeTo && (args.Types == null || args.Types.Contains(Refs.TypeOf(m))));
                }
            }
            else
            {
                marks = Refs.InRange(sheet, rangeFrom, rangeTo, args.Types);
            }
            var all = marks.ToArray();
            var compact = args.Format == MarkListFormat.Compact;
            var maxLimit = compact ? DefaultCompactLimit : DefaultObjectLimit;
            var limit = Math.Clamp(args.Limit ?? maxLimit, 1, maxLimit);
            var offset = 0;
            if (!string.IsNullOrEmpty(args.Cursor) && (!int.TryParse(args.Cursor, NumberStyles.None, CultureInfo.InvariantCulture, out offset) || offset > all.Length))
            {
                throw McpToolException.InvalidArgument(string.Format(Text("McpInvalidCursor"), args.Cursor));
            }
            var page = all.Skip(offset).Take(limit).ToArray();
            var includeParameters = args.IncludeParameters == true;
            var next = offset + page.Length;
            var beatsOf = beats ? sheet : null;
            return new MarksListResult
            {
                Layer = Refs.Summary(layer),
                Total = all.Length,
                Marks = compact ? null : [.. page.Select(m => Refs.ToDto(m, includeParameters, beatsOf))],
                Columns = compact ? [.. Refs.RowColumns, .. includeParameters ? new[] { "parameters" } : [], .. beats ? new[] { "beat", "endBeat" } : []] : null,
                Rows = compact ? [.. page.Select(m => Refs.ToRow(m, includeParameters, beatsOf))] : null,
                NextCursor = next < all.Length ? next.ToString(CultureInfo.InvariantCulture) : null,
            };
        }

        #endregion

        #region 追加

        private static MarksAddResult Add(ToolCall call, MarksAddArgs args)
        {
            if (args.Marks == null || args.Marks.Length == 0)
            {
                throw McpToolException.InvalidArgument(string.Format(Text("McpRequired"), "marks"));
            }
            Refs.CheckCount(args.Marks.Length);
            var layer = Refs.Layer(args.Layer);
            var sheet = layer.PPDData;
            var operation = Operation(call);
            var result = new MarksAddResult { Added = [], Skipped = [] };
            var addedMarks = new HashSet<Mark>();
            var explicitId = false;
            Mark last = null;
            for (int i = 0; i < args.Marks.Length; i++)
            {
                var input = args.Marks[i];
                var spec = Prepare(input, i, args.TimeMode, args.Snap == SnapMode.Grid, sheet);
                var conflicts = FindConflicts(sheet, spec.Type, spec.Time, spec.EndTime, null);
                if (conflicts.Count > 0)
                {
                    var mode = args.OnConflict;
                    if (conflicts.Any(addedMarks.Contains))
                    {
                        // 同じ呼び出しで置いたマークとは置き換えない（入力が重なっている）
                        mode = mode == ConflictMode.Skip ? ConflictMode.Skip : ConflictMode.Error;
                    }
                    if (mode == ConflictMode.Error)
                    {
                        throw Conflict(layer, spec.Type, spec.Time, i, conflicts);
                    }
                    if (mode == ConflictMode.Skip)
                    {
                        result.Skipped.Add(new SkippedMark { Index = i, Type = (MarkType)spec.Type, Time = spec.Time, Reason = "conflict" });
                        continue;
                    }
                    operation.Touch(layer);
                    sheet.DeleteMarks([.. conflicts]);
                    result.Replaced += conflicts.Count;
                }
                operation.Touch(layer);
                var mark = AddMark(sheet, spec, false);
                if (mark == null)
                {
                    throw Conflict(layer, spec.Type, spec.Time, i, []);
                }
                explicitId |= spec.Id != 0;
                addedMarks.Add(mark);
                last = mark;
                result.Added.Add(Refs.Key(layer, mark));
            }
            if (explicitId)
            {
                WindowUtility.LayerManager.CalculateMaxID();
            }
            WarnPlacement(call, sheet, addedMarks, args.Marks.Count(m => m != null && Outside(m.X, m.Y)));
            if (args.Select == true && last != null)
            {
                operation.KeepSelection = true;
                sheet.RecStart = new CustomPoint(-1, -1);
                sheet.FocusedMark = McpOperation.FindFocus(sheet, last);
            }
            return result;
        }

        internal sealed record MarkSpec(int Type, float Time, float? EndTime, float X, float Y, float Rotation, uint Id, KeyValuePair<string, string>[] Parameters);

        private static MarkSpec Prepare(NewMark input, int index, TimeMode timeMode, bool snap, PPDSheet sheet)
        {
            if (input == null || input.Type == null || input.Time == null)
            {
                throw McpToolException.InvalidArgument(string.Format(Text("McpMarkFieldsRequired"), index));
            }
            var time = (float)ToSeconds(input.Time.Value, timeMode, sheet);
            float? endTime = input.EndTime == null ? null : (float)ToSeconds(input.EndTime.Value, timeMode, sheet);
            if (snap)
            {
                var snapped = ToolSupport.Snap(time, sheet);
                if (endTime != null)
                {
                    endTime = ToolSupport.Snap(endTime.Value, sheet);
                }
                time = snapped;
            }
            CheckTimes(time, endTime, index);
            foreach (var key in input.Parameters?.Keys ?? Enumerable.Empty<string>())
            {
                Refs.CheckParameterKey(key);
            }
            return new MarkSpec((int)input.Type.Value, time, endTime, input.X ?? 400, input.Y ?? 225, input.Angle == null ? 0 : Refs.ToRadians(input.Angle.Value), input.Id ?? 0,
                input.Parameters?.Select(p => new KeyValuePair<string, string>(p.Key, p.Value ?? "")).ToArray());
        }

        private static void CheckTimes(float time, float? endTime, int index)
        {
            if (!(time >= 0) || float.IsInfinity(time))
            {
                throw McpToolException.InvalidArgument(string.Format(Text("McpNegativeTime"), time.ToString(CultureInfo.InvariantCulture)), new { index, time });
            }
            if (endTime != null && !(endTime.Value > time))
            {
                throw McpToolException.InvalidArgument(string.Format(Text("McpInvalidEndTime"), endTime.Value.ToString(CultureInfo.InvariantCulture), time.ToString(CultureInfo.InvariantCulture)),
                    new { index, time, endTime });
            }
        }

        /// <summary>
        /// マークを置きます（ID がなくてパラメーターがあれば、ID を振る）。
        /// </summary>
        internal static Mark AddMark(PPDSheet sheet, MarkSpec spec, bool select)
        {
            var mark = spec.EndTime is float endTime
                ? sheet.AddExMark(spec.Time, endTime, spec.X, spec.Y, spec.Rotation, spec.Type, spec.Id, spec.Parameters, select)
                : sheet.AddMark(spec.Time, spec.X, spec.Y, spec.Rotation, spec.Type, spec.Id, spec.Parameters, select);
            if (mark != null && mark.ID == 0 && spec.Parameters != null && spec.Parameters.Length > 0)
            {
                sheet.AssignID(mark);
            }
            return mark;
        }

        /// <summary>
        /// その種類のその時間（ホールドならその間）に置くと重なるマークを返します。
        /// </summary>
        /// <param name="ignore">重なりとみなさないマーク（動かすマーク自身など）。</param>
        public static List<Mark> FindConflicts(PPDSheet sheet, int type, float time, float? endTime, ISet<Mark> ignore)
        {
            var found = new List<Mark>();
            foreach (var mark in sheet.Data[type].Values)
            {
                if (ignore != null && ignore.Contains(mark))
                {
                    continue;
                }
                var overlaps = mark.Time == time
                    || (mark is ExMark hold && hold.Time <= time && time <= hold.EndTime)
                    || (endTime is float end && time <= mark.Time && mark.Time <= end);
                if (overlaps)
                {
                    found.Add(mark);
                }
            }
            return found;
        }

        private static McpToolException Conflict(LayerViewModel layer, int type, float time, int? index, List<Mark> conflicts)
        {
            return McpToolException.InvalidArgument(string.Format(Text("McpMarkConflict"), time.ToString(CultureInfo.InvariantCulture), (MarkType)type),
                new { code = "conflict", layer = layer.Id, index, type = (MarkType)type, time, conflicts = conflicts.Select(m => Refs.Key(layer, m)).ToArray() });
        }

        #endregion

        #region 変更

        private static MarksUpdateResult Update(ToolCall call, MarksUpdateArgs args)
        {
            if (args.Updates == null || args.Updates.Length == 0)
            {
                throw McpToolException.InvalidArgument(string.Format(Text("McpRequired"), "updates"));
            }
            Refs.CheckCount(args.Updates.Length);
            var defaultLayer = Refs.Layer(args.Layer);
            var operation = Operation(call);
            var tolerance = Tolerance(args.TimeTolerance);
            var result = new MarksUpdateResult { Updated = [] };
            var explicitId = false;
            var changed = new List<Mark>();
            var outside = 0;
            for (int i = 0; i < args.Updates.Length; i++)
            {
                var update = args.Updates[i];
                if (update?.Mark == null || update.Set == null)
                {
                    throw McpToolException.InvalidArgument(string.Format(Text("McpUpdateFieldsRequired"), i));
                }
                var (layer, mark) = Refs.Mark(defaultLayer, update.Mark, tolerance);
                operation.Touch(layer);
                var sheet = layer.PPDData;
                var set = update.Set;
                if (set.X != null || set.Y != null)
                {
                    outside += Outside(set.X, set.Y) ? 1 : 0;
                    sheet.MoveMark(mark, new Vector2(set.X ?? mark.Position.X, set.Y ?? mark.Position.Y));
                }
                if (set.Angle is double angle)
                {
                    sheet.RotateMark(mark, Refs.ToRadians(angle));
                }
                if (set.Id is uint id)
                {
                    sheet.SetID(mark, id);
                    explicitId |= id != 0;
                }
                mark = ChangeTiming(layer, mark, set, args.TimeMode, i);
                if (set.Type != null || set.Time != null || set.EndTime != null)
                {
                    changed.Add(mark);
                }
                result.Updated.Add(Refs.Key(layer, mark));
            }
            if (explicitId)
            {
                WindowUtility.LayerManager.CalculateMaxID();
            }
            WarnPlacement(call, defaultLayer.PPDData, changed, outside);
            return result;
        }

        internal static bool Outside(double? x, double? y)
        {
            return x is double vx && (vx < 0 || vx > 800) || y is double vy && (vy < 0 || vy > 450);
        }

        /// <summary>
        /// 置いたマークで、ゲームで困ることを知らせます（曲の終わりより後、タイムラインに出ない種類、画面の外の位置）。
        /// </summary>
        internal static void WarnPlacement(ToolCall call, PPDSheet sheet, IEnumerable<Mark> marks, int outside)
        {
            var list = marks.ToList();
            var length = Editor.MyGame != null ? Editor.MovieLength : 0;
            var after = length > 0 ? list.Count(m => (m is ExMark hold ? hold.EndTime : m.Time) > length) : 0;
            if (after > 0)
            {
                call.Messages.Add(string.Format(Text("McpMarksAfterEnd"), after, Math.Round(length, 3).ToString(CultureInfo.InvariantCulture)));
            }
            var visible = sheet.GetVisibleRows();
            var hidden = list.Select(Refs.TypeOf).Where(t => !visible.Contains((int)t)).ToArray();
            if (hidden.Length > 0)
            {
                call.Messages.Add(string.Format(Text("McpMarksHiddenRows"), hidden.Length, string.Join(", ", hidden.Distinct())));
            }
            if (outside > 0)
            {
                call.Messages.Add(string.Format(Text("McpMarksOutside"), outside));
            }
        }

        /// <summary>
        /// 種類、時間、ホールドの終わりを変えます。
        /// </summary>
        /// <returns>変えたあとのマーク（置き直したときは新しいマーク）。</returns>
        private static Mark ChangeTiming(LayerViewModel layer, Mark mark, MarkChanges set, TimeMode timeMode, int index)
        {
            var sheet = layer.PPDData;
            var oldType = (int)mark.Type;
            var oldTime = mark.Time;
            float? oldEnd = mark is ExMark exMark ? exMark.EndTime : null;
            var newType = set.Type == null ? oldType : (int)set.Type.Value;
            var newTime = set.Time == null ? oldTime : (float)ToSeconds(set.Time.Value, timeMode, sheet);
            float? newEnd;
            if (set.RemoveHold == true)
            {
                newEnd = null;
            }
            else if (set.EndTime != null)
            {
                newEnd = (float)ToSeconds(set.EndTime.Value, timeMode, sheet);
            }
            else
            {
                newEnd = oldEnd == null ? null : oldEnd + (newTime - oldTime);
            }
            if (newType == oldType && newTime == oldTime && newEnd == oldEnd)
            {
                return mark;
            }
            CheckTimes(newTime, newEnd, index);
            var conflicts = FindConflicts(sheet, newType, newTime, newEnd, new HashSet<Mark> { mark });
            if (conflicts.Count > 0)
            {
                throw Conflict(layer, newType, newTime, index, conflicts);
            }
            var sameShape = (oldEnd == null) == (newEnd == null) && (oldEnd == null || newEnd.Value - newTime == oldEnd.Value - oldTime);
            if (sameShape)
            {
                // 同じマークのまま動かす（コマンドが途中で同じ時間にぶつからない順にする）
                if (newType != oldType && !sheet.Data[newType].ContainsKey(oldTime))
                {
                    sheet.ChangeMarkType(mark, newType);
                    if (newTime != oldTime)
                    {
                        sheet.MoveMarkInSame(mark, newTime);
                    }
                    return mark;
                }
                if (!sheet.Data[oldType].ContainsKey(newTime) || newTime == oldTime)
                {
                    if (newTime != oldTime)
                    {
                        sheet.MoveMarkInSame(mark, newTime);
                    }
                    if (newType != oldType)
                    {
                        sheet.ChangeMarkType(mark, newType);
                    }
                    return mark;
                }
            }
            // ホールドにする、ホールドをやめる、長さを変えるときは置き直す（ボタンか長押しかどうかが変わったら、GUI と同じく自動配置の印は外す）
            var spec = new MarkSpec(newType, newTime, newEnd, mark.Position.X, mark.Position.Y, mark.Rotation, mark.ID, Refs.ParametersWhenReplaced(mark, newType, newEnd != null));
            sheet.DeleteMarks([mark]);
            return AddMark(sheet, spec, false) ?? throw Conflict(layer, newType, newTime, index, []);
        }

        #endregion

        #region 削除、位置と角度

        /// <summary>
        /// 対象のマークを、レイヤーごとにまとめます。
        /// </summary>
        private static List<(LayerViewModel Layer, Mark[] Marks)> TargetsByLayer(LayerRef layerRef, TargetSpec target, double? tolerance)
        {
            var layer = Refs.Layer(layerRef);
            var targets = Refs.Target(layer, target, Tolerance(tolerance));
            Refs.CheckCount(targets.Count);
            return [.. targets.GroupBy(t => t.Layer).Select(g => (g.Key, g.Select(t => t.Mark).OrderBy(m => m.Time).ThenBy(m => (int)m.Type).ToArray()))];
        }

        private static MarksCountResult Delete(ToolCall call, MarksDeleteArgs args)
        {
            var operation = Operation(call);
            var count = 0;
            foreach (var (layer, marks) in TargetsByLayer(args.Layer, args.Target, args.TimeTolerance))
            {
                if (marks.Length == 0)
                {
                    continue;
                }
                operation.Touch(layer);
                layer.PPDData.DeleteMarks(marks);
                count += marks.Length;
            }
            return new MarksCountResult { Count = count };
        }

        private static MarksCountResult Transform(ToolCall call, MarksTransformArgs args)
        {
            var operation = Operation(call);
            var count = 0;
            var skipped = 0;
            foreach (var (layer, marks) in TargetsByLayer(args.Layer, args.Target, args.TimeTolerance))
            {
                if (marks.Length == 0)
                {
                    continue;
                }
                operation.Touch(layer);
                var sheet = layer.PPDData;
                switch (args.Op)
                {
                    case TransformOp.Move:
                        foreach (var mark in marks)
                        {
                            sheet.MoveMark(mark, mark.Position + new Vector2(args.Dx ?? 0, args.Dy ?? 0));
                        }
                        count += marks.Length;
                        break;
                    case TransformOp.Rotate:
                        var delta = Refs.ToRadians(Require(args.DeltaAngle, "deltaAngle"));
                        foreach (var mark in marks)
                        {
                            sheet.RotateMark(mark, mark.Rotation + delta);
                        }
                        count += marks.Length;
                        break;
                    case TransformOp.SetPosition:
                        if (args.X == null && args.Y == null)
                        {
                            throw McpToolException.InvalidArgument(string.Format(Text("McpRequired"), "x / y"));
                        }
                        foreach (var mark in marks)
                        {
                            sheet.MoveMark(mark, new Vector2(args.X ?? mark.Position.X, args.Y ?? mark.Position.Y));
                        }
                        count += marks.Length;
                        break;
                    case TransformOp.SetAngle:
                        var angle = Refs.ToRadians(Require(args.Angle, "angle"));
                        foreach (var mark in marks)
                        {
                            sheet.RotateMark(mark, angle);
                        }
                        count += marks.Length;
                        break;
                    case TransformOp.Mirror:
                        count += Mirror(sheet, marks, args);
                        break;
                    case TransformOp.InterpolatePosition:
                        count += InterpolatePosition(sheet, marks);
                        break;
                    case TransformOp.InterpolateAngleCw:
                        count += InterpolateAngle(sheet, marks, true);
                        break;
                    case TransformOp.InterpolateAngleCcw:
                        count += InterpolateAngle(sheet, marks, false);
                        break;
                    case TransformOp.CopyPreviousAngle:
                    case TransformOp.CopyPreviousPosition:
                        foreach (var mark in marks)
                        {
                            var row = sheet.Data[(int)mark.Type];
                            var index = row.IndexOfValue(mark);
                            if (index <= 0)
                            {
                                skipped++;
                                continue;
                            }
                            var previous = row.Values[index - 1];
                            if (args.Op == TransformOp.CopyPreviousAngle)
                            {
                                sheet.RotateMark(mark, previous.Rotation);
                            }
                            else
                            {
                                sheet.MoveMark(mark, previous.Position);
                            }
                            count++;
                        }
                        break;
                }
            }
            return new MarksCountResult { Count = count, Skipped = skipped == 0 ? null : skipped };
        }

        private static float Require(double? value, string name)
        {
            return value is double v ? (float)v : throw McpToolException.InvalidArgument(string.Format(Text("McpRequired"), name));
        }

        private static int Mirror(PPDSheet sheet, Mark[] marks, MarksTransformArgs args)
        {
            var axis = args.Axis ?? MirrorAxis.Vertical;
            var centerX = args.CenterX ?? 400;
            var centerY = args.CenterY ?? 225;
            var withAngle = args.WithAngle ?? true;
            foreach (var mark in marks)
            {
                var position = mark.Position;
                if (axis != MirrorAxis.Horizontal)
                {
                    position.X = 2 * centerX - position.X;
                }
                if (axis != MirrorAxis.Vertical)
                {
                    position.Y = 2 * centerY - position.Y;
                }
                sheet.MoveMark(mark, position);
                if (withAngle)
                {
                    var rotation = axis switch
                    {
                        MirrorAxis.Vertical => (float)Math.PI - mark.Rotation,
                        MirrorAxis.Horizontal => -mark.Rotation,
                        _ => mark.Rotation + (float)Math.PI,
                    };
                    sheet.RotateMark(mark, rotation);
                }
            }
            return marks.Length;
        }

        // PPDSheet.InterpolatePosition と同じ式を、対象のマークに使う
        private static int InterpolatePosition(PPDSheet sheet, Mark[] marks)
        {
            CheckInterpolation(marks);
            Vector2 startPosition = marks[0].Position, endPosition = marks[^1].Position;
            float startTime = marks[0].Time, endTime = marks[^1].Time;
            foreach (var mark in marks)
            {
                var position = new Vector2((startPosition.X * (endTime - mark.Time) + endPosition.X * (mark.Time - startTime)) / (endTime - startTime),
                    (startPosition.Y * (endTime - mark.Time) + endPosition.Y * (mark.Time - startTime)) / (endTime - startTime));
                sheet.MoveMark(mark, position);
            }
            return marks.Length;
        }

        // PPDSheet.InterpolateAngle と同じ式を、対象のマークに使う
        private static int InterpolateAngle(PPDSheet sheet, Mark[] marks, bool clockwise)
        {
            CheckInterpolation(marks);
            float startAngle = marks[0].Rotation, endAngle = marks[^1].Rotation;
            float startTime = marks[0].Time, endTime = marks[^1].Time;
            if (clockwise)
            {
                endAngle -= (float)(Math.PI * 2);
            }
            foreach (var mark in marks)
            {
                sheet.RotateMark(mark, (startAngle * (endTime - mark.Time) + endAngle * (mark.Time - startTime)) / (endTime - startTime));
            }
            return marks.Length;
        }

        private static void CheckInterpolation(Mark[] marks)
        {
            if (marks.Length < 2 || marks[0].Time == marks[^1].Time)
            {
                throw McpToolException.InvalidArgument(Text("McpInterpolationNeedsTwo"));
            }
        }

        #endregion

        #region 時間

        private static MarksShiftResult Shift(ToolCall call, MarksShiftArgs args)
        {
            var operation = Operation(call);
            var result = new MarksShiftResult { Skipped = [] };
            foreach (var (layer, marks) in TargetsByLayer(args.Layer, args.Target, args.TimeTolerance))
            {
                var sheet = layer.PPDData;
                var delta = (float)ToSecondsSpan(args.Delta, args.TimeMode, sheet);
                if (delta == 0 || marks.Length == 0)
                {
                    result.Unchanged += marks.Length;
                    continue;
                }
                var moves = marks.ToDictionary(m => m, m => m.Time + delta);
                var moved = ResolveMoves(layer, moves, args.OnConflict, result);
                operation.Touch(layer);
                // 動かす先が、まだ動かしていないマークの時間にならない順にする
                foreach (var mark in delta > 0 ? moved.OrderByDescending(m => m.Time) : moved.OrderBy(m => m.Time))
                {
                    sheet.MoveMarkInSame(mark, moves[mark]);
                }
                result.Moved += moved.Count;
            }
            return result;
        }

        private static MarksShiftResult SnapToGrid(ToolCall call, MarksSnapArgs args)
        {
            var operation = Operation(call);
            var result = new MarksShiftResult { Skipped = [] };
            foreach (var (layer, marks) in TargetsByLayer(args.Layer, args.Target ?? new TargetSpec { All = true }, args.TimeTolerance))
            {
                var sheet = layer.PPDData;
                var moves = new Dictionary<Mark, float>();
                foreach (var mark in marks)
                {
                    var time = ToolSupport.Snap(mark.Time, sheet);
                    if (time != mark.Time)
                    {
                        moves[mark] = time;
                    }
                }
                result.Unchanged += marks.Length - moves.Count;
                if (moves.Count == 0)
                {
                    continue;
                }
                var moved = ResolveMoves(layer, moves, args.OnConflict, result);
                if (moved.Count == 0)
                {
                    continue;
                }
                operation.Touch(layer);
                var times = new Dictionary<Mark, float[]>();
                foreach (var mark in moved)
                {
                    var time = moves[mark];
                    times[mark] = mark is ExMark hold ? [time, hold.EndTime - hold.Time + time] : [time];
                }
                sheet.ForceToNearBar(times);
                result.Moved += moved.Count;
            }
            return result;
        }

        /// <summary>
        /// 動かす先が空いているかを調べ、動かせるマークを返します。動かせないマークは、onConflict が skip なら動かさずに残し、error ならエラーにします。
        /// </summary>
        private static List<Mark> ResolveMoves(LayerViewModel layer, Dictionary<Mark, float> moves, ConflictMode onConflict, MarksShiftResult result)
        {
            var sheet = layer.PPDData;
            var moving = new HashSet<Mark>(moves.Keys);
            while (true)
            {
                var blocked = new List<(Mark Mark, string Reason)>();
                foreach (var mark in moving)
                {
                    var time = moves[mark];
                    float? end = mark is ExMark hold ? hold.EndTime - hold.Time + time : null;
                    if (!(time >= 0))
                    {
                        blocked.Add((mark, "negative_time"));
                        continue;
                    }
                    // 動かさないマークとの重なり
                    if (FindConflicts(sheet, (int)mark.Type, time, end, moving).Count > 0)
                    {
                        blocked.Add((mark, "conflict"));
                        continue;
                    }
                    // 動かすマークどうしの重なり（同じ時間か、ホールドの間）
                    foreach (var other in moving)
                    {
                        if (other == mark || other.Type != mark.Type)
                        {
                            continue;
                        }
                        var otherTime = moves[other];
                        float? otherEnd = other is ExMark otherHold ? otherHold.EndTime - otherHold.Time + otherTime : null;
                        if (otherTime == time || (otherEnd is float oe && otherTime <= time && time <= oe) || (end is float e && time <= otherTime && otherTime <= e))
                        {
                            blocked.Add((mark, "conflict"));
                            break;
                        }
                    }
                }
                if (blocked.Count == 0)
                {
                    return [.. moving];
                }
                if (onConflict != ConflictMode.Skip)
                {
                    var (mark, reason) = blocked[0];
                    var error = Conflict(layer, (int)mark.Type, moves[mark], null, FindConflicts(sheet, (int)mark.Type, moves[mark], null, new HashSet<Mark> { mark }));
                    throw reason == "negative_time"
                        ? McpToolException.InvalidArgument(string.Format(Text("McpNegativeTime"), moves[mark].ToString(CultureInfo.InvariantCulture)), error.Details)
                        : error;
                }
                // 動かせないマークはそのままにして、ほかのマークをもう一度調べる
                foreach (var (mark, reason) in blocked.DistinctBy(b => b.Mark))
                {
                    moving.Remove(mark);
                    result.Skipped.Add(new SkippedMark { Type = Refs.TypeOf(mark), Time = mark.Time, Reason = reason });
                }
            }
        }

        #endregion

        #region ホールド、種類、ID、パラメーター

        private static MarksAddResult Hold(ToolCall call, MarksHoldArgs args)
        {
            var layer = Refs.Layer(args.Layer);
            var tolerance = Tolerance(args.TimeTolerance);
            var operation = Operation(call);
            var result = new MarksAddResult { Added = [], Skipped = [] };
            if (args.Action == HoldAction.Fuse)
            {
                if (args.Marks == null || args.Marks.Length != 2)
                {
                    throw McpToolException.InvalidArgument(Text("McpFuseNeedsTwo"));
                }
                var first = Refs.Mark(layer, args.Marks[0], tolerance);
                var second = Refs.Mark(layer, args.Marks[1], tolerance);
                if (first.Layer != second.Layer || first.Mark.Type != second.Mark.Type || first.Mark is ExMark || second.Mark is ExMark || first.Mark.Time == second.Mark.Time)
                {
                    throw McpToolException.InvalidArgument(Text("McpFuseNeedsTwo"));
                }
                layer = first.Layer;
                var (start, end) = first.Mark.Time < second.Mark.Time ? (first.Mark, second.Mark) : (second.Mark, first.Mark);
                var sheet = layer.PPDData;
                var between = sheet.Data[(int)start.Type].Values.Where(m => m != start && m != end && m.Time >= start.Time && m.Time <= end.Time).ToList();
                if (between.Count > 0)
                {
                    throw Conflict(layer, (int)start.Type, start.Time, null, between);
                }
                operation.Touch(layer);
                // PPDSheet.FusionMarks と同じく、始まりのマークの位置、角度、ID、パラメーターを使う（長押しにしたので、自動配置の印は外す）
                var spec = new MarkSpec((int)start.Type, start.Time, end.Time, start.Position.X, start.Position.Y, start.Rotation, start.ID,
                    Refs.ParametersWhenReplaced(start, (int)start.Type, true));
                sheet.DeleteMarks([start, end]);
                result.Added.Add(Refs.Key(layer, AddMark(sheet, spec, false)));
            }
            else
            {
                var (holdLayer, mark) = Refs.Mark(layer, args.Mark ?? throw McpToolException.InvalidArgument(string.Format(Text("McpRequired"), "mark")), tolerance);
                if (mark is not ExMark hold)
                {
                    throw McpToolException.InvalidArgument(Text("McpNotHold"));
                }
                var sheet = holdLayer.PPDData;
                operation.Touch(holdLayer);
                // PPDSheet.DeFusionExMark と同じく、終わりのマークには ID とパラメーターを付けない（長押しをやめたので、自動配置の印は外す）
                sheet.DeleteMarks([hold]);
                var head = AddMark(sheet, new MarkSpec((int)hold.Type, hold.Time, null, hold.Position.X, hold.Position.Y, hold.Rotation, hold.ID,
                    Refs.ParametersWhenReplaced(hold, (int)hold.Type, false)), false);
                var tail = AddMark(sheet, new MarkSpec((int)hold.Type, hold.EndTime, null, hold.Position.X, hold.Position.Y, hold.Rotation, 0, null), false);
                result.Added.Add(Refs.Key(holdLayer, head));
                result.Added.Add(Refs.Key(holdLayer, tail));
            }
            return result;
        }

        private static EditResult Swap(ToolCall call, MarksSwapArgs args)
        {
            var layer = Refs.Layer(args.Layer);
            if (args.First == args.Second)
            {
                throw McpToolException.InvalidArgument(Text("McpSwapSameType"));
            }
            Operation(call).Touch(layer);
            layer.PPDData.Swap(Refs.ToButtonType(args.First), Refs.ToButtonType(args.Second));
            return new EditResult();
        }

        private static MarksCountResult Ids(ToolCall call, MarksIdsArgs args)
        {
            var operation = Operation(call);
            var count = 0;
            var groups = TargetsByLayer(args.Layer, args.Target, args.TimeTolerance);
            // 自動配置の印は見せていないパラメーターなので数えない（GUI と同じく、ID といっしょに外す）
            if (args.Action == IdAction.Unassign && args.RemoveParameters != true && groups.Any(g => g.Marks.Any(m => m.ID != 0 && AutoPlacementFlag.Visible(m.Parameters).Any())))
            {
                throw McpToolException.InvalidArgument(Text("McpUnassignHasParameters"));
            }
            foreach (var (layer, marks) in groups)
            {
                var sheet = layer.PPDData;
                foreach (var mark in marks)
                {
                    if (args.Action == IdAction.Assign)
                    {
                        if (mark.ID == 0 || args.Reassign == true)
                        {
                            operation.Touch(layer);
                            sheet.AssignID(mark);
                            count++;
                        }
                    }
                    else if (mark.ID != 0 || mark.Parameters.Length > 0)
                    {
                        operation.Touch(layer);
                        sheet.UnassignID(mark);
                        count++;
                    }
                }
            }
            return new MarksCountResult { Count = count };
        }

        internal static MarksCountResult Parameters(ToolCall call, MarksParametersArgs args)
        {
            if ((args.Set == null || args.Set.Count == 0) && (args.Remove == null || args.Remove.Length == 0))
            {
                throw McpToolException.InvalidArgument(string.Format(Text("McpRequired"), "set / remove"));
            }
            foreach (var key in (args.Remove ?? []).Concat(args.Set?.Keys ?? Enumerable.Empty<string>()))
            {
                Refs.CheckParameterKey(key);
            }
            var operation = Operation(call);
            var count = 0;
            foreach (var (layer, marks) in TargetsByLayer(args.Layer, args.Target, args.TimeTolerance))
            {
                var sheet = layer.PPDData;
                foreach (var mark in marks)
                {
                    var changed = false;
                    foreach (var key in args.Remove ?? [])
                    {
                        if (mark.Parameters.Any(p => p.Key == key))
                        {
                            operation.Touch(layer);
                            sheet.RemoveParameter(mark, key);
                            changed = true;
                        }
                    }
                    foreach (var pair in args.Set ?? [])
                    {
                        if (string.IsNullOrEmpty(pair.Key))
                        {
                            throw McpToolException.InvalidArgument(string.Format(Text("McpRequired"), "set key"));
                        }
                        if (mark[pair.Key] != (pair.Value ?? ""))
                        {
                            operation.Touch(layer);
                            sheet.ChangeParameter(mark, pair.Key, pair.Value ?? "");
                            changed = true;
                        }
                    }
                    if (changed)
                    {
                        count++;
                    }
                }
            }
            return new MarksCountResult { Count = count };
        }

        #endregion

        #region コピーバッファー

        private static MarksClipboardResult Clipboard(ToolCall call, MarksClipboardArgs args)
        {
            var seekmain = WindowUtility.Seekmain;
            switch (args.Action)
            {
                case ClipboardAction.Copy:
                    {
                        var layer = Refs.Layer(args.Layer);
                        var marks = Refs.TargetInLayer(layer, args.Target ?? new TargetSpec { Selection = true }, Tolerance(args.TimeTolerance))
                            .OrderBy(m => m.Time).ThenBy(m => (int)m.Type).ToArray();
                        Refs.CheckCount(marks.Length);
                        if (marks.Length == 0)
                        {
                            throw McpToolException.InvalidArgument(Text("McpNoTargetMarks"));
                        }
                        seekmain.CopyToBuffer(marks);
                        return new MarksClipboardResult { Count = seekmain.CopyBuffer?.Length ?? 0 };
                    }
                case ClipboardAction.Paste:
                    {
                        var buffer = seekmain.CopyBuffer;
                        if (buffer == null || buffer.Length == 0)
                        {
                            throw McpToolException.InvalidArgument(Text("McpCopyBufferEmpty"));
                        }
                        var layer = Refs.Layer(args.Layer);
                        var sheet = layer.PPDData;
                        var time = (float)ToSeconds(args.Time ?? throw McpToolException.InvalidArgument(string.Format(Text("McpRequired"), "time")), args.TimeMode, sheet);
                        var rowManager = WindowUtility.TimeLineForm.RowManager;
                        var rowIndex = args.Type is MarkType type
                            ? rowManager.GetRowIndexFromType((int)type)
                            : buffer.Min(m => rowManager.GetRowIndexFromType((int)m.ButtonType));
                        if (rowIndex < 0)
                        {
                            throw McpToolException.InvalidArgument(Text("McpRowHidden"));
                        }
                        Operation(call).Touch(layer);
                        var pasted = seekmain.PasteCopyBuffer(sheet, time, rowIndex);
                        return new MarksClipboardResult { Count = buffer.Length, Pasted = [.. pasted.Select(m => Refs.Key(layer, m))] };
                    }
                default:
                    seekmain.ClearCopyBuffer();
                    return new MarksClipboardResult { Count = 0 };
            }
        }

        #endregion
    }

    #region 引数と結果

    internal enum MarkListFormat
    {
        [JsonStringEnumMemberName("objects")]
        Objects,
        [JsonStringEnumMemberName("compact")]
        Compact,
    }

    internal enum SnapMode
    {
        [JsonStringEnumMemberName("none")]
        None,
        [JsonStringEnumMemberName("grid")]
        Grid,
    }

    internal enum TransformOp
    {
        [JsonStringEnumMemberName("move")]
        Move,
        [JsonStringEnumMemberName("rotate")]
        Rotate,
        [JsonStringEnumMemberName("set_position")]
        SetPosition,
        [JsonStringEnumMemberName("set_angle")]
        SetAngle,
        [JsonStringEnumMemberName("mirror")]
        Mirror,
        [JsonStringEnumMemberName("interpolate_position")]
        InterpolatePosition,
        [JsonStringEnumMemberName("interpolate_angle_cw")]
        InterpolateAngleCw,
        [JsonStringEnumMemberName("interpolate_angle_ccw")]
        InterpolateAngleCcw,
        [JsonStringEnumMemberName("copy_previous_angle")]
        CopyPreviousAngle,
        [JsonStringEnumMemberName("copy_previous_position")]
        CopyPreviousPosition,
    }

    internal enum MirrorAxis
    {
        [JsonStringEnumMemberName("vertical")]
        Vertical,
        [JsonStringEnumMemberName("horizontal")]
        Horizontal,
        [JsonStringEnumMemberName("point")]
        Point,
    }

    internal enum HoldAction
    {
        [JsonStringEnumMemberName("fuse")]
        Fuse,
        [JsonStringEnumMemberName("defuse")]
        Defuse,
    }

    internal enum IdAction
    {
        [JsonStringEnumMemberName("assign")]
        Assign,
        [JsonStringEnumMemberName("unassign")]
        Unassign,
    }

    internal enum ClipboardAction
    {
        [JsonStringEnumMemberName("copy")]
        Copy,
        [JsonStringEnumMemberName("paste")]
        Paste,
        [JsonStringEnumMemberName("clear")]
        Clear,
    }

    internal class LayerTargetArgs
    {
        [Description("Layer: index (0 = top) or id like \"L3\". Omit for the selected layer. Marks given by reference may name other layers.")]
        public LayerRef Layer { get; set; }

        [Description("Seconds within which a mark time matches when it is not exact (default 0.0005).")]
        public double? TimeTolerance { get; set; }
    }

    internal sealed class MarksListArgs : LayerTargetArgs
    {
        [Description("Start time in seconds (inclusive).")]
        public double? From { get; set; }

        [Description("End time in seconds (inclusive).")]
        public double? To { get; set; }

        [Description("Mark types to include. Omit for all.")]
        public MarkType[] Types { get; set; }

        [Description("Which marks to list instead of a range (e.g. \"selection\").")]
        public TargetSpec Target { get; set; }

        [Description("Include the parameters of each mark.")]
        public bool? IncludeParameters { get; set; }

        [Description("objects (default) or compact (rows of values; fewer tokens).")]
        public MarkListFormat Format { get; set; }

        [Description("nextCursor of the previous page.")]
        public string Cursor { get; set; }

        [Description("Marks per page (max 500 for objects, 2000 for compact).")]
        public int? Limit { get; set; }

        [Description("beats: from/to are beats, and each mark also gets its beat numbers on the layer's grid. Default seconds.")]
        public TimeMode TimeMode { get; set; }
    }

    internal sealed class MarksCheckArgs
    {
        [Description("Layer to check. Omit to check all visible layers together (as the game plays them).")]
        public LayerRef Layer { get; set; }

        [Description("Start time in seconds (inclusive).")]
        public double? From { get; set; }

        [Description("End time in seconds (inclusive).")]
        public double? To { get; set; }

        [Description("Only these problems: after_end, hidden_type, too_close, overlap, edge.")]
        public string[] Codes { get; set; }

        [Description("overlap: marks closer than this many pixels overlap (default 40).")]
        public double? OverlapDistance { get; set; }

        [Description("overlap: compare with marks up to this many seconds after a mark (or the end of a hold) (default 1).")]
        public double? OverlapWindow { get; set; }

        [Description("Problems to return (default 100, max 1000).")]
        public int? Limit { get; set; }
    }

    internal sealed class MarksCheckResult
    {
        [Description("Number of marks checked.")]
        public int Checked { get; init; }

        public LayerSummary[] Layers { get; init; }

        [Description("Length of the song in seconds (0 when unknown).")]
        public double MovieLength { get; init; }

        [Description("Types the timeline shows (others are hidden_type).")]
        public MarkType[] TimelineTypes { get; init; }

        [Description("Number of problems by code (all of them, also beyond limit).")]
        public Dictionary<string, int> Counts { get; init; }

        [Description("Problems in time order.")]
        public ChartProblem[] Problems { get; init; }

        [Description("true when there are more problems than limit.")]
        public bool? Truncated { get; init; }
    }

    internal sealed class MarksListResult
    {
        public LayerSummary Layer { get; init; }

        [Description("Number of matching marks (all pages).")]
        public int Total { get; init; }

        [Description("Marks (format objects).")]
        public MarkDto[] Marks { get; init; }

        [Description("Column names of rows (format compact).")]
        public string[] Columns { get; init; }

        [Description("Marks as rows of values in the order of columns (format compact).")]
        public object[][] Rows { get; init; }

        [Description("Cursor for the next page, or absent at the end.")]
        public string NextCursor { get; init; }
    }

    internal sealed class NewMark
    {
        [Description("Mark type.")]
        public MarkType? Type { get; set; }

        [Description("Time in seconds (or beats with timeMode beats).")]
        public double? Time { get; set; }

        [Description("End time of a hold. Omit for a normal mark.")]
        public double? EndTime { get; set; }

        [Description("X on the game screen (0-800). Default 400.")]
        public float? X { get; set; }

        [Description("Y on the game screen (0-450). Default 225.")]
        public float? Y { get; set; }

        [Description("Angle in degrees, as in the Property dock. Default 0.")]
        public double? Angle { get; set; }

        [Description("Mark ID. Default 0 (none); a mark with parameters gets a new ID.")]
        public uint? Id { get; set; }

        [Description("Parameters (key-value strings) read by scripts. The key __ap__ is reserved for the editor.")]
        public Dictionary<string, string> Parameters { get; set; }
    }

    internal sealed class MarksAddArgs
    {
        [Description("Layer: index (0 = top) or id like \"L3\". Omit for the selected layer.")]
        public LayerRef Layer { get; set; }

        [Description("Marks to add (up to 5000).")]
        public NewMark[] Marks { get; set; }

        [Description("Unit of time and endTime. Default seconds.")]
        public TimeMode TimeMode { get; set; }

        [Description("none (default) or grid: round times to the nearest line of the layer's grid.")]
        public SnapMode Snap { get; set; }

        [Description("When the place is taken: error (default, nothing is added), replace (delete the marks in the way) or skip.")]
        public ConflictMode OnConflict { get; set; }

        [Description("Select the last added mark in the editor.")]
        public bool? Select { get; set; }
    }

    internal sealed class SkippedMark
    {
        [Description("Index in the input, if any.")]
        public int? Index { get; init; }

        public MarkType Type { get; init; }

        public float Time { get; init; }

        [Description("conflict or negative_time.")]
        public string Reason { get; init; }
    }

    internal sealed class MarksAddResult : EditResult
    {
        [Description("Marks that were added.")]
        public List<MarkKey> Added { get; init; }

        [Description("Input marks that were not added (onConflict skip).")]
        public List<SkippedMark> Skipped { get; init; }

        [Description("Number of existing marks deleted by onConflict replace.")]
        public int Replaced { get; set; }
    }

    internal sealed class MarkChanges
    {
        [Description("New type.")]
        public MarkType? Type { get; set; }

        [Description("New time (a hold keeps its length unless endTime is given).")]
        public double? Time { get; set; }

        [Description("New end time: makes the mark a hold or changes the hold's end.")]
        public double? EndTime { get; set; }

        [Description("true: make a hold a normal mark.")]
        public bool? RemoveHold { get; set; }

        public float? X { get; set; }

        public float? Y { get; set; }

        [Description("Angle in degrees.")]
        public double? Angle { get; set; }

        [Description("Mark ID (0 removes it; parameters stay).")]
        public uint? Id { get; set; }
    }

    internal sealed class MarkUpdate
    {
        [Description("The mark to change.")]
        public MarkRef Mark { get; set; }

        [Description("The values to change.")]
        public MarkChanges Set { get; set; }
    }

    internal sealed class MarksUpdateArgs : LayerTargetArgs
    {
        [Description("Changes, applied in order (up to 5000).")]
        public MarkUpdate[] Updates { get; set; }

        [Description("Unit of time and endTime. Default seconds.")]
        public TimeMode TimeMode { get; set; }
    }

    internal sealed class MarksUpdateResult : EditResult
    {
        [Description("The changed marks after the change, in input order.")]
        public List<MarkKey> Updated { get; init; }
    }

    internal sealed class MarksDeleteArgs : LayerTargetArgs
    {
        public TargetSpec Target { get; set; }
    }

    internal sealed class MarksCountResult : EditResult
    {
        [Description("Number of marks changed.")]
        public int Count { get; init; }

        [Description("Number of target marks that could not be changed (no previous mark).")]
        public int? Skipped { get; init; }
    }

    internal sealed class MarksTransformArgs : LayerTargetArgs
    {
        public TargetSpec Target { get; set; }

        [JsonRequired]
        public TransformOp Op { get; set; }

        [Description("move: pixels to the right.")]
        public float? Dx { get; set; }

        [Description("move: pixels down.")]
        public float? Dy { get; set; }

        [Description("rotate: degrees to add.")]
        public double? DeltaAngle { get; set; }

        [Description("set_position: new x.")]
        public float? X { get; set; }

        [Description("set_position: new y.")]
        public float? Y { get; set; }

        [Description("set_angle: new angle in degrees.")]
        public double? Angle { get; set; }

        [Description("mirror: vertical (flip left-right, default), horizontal (flip up-down) or point.")]
        public MirrorAxis? Axis { get; set; }

        [Description("mirror: x of the axis or point. Default 400.")]
        public float? CenterX { get; set; }

        [Description("mirror: y of the axis or point. Default 225.")]
        public float? CenterY { get; set; }

        [Description("mirror: also mirror the angles. Default true.")]
        public bool? WithAngle { get; set; }
    }

    internal sealed class MarksShiftArgs : LayerTargetArgs
    {
        public TargetSpec Target { get; set; }

        [Description("Amount to move: seconds, or beats with timeMode beats. Negative moves earlier.")]
        [JsonRequired]
        public double Delta { get; set; }

        [Description("Unit of delta. Default seconds.")]
        public TimeMode TimeMode { get; set; }

        [Description("When the new place is taken: error (default) or skip (leave those marks).")]
        public ConflictMode OnConflict { get; set; }
    }

    internal sealed class MarksSnapArgs : LayerTargetArgs
    {
        [Description("Default: all marks of the layer.")]
        public TargetSpec Target { get; set; }

        [Description("When the new place is taken: error (default) or skip (leave those marks).")]
        public ConflictMode OnConflict { get; set; }
    }

    internal sealed class MarksShiftResult : EditResult
    {
        public int Moved { get; set; }

        [Description("Target marks that did not need to move.")]
        public int Unchanged { get; set; }

        [Description("Target marks left in place (onConflict skip).")]
        public List<SkippedMark> Skipped { get; init; }
    }

    internal sealed class MarksHoldArgs : LayerTargetArgs
    {
        [JsonRequired]
        public HoldAction Action { get; set; }

        [Description("fuse: the two marks to join.")]
        public MarkRef[] Marks { get; set; }

        [Description("defuse: the hold to split.")]
        public MarkRef Mark { get; set; }
    }

    internal sealed class MarksSwapArgs
    {
        [Description("Layer: index (0 = top) or id like \"L3\". Omit for the selected layer.")]
        public LayerRef Layer { get; set; }

        [JsonRequired]
        public MarkType First { get; set; }

        [JsonRequired]
        public MarkType Second { get; set; }
    }

    internal sealed class MarksIdsArgs : LayerTargetArgs
    {
        [JsonRequired]
        public IdAction Action { get; set; }

        public TargetSpec Target { get; set; }

        [Description("assign: give new IDs also to marks that have one.")]
        public bool? Reassign { get; set; }

        [Description("unassign: also remove parameters (required when a target mark has parameters).")]
        public bool? RemoveParameters { get; set; }
    }

    internal sealed class MarksParametersArgs : LayerTargetArgs
    {
        public TargetSpec Target { get; set; }

        [Description("Parameters to set.")]
        public Dictionary<string, string> Set { get; set; }

        [Description("Parameter keys to remove.")]
        public string[] Remove { get; set; }
    }

    internal sealed class MarksClipboardArgs : LayerTargetArgs
    {
        [JsonRequired]
        public ClipboardAction Action { get; set; }

        [Description("copy: marks to copy. Default: the selection.")]
        public TargetSpec Target { get; set; }

        [Description("paste: time of the first mark.")]
        public double? Time { get; set; }

        [Description("paste: unit of time. Default seconds.")]
        public TimeMode TimeMode { get; set; }

        [Description("paste: row (type) where the top copied row goes. Default: the row of the first copied mark.")]
        public MarkType? Type { get; set; }
    }

    internal sealed class MarksClipboardResult : EditResult
    {
        [Description("Marks in the copy buffer.")]
        public int Count { get; init; }

        [Description("paste: the pasted marks (marks whose place was taken or past the movie end are not pasted).")]
        public MarkKey[] Pasted { get; init; }
    }

    #endregion
}
