using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;

namespace PPDEditor.Mcp
{
    /// <summary>
    /// 調べるマークです（エディターのマークから作る。テストでは直接作る）。
    /// </summary>
    /// <param name="Layer">レイヤーの id。</param>
    /// <param name="Spread">同じ時間のマークを、ゲームがずらして表示するか（ノーツの種類が AC と ACFT のとき）。</param>
    internal readonly record struct CheckedMark(string Layer, MarkType Type, float Time, float? EndTime, float X, float Y, bool Spread)
    {
        public float End
        {
            get { return EndTime ?? Time; }
        }

        public MarkKey Key
        {
            get { return new MarkKey { Layer = Layer, Type = Type, Time = Time }; }
        }
    }

    /// <summary>
    /// 譜面を調べるときの設定です。
    /// </summary>
    internal sealed class ChartCheckOptions
    {
        /// <summary>
        /// 曲の長さ（秒）。0 のときは調べない。
        /// </summary>
        public double MovieLength { get; init; }

        /// <summary>
        /// タイムラインに表示している種類。null のときは調べない。
        /// </summary>
        public IReadOnlyCollection<MarkType> VisibleTypes { get; init; }

        /// <summary>
        /// 同じ種類のマークの間に必要な時間（秒）。発行の前のチェックと同じ 1/60 秒。
        /// </summary>
        public double MinGap { get; init; } = 1.0 / 60;

        /// <summary>
        /// これより近いと重なって見える距離（ピクセル）。
        /// </summary>
        public double OverlapDistance { get; init; } = 40;

        /// <summary>
        /// 前のマーク（ホールドならその終わり）からこの秒数の間に出るマークを、重なりの相手として調べる。
        /// </summary>
        public double OverlapWindow { get; init; } = 1.0;

        /// <summary>
        /// 画面の端からこのピクセル数より内側にないマークを edge にする。
        /// </summary>
        public double EdgeMargin { get; init; } = 20;
    }

    /// <summary>
    /// 譜面の問題です。
    /// </summary>
    internal sealed class ChartProblem
    {
        [Description("after_end (after the end of the song), hidden_type (a type whose row the timeline hides, e.g. arrows in an AC chart), " +
            "too_close (less than 1/60 s after the previous mark of the same type, also across layers), overlap (near the position of a mark shown at the same time), " +
            "edge (within 20 px of the screen edge).")]
        public string Code { get; init; }

        public MarkKey Mark { get; init; }

        [Description("too_close, overlap: the earlier mark.")]
        public MarkKey Other { get; init; }

        [Description("too_close, overlap: seconds from the other mark (from its end for a hold).")]
        public double? Gap { get; init; }

        [Description("overlap: distance in pixels.")]
        public double? Distance { get; init; }
    }

    /// <summary>
    /// 譜面を、ゲームで遊んだときに困ることがないか調べます（marks_check）。
    /// </summary>
    internal static class ChartChecker
    {
        public const string AfterEnd = "after_end";
        public const string HiddenType = "hidden_type";
        public const string TooClose = "too_close";
        public const string Overlap = "overlap";
        public const string Edge = "edge";

        public static readonly string[] Codes = [AfterEnd, HiddenType, TooClose, Overlap, Edge];

        // 同じ時間とみなす差（秒）
        const double SameTime = 0.001;

        /// <summary>
        /// 問題を時間の順に返します。
        /// </summary>
        public static List<ChartProblem> Check(IEnumerable<CheckedMark> marks, ChartCheckOptions options)
        {
            var sorted = marks.OrderBy(m => m.Time).ThenBy(m => (int)m.Type).ThenBy(m => m.Layer, StringComparer.Ordinal).ToArray();
            var problems = new List<(float Time, int Order, ChartProblem Problem)>();
            void Add(CheckedMark mark, int order, ChartProblem problem)
            {
                problems.Add((mark.Time, order, problem));
            }

            for (int i = 0; i < sorted.Length; i++)
            {
                var mark = sorted[i];
                if (options.MovieLength > 0 && mark.End > options.MovieLength)
                {
                    Add(mark, 0, new ChartProblem { Code = AfterEnd, Mark = mark.Key });
                }
                if (options.VisibleTypes != null && !options.VisibleTypes.Contains(mark.Type))
                {
                    Add(mark, 1, new ChartProblem { Code = HiddenType, Mark = mark.Key });
                }
                var margin = options.EdgeMargin;
                if (mark.X < margin || mark.X > 800 - margin || mark.Y < margin || mark.Y > 450 - margin)
                {
                    Add(mark, 4, new ChartProblem { Code = Edge, Mark = mark.Key });
                }
            }

            // 同じ種類が近すぎる（レイヤーをまたいでも、ゲームでは 1 つの譜面になる）
            foreach (var row in sorted.GroupBy(m => m.Type))
            {
                CheckedMark? previous = null;
                foreach (var mark in row)
                {
                    if (previous is CheckedMark before)
                    {
                        var gap = mark.Time - before.End;
                        if (gap < options.MinGap)
                        {
                            Add(mark, 2, new ChartProblem { Code = TooClose, Mark = mark.Key, Other = before.Key, Gap = Math.Round(gap, 4) });
                        }
                    }
                    if (previous == null || mark.End >= previous.Value.End)
                    {
                        previous = mark;
                    }
                }
            }

            // 同じころに画面に出ているマークが、同じような位置にある
            for (int i = 0; i < sorted.Length; i++)
            {
                var first = sorted[i];
                for (int j = i + 1; j < sorted.Length && sorted[j].Time <= first.End + options.OverlapWindow; j++)
                {
                    var second = sorted[j];
                    var gap = second.Time - first.End;
                    var simultaneous = Math.Abs(second.Time - first.Time) <= SameTime;
                    if (simultaneous && first.Spread && second.Spread)
                    {
                        continue;
                    }
                    if (first.Type == second.Type && second.Time - first.End < options.MinGap)
                    {
                        // too_close で知らせている
                        continue;
                    }
                    var distance = Math.Sqrt((first.X - second.X) * (first.X - second.X) + (first.Y - second.Y) * (first.Y - second.Y));
                    if (distance < options.OverlapDistance)
                    {
                        Add(second, 3, new ChartProblem
                        {
                            Code = Overlap,
                            Mark = second.Key,
                            Other = first.Key,
                            Gap = Math.Round(Math.Max(0, gap), 4),
                            Distance = Math.Round(distance, 1),
                        });
                    }
                }
            }
            return [.. problems.OrderBy(p => p.Time).ThenBy(p => p.Order).Select(p => p.Problem)];
        }
    }
}
