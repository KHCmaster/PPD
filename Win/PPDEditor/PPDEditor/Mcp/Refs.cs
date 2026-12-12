using PPDEditor.Command.PPDSheet;
using PPDEditor.ViewModels.Docks;
using PPDFramework;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace PPDEditor.Mcp
{
    /// <summary>
    /// レイヤー、マーク、対象の指定を、エディターのものに変えます（UI のスレッドで使う）。
    /// </summary>
    internal static class Refs
    {
        /// <summary>
        /// 時間が完全に一致しないときに探す範囲（秒）の既定値です。
        /// </summary>
        public const double DefaultTolerance = 0.0005;

        /// <summary>
        /// 1 回に変えられるマークの数です。
        /// </summary>
        public const int MaxMarksPerCall = 5000;

        private static LayerManagerViewModel Manager
        {
            get { return WindowUtility.LayerManager.ViewModel; }
        }

        /// <summary>
        /// レイヤーを探します。省略したときは選んでいるレイヤーです。
        /// </summary>
        public static LayerViewModel Layer(LayerRef layerRef)
        {
            return Layer(Manager, layerRef);
        }

        public static LayerViewModel Layer(LayerManagerViewModel manager, LayerRef layerRef)
        {
            if (layerRef == null)
            {
                return manager.SelectedLayer ?? throw McpToolException.NotFound(McpToolException.Text("McpWhatLayer"), new { layer = "selected" });
            }
            if (layerRef.Id != null)
            {
                return manager.Layers.FirstOrDefault(l => string.Equals(l.Id, layerRef.Id, StringComparison.OrdinalIgnoreCase))
                    ?? throw McpToolException.NotFound(McpToolException.Text("McpWhatLayer"), new { layer = layerRef.Id });
            }
            var index = layerRef.Index ?? -1;
            if (index < 0 || index >= manager.DisplayLayers.Count)
            {
                throw McpToolException.NotFound(McpToolException.Text("McpWhatLayer"), new { layer = index, count = manager.DisplayLayers.Count });
            }
            return manager.DisplayLayers[index];
        }

        /// <summary>
        /// レイヤーのドックで上から数えた番号です。
        /// </summary>
        public static int IndexOf(LayerViewModel layer)
        {
            return Manager.DisplayLayers.IndexOf(layer);
        }

        public static LayerSummary Summary(LayerViewModel layer)
        {
            return new LayerSummary { Index = IndexOf(layer), Id = layer.Id, Name = layer.DisplayName };
        }

        /// <summary>
        /// マークを探します。
        /// </summary>
        /// <param name="defaultLayer">マークの指定にレイヤーがないときのレイヤー。</param>
        public static (LayerViewModel Layer, Mark Mark) Mark(LayerViewModel defaultLayer, MarkRef markRef, double tolerance)
        {
            if (markRef == null)
            {
                throw McpToolException.InvalidArgument(McpToolException.Text("McpMarkRefRequired"));
            }
            var layer = markRef.Layer == null ? defaultLayer : Layer(markRef.Layer);
            var sheet = layer.PPDData;
            if (markRef.Id is uint id && id != 0 && (markRef.Type == null || markRef.Time == null))
            {
                var found = sheet.Data.SelectMany(row => row.Values).Where(m => m.ID == id).ToArray();
                if (found.Length == 0)
                {
                    throw McpToolException.NotFound(string.Format(McpToolException.Text("McpWhatMarkId"), id), new { layer = layer.Id, id });
                }
                if (found.Length > 1)
                {
                    throw McpToolException.Ambiguous(string.Format(McpToolException.Text("McpWhatMarkId"), id),
                        new { layer = layer.Id, id, candidates = found.Select(m => Key(layer, m)).ToArray() });
                }
                return (layer, found[0]);
            }
            if (markRef.Type == null || markRef.Time == null)
            {
                throw McpToolException.InvalidArgument(McpToolException.Text("McpMarkRefRequired"));
            }
            var type = markRef.Type.Value;
            var list = sheet.Data[(int)type];
            var index = FindTime(list.Keys, markRef.Time.Value, tolerance, out var candidates);
            var what = string.Format(McpToolException.Text("McpWhatMark"), markRef.Time.Value.ToString(CultureInfo.InvariantCulture), type);
            if (index == NotFoundIndex)
            {
                // 時間の書き間違い（丸めた値や、拍のつもりの値）を直せるように、近くのマークを返す
                throw McpToolException.NotFound(what, new { layer = layer.Id, type, time = markRef.Time.Value, nearest = Nearest(layer, type, markRef.Time.Value) });
            }
            if (index == AmbiguousIndex)
            {
                throw McpToolException.Ambiguous(what, new { layer = layer.Id, type, time = markRef.Time.Value, candidates });
            }
            return (layer, list.Values[index]);
        }

        public const int NotFoundIndex = -1;
        public const int AmbiguousIndex = -2;

        /// <summary>
        /// 見つからなかったマークの代わりの候補です: 同じ種類の前後のマークと、ほかの種類で 0.1 秒以内のマーク（近い順に 5 つまで）。
        /// </summary>
        public static MarkKey[] Nearest(LayerViewModel layer, MarkType type, double time)
        {
            var sheet = layer.PPDData;
            var keys = sheet.Data[(int)type].Keys;
            var index = LowerBound(keys, (float)time);
            var sameType = new[] { index - 1, index }.Where(i => i >= 0 && i < keys.Count).Select(i => sheet.Data[(int)type].Values[i]);
            var otherTypes = sheet.Data.Where((row, t) => t != (int)type)
                .SelectMany(row => row.Values.Where(m => Math.Abs(m.Time - time) <= 0.1));
            return [.. sameType.Concat(otherTypes).OrderBy(m => Math.Abs(m.Time - time)).Take(5).Select(m => Key(layer, m))];
        }

        /// <summary>
        /// 時間の並び（小さい順）から、時間が一致するものを探します。完全に一致しなければ、許容範囲の中で探します。
        /// </summary>
        /// <returns>見つかった番号。ないときは <see cref="NotFoundIndex"/>、2 つ以上あるときは <see cref="AmbiguousIndex"/>。</returns>
        public static int FindTime(IList<float> keys, double time, double tolerance, out float[] candidates)
        {
            candidates = [];
            var exact = (float)time;
            var index = LowerBound(keys, exact);
            if (index < keys.Count && keys[index] == exact)
            {
                return index;
            }
            tolerance = Math.Max(0, tolerance);
            var start = LowerBound(keys, (float)(time - tolerance));
            var found = new List<int>();
            for (int i = start; i < keys.Count && keys[i] <= time + tolerance; i++)
            {
                if (Math.Abs(keys[i] - time) <= tolerance)
                {
                    found.Add(i);
                }
            }
            if (found.Count == 1)
            {
                return found[0];
            }
            if (found.Count > 1)
            {
                candidates = [.. found.Select(i => keys[i])];
                return AmbiguousIndex;
            }
            return NotFoundIndex;
        }

        // value 以上の最初の位置
        private static int LowerBound(IList<float> keys, float value)
        {
            int lo = 0, hi = keys.Count;
            while (lo < hi)
            {
                var mid = (lo + hi) / 2;
                if (keys[mid] < value)
                {
                    lo = mid + 1;
                }
                else
                {
                    hi = mid;
                }
            }
            return lo;
        }

        /// <summary>
        /// 対象のマークを集めます（時間の順。同じ時間では種類の順）。
        /// </summary>
        /// <param name="layer">範囲、選択、すべてのときのレイヤーと、マークの指定にレイヤーがないときのレイヤー。</param>
        public static List<(LayerViewModel Layer, Mark Mark)> Target(LayerViewModel layer, TargetSpec target, double tolerance)
        {
            if (target == null)
            {
                throw McpToolException.InvalidArgument(McpToolException.Text("McpTargetRequired"));
            }
            var count = (target.Marks != null ? 1 : 0) + (target.Range != null ? 1 : 0) + (target.Selection == true ? 1 : 0) + (target.All == true ? 1 : 0);
            if (count != 1)
            {
                throw McpToolException.InvalidArgument(McpToolException.Text("McpTargetRequired"));
            }
            var sheet = layer.PPDData;
            if (target.Marks != null)
            {
                var result = new List<(LayerViewModel, Mark)>();
                foreach (var markRef in target.Marks)
                {
                    var found = Mark(layer, markRef, tolerance);
                    if (!result.Contains(found))
                    {
                        result.Add(found);
                    }
                }
                return result;
            }
            IEnumerable<Mark> marks;
            if (target.Range != null)
            {
                marks = InRange(sheet, target.Range.From, target.Range.To, target.Range.Types);
            }
            else if (target.Selection == true)
            {
                marks = Selection(sheet);
            }
            else
            {
                marks = sheet.GetSortedData();
            }
            return [.. marks.Select(m => (layer, m))];
        }

        /// <summary>
        /// 対象を 1 つのレイヤーの中に限って集めます。
        /// </summary>
        public static Mark[] TargetInLayer(LayerViewModel layer, TargetSpec target, double tolerance)
        {
            var marks = Target(layer, target, tolerance);
            var other = marks.FirstOrDefault(m => m.Layer != layer);
            if (other.Layer != null)
            {
                throw McpToolException.InvalidArgument(string.Format(McpToolException.Text("McpTargetOtherLayer"), other.Layer.Id, layer.Id));
            }
            return [.. marks.Select(m => m.Mark)];
        }

        /// <summary>
        /// 時間の範囲（両端を含む）のマークを、時間の順に返します。
        /// </summary>
        public static Mark[] InRange(PPDSheet sheet, double from, double to, MarkType[] types)
        {
            var rows = types == null || types.Length == 0 ? Enumerable.Range(0, 10) : types.Select(t => (int)t).Distinct();
            var result = new List<Mark>();
            foreach (var row in rows)
            {
                var list = sheet.Data[row];
                for (int i = LowerBound(list.Keys, (float)from); i < list.Count && list.Keys[i] <= to; i++)
                {
                    if (list.Keys[i] >= from)
                    {
                        result.Add(list.Values[i]);
                    }
                }
            }
            return [.. result.OrderBy(m => m.Time).ThenBy(m => (int)m.Type)];
        }

        /// <summary>
        /// ユーザーの選択（選んでいるマークか、範囲選択のマーク）です。
        /// </summary>
        public static Mark[] Selection(PPDSheet sheet)
        {
            var selected = sheet.SelectedMark;
            if (selected != null)
            {
                return [selected];
            }
            return sheet.HasAreaSelection ? sheet.GetAreaData() : [];
        }

        /// <summary>
        /// 数が上限を越えていないかを調べます。
        /// </summary>
        public static void CheckCount(int count)
        {
            if (count > MaxMarksPerCall)
            {
                throw McpToolException.InvalidArgument(string.Format(McpToolException.Text("McpTooManyMarks"), count, MaxMarksPerCall),
                    new { count, max = MaxMarksPerCall });
            }
        }

        public static MarkType TypeOf(Mark mark)
        {
            return (MarkType)(int)mark.Type;
        }

        public static MarkKey Key(LayerViewModel layer, Mark mark)
        {
            return new MarkKey { Layer = layer.Id, Type = TypeOf(mark), Time = mark.Time };
        }

        /// <summary>
        /// ラジアンを度（小数 3 桁、プロパティのドックと同じ）にします。
        /// </summary>
        public static double ToDegrees(float radians)
        {
            return Math.Round(radians * 180.0 / Math.PI, 3);
        }

        public static float ToRadians(double degrees)
        {
            return (float)(degrees * Math.PI / 180.0);
        }

        public static MarkDto ToDto(Mark mark, bool includeParameters, PPDSheet beatsOf = null)
        {
            return new MarkDto
            {
                Beat = beatsOf == null ? null : Beat(mark.Time, beatsOf),
                EndBeat = beatsOf != null && mark is ExMark hold ? Beat(hold.EndTime, beatsOf) : null,
                Type = TypeOf(mark),
                Time = mark.Time,
                EndTime = mark is ExMark exMark ? exMark.EndTime : null,
                X = mark.Position.X,
                Y = mark.Position.Y,
                Angle = ToDegrees(mark.Rotation),
                Id = mark.ID,
                Parameters = includeParameters ? VisibleParameters(mark) : null,
                AutoPlaced = mark[AutoPlacementFlag.Key],
            };
        }

        /// <summary>
        /// MCP に見せるパラメーターです（自動配置の印 <see cref="AutoPlacementFlag"/> は除く。印は autoPlaced で見せる）。
        /// </summary>
        public static Dictionary<string, string> VisibleParameters(Mark mark)
        {
            return AutoPlacementFlag.Visible(mark.Parameters).ToDictionary(p => p.Key, p => p.Value);
        }

        /// <summary>
        /// MCP から書くパラメーターのキーが、自動配置の印でないことを確かめます（印はエディターだけが付け外しする）。
        /// </summary>
        public static void CheckParameterKey(string key)
        {
            if (AutoPlacementFlag.IsHidden(key))
            {
                throw McpToolException.InvalidArgument(string.Format(McpToolException.Text("McpReservedParameter"), key), new { key });
            }
        }

        /// <summary>
        /// 置き直すマークに付けるパラメーターです。ボタンか長押しかどうかが変わるときは、GUI と同じく自動配置の印を外します。
        /// </summary>
        public static KeyValuePair<string, string>[] ParametersWhenReplaced(Mark mark, int newType, bool newIsHold)
        {
            var parameters = mark.Parameters;
            return newType == (int)mark.Type && newIsHold == (mark is ExMark) ? parameters : AutoPlacementFlag.Without(parameters);
        }

        /// <summary>
        /// compact の形（[type, time, x, y, angle, endTime, id, autoPlaced, parameters?]）にします。
        /// </summary>
        public static object[] ToRow(Mark mark, bool includeParameters, PPDSheet beatsOf = null)
        {
            var row = new List<object>
            {
                TypeOf(mark).ToString(),
                mark.Time,
                mark.Position.X,
                mark.Position.Y,
                ToDegrees(mark.Rotation),
                mark is ExMark exMark ? exMark.EndTime : null,
                mark.ID,
                mark[AutoPlacementFlag.Key],
            };
            if (includeParameters)
            {
                row.Add(VisibleParameters(mark));
            }
            if (beatsOf != null)
            {
                row.Add(Beat(mark.Time, beatsOf));
                row.Add(mark is ExMark hold ? Beat(hold.EndTime, beatsOf) : null);
            }
            return [.. row];
        }

        /// <summary>
        /// 時間をレイヤーの拍の番号（小数 3 桁）にします。
        /// </summary>
        public static double? Beat(float time, PPDSheet sheet)
        {
            return sheet.BPM > 0 ? Math.Round(Automation.TimingService.SecondsToBeats(time, sheet.BPM, sheet.BPMStart), 3) : null;
        }

        public static readonly string[] RowColumns = ["type", "time", "x", "y", "angle", "endTime", "id", "autoPlaced"];

        /// <summary>
        /// マークの種類（ButtonType）を返します。
        /// </summary>
        public static ButtonType ToButtonType(MarkType type)
        {
            return (ButtonType)(int)type;
        }
    }
}
