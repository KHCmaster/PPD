using System;
using System.Collections.Generic;

namespace PPDPlacement
{
    /// <summary>
    /// 生成した後に、単押しの並びの位置と角度を整える。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 位置は 10 px、角度は 5° の刻みで決めるので、まっすぐな並び（特に斜めのもの）は数 px ずれ、角度はふらつく。
    /// 譜面では、そうした並びをエディターの位置と角度の補間（範囲のマークを、最初と最後のマークの間の、時間に比例した位置と角度にする）で
    /// きっちり並べていることが多い。ここでも単押し（ノーツが 1 つだけのタイミング）が続くところを区間に分け、同じように並べ直す。
    /// </para>
    /// <list type="bullet">
    /// <item>区間の最初と最後のノーツは動かさず、間のノーツを時間に比例した位置（角度）にする。</item>
    /// <item>区間にできるのは、その線から <see cref="SpacingTolerancePx"/>（<see cref="AngleToleranceDeg"/>）以内のノーツだけで、
    /// 間隔の長さの比が <see cref="MaxIntervalRatio"/> 以下のところ（長い休みで区切る）。</item>
    /// <item>区間の分け方は、（区間ごとの費用 + 線からのずれの 2 乗の和）が最も小さくなるもの。2 本のまっすぐな並びの角を、丸めずに残す。</item>
    /// <item>入力で位置（角度）を決めたノーツ、文脈のノーツ、ACFT の長いスライドは動かさない（区間の端にはなる）。</item>
    /// </list>
    /// <para>
    /// 値は、テストに使う曲を生成した譜面と、同じ曲の元の譜面で決めた。ほぼまっすぐな 3 つの単押しが等間隔になる割合は、
    /// 生成したままで 78.4%、整えると 96.5%（元の譜面は 93.5%）。値を変えると、同じシードと設定でも置くマークが変わる。
    /// </para>
    /// </remarks>
    public static class NoteCorrection
    {
        /// <summary>線からこれより離れたノーツは動かさない（px）</summary>
        public const double SpacingTolerancePx = 7.5;

        /// <summary>区間を 1 つ増やす費用（ずれの 2 乗、px²）</summary>
        public const double SpacingRunCost = 30.0;

        /// <summary>線からこれより離れた角度は変えない（度）</summary>
        public const double AngleToleranceDeg = 5.5;

        /// <summary>区間を 1 つ増やす費用（ずれの 2 乗、度²）</summary>
        public const double AngleRunCost = 15.0;

        /// <summary>区間の中の、最も長い間隔と最も短い間隔の比の上限</summary>
        public const double MaxIntervalRatio = 4.0;

        /// <summary>区間の間隔の数の上限</summary>
        public const int MaxRunIntervals = 32;

        /// <summary>
        /// 線からこれ以内のノーツは線の上にあるとする（値を変えない。タイミングの間隔はマイクロ秒までは揃っていないので、
        /// そのままでは 540 が 539.9997 のようになる）。動かせないノーツも、これ以内なら区間の中にあってよい。
        /// </summary>
        public const double OnPathPx = 0.01;

        /// <summary>角度で <see cref="OnPathPx"/> にあたるもの（ラジアン）</summary>
        public const double OnPathRad = 1e-4;

        const double TwoPi = 2 * Math.PI;

        /// <summary>
        /// まっすぐな並びの間のノーツを、区間の最初と最後のノーツの間の、時間に比例した位置に動かします。
        /// </summary>
        /// <param name="notes">時間の順のノーツ（同じタイミングのノーツは同じ時間）。位置を書き換える。</param>
        /// <param name="movable">ノーツごとの、動かしてよいか。</param>
        /// <param name="covered">ノーツの番号と位置から、そこに描いてはいけないか（null なら確かめない）。動かすとそうなるノーツがある区間は、そのままにする。</param>
        /// <returns>動かしたノーツの数。</returns>
        public static int CorrectSpacing(IReadOnlyList<NoteOutput> notes, IReadOnlyList<bool> movable, Func<int, double, double, bool> covered = null)
        {
            double tol2 = SpacingTolerancePx * SpacingTolerancePx;
            double fixed2 = OnPathPx * OnPathPx;
            int moved = 0;
            foreach (var idx in SingleRuns(notes))
            {
                int m = idx.Count;
                var T = new double[m];
                var X = new double[m];
                var Y = new double[m];
                var mv = new bool[m];
                for (int k = 0; k < m; k++)
                {
                    var n = notes[idx[k]];
                    T[k] = n.Time;
                    X[k] = n.X;
                    Y[k] = n.Y;
                    mv[k] = movable[idx[k]];
                }

                (double X, double Y) Path(int s, int e, int k)
                {
                    double u = (T[k] - T[s]) / (T[e] - T[s]);
                    return (X[s] + (X[e] - X[s]) * u, Y[s] + (Y[e] - Y[s]) * u);
                }

                double? Dev2(int s, int e)
                {
                    double total = 0.0;
                    for (int k = s + 1; k < e; k++)
                    {
                        var (px, py) = Path(s, e, k);
                        double dx = X[k] - px, dy = Y[k] - py;
                        double d2 = dx * dx + dy * dy;
                        if (d2 > (mv[k] ? tol2 : fixed2))
                        {
                            return null;
                        }
                        total += d2;
                    }
                    return total;
                }

                foreach (var (s, e) in BestRuns(T, Dev2, SpacingRunCost))
                {
                    var moves = new List<(int K, double X, double Y)>();
                    for (int k = s + 1; k < e; k++)
                    {
                        if (!mv[k])
                        {
                            continue;
                        }
                        var (px, py) = Path(s, e, k);
                        if (Math.Abs(px - X[k]) <= OnPathPx)
                        {
                            px = X[k];
                        }
                        if (Math.Abs(py - Y[k]) <= OnPathPx)
                        {
                            py = Y[k];
                        }
                        if (px != X[k] || py != Y[k])
                        {
                            moves.Add((k, px, py));
                        }
                    }
                    if (covered != null && moves.Exists(v => covered(idx[v.K], v.X, v.Y)))
                    {
                        continue;
                    }
                    foreach (var (k, px, py) in moves)
                    {
                        notes[idx[k]].X = px;
                        notes[idx[k]].Y = py;
                        moved++;
                    }
                }
            }
            return moved;
        }

        /// <summary>
        /// 時間に対してほぼ一定の割合で変わる角度の並びを、区間の最初と最後のノーツの間で、一定の割合で変わるようにします
        /// （隣どうしは近いほうの向きに回る）。
        /// </summary>
        /// <param name="notes">時間の順のノーツ（同じタイミングのノーツは同じ時間）。角度（0～2π）を書き換える。</param>
        /// <param name="movable">ノーツごとの、角度を変えてよいか。</param>
        /// <returns>角度を変えたノーツの数。</returns>
        public static int CorrectAngles(IReadOnlyList<NoteOutput> notes, IReadOnlyList<bool> movable)
        {
            double rad = Math.PI / 180.0;
            double tol = AngleToleranceDeg * rad;
            double runCost = rad * rad * AngleRunCost;
            int changed = 0;
            foreach (var idx in SingleRuns(notes))
            {
                int m = idx.Count;
                var T = new double[m];
                var U = new double[m];      // 区間に沿って、回った分を足していった角度
                var mv = new bool[m];
                for (int k = 0; k < m; k++)
                {
                    T[k] = notes[idx[k]].Time;
                    U[k] = k == 0 ? notes[idx[0]].Angle : U[k - 1] + WrapPi(notes[idx[k]].Angle - notes[idx[k - 1]].Angle);
                    mv[k] = movable[idx[k]];
                }

                double Path(int s, int e, int k)
                {
                    double u = (T[k] - T[s]) / (T[e] - T[s]);
                    return U[s] + (U[e] - U[s]) * u;
                }

                double? Dev2(int s, int e)
                {
                    double total = 0.0;
                    for (int k = s + 1; k < e; k++)
                    {
                        double d = Math.Abs(U[k] - Path(s, e, k));
                        if (d > (mv[k] ? tol : OnPathRad))
                        {
                            return null;
                        }
                        total += d * d;
                    }
                    return total;
                }

                foreach (var (s, e) in BestRuns(T, Dev2, runCost))
                {
                    for (int k = s + 1; k < e; k++)
                    {
                        if (!mv[k])
                        {
                            continue;
                        }
                        double a = Path(s, e, k);
                        if (Math.Abs(a - U[k]) > OnPathRad)
                        {
                            notes[idx[k]].Angle = Mod2Pi(a);
                            changed++;
                        }
                    }
                }
            }
            return changed;
        }

        /// <summary>
        /// 単押しのタイミングが 3 つ以上続くところごとの、そのノーツの番号です。
        /// </summary>
        internal static List<List<int>> SingleRuns(IReadOnlyList<NoteOutput> notes)
        {
            var runs = new List<List<int>>();
            var current = new List<int>();
            int i = 0;
            while (i < notes.Count)
            {
                int j = i + 1;
                while (j < notes.Count && notes[j].Time == notes[i].Time)
                {
                    j++;
                }
                if (j - i == 1)
                {
                    current.Add(i);
                }
                else
                {
                    if (current.Count >= 3)
                    {
                        runs.Add(current);
                    }
                    current = [];
                }
                i = j;
            }
            if (current.Count >= 3)
            {
                runs.Add(current);
            }
            return runs;
        }

        /// <summary>
        /// 0～m-1 を区間（隣の区間と端のノーツを共有する）に分けます。（区間ごとの費用 + dev2）の和を最も小さくするもの。
        /// </summary>
        /// <param name="times">ノーツの時間。</param>
        /// <param name="dev2">s と e の間のノーツの、線からのずれの 2 乗の和（1 つの区間にできなければ null）。</param>
        /// <returns>間にノーツのある区間（最初と最後のノーツの番号）。</returns>
        internal static List<(int S, int E)> BestRuns(double[] times, Func<int, int, double?> dev2, double runCost)
        {
            int m = times.Length;
            var best = new double[m];
            var prev = new int[m];
            for (int e = 1; e < m; e++)
            {
                best[e] = best[e - 1] + runCost;
                prev[e] = e - 1;
                double lo = times[e] - times[e - 1], hi = lo;
                for (int s = e - 2; s > Math.Max(-1, e - 1 - MaxRunIntervals); s--)
                {
                    double iv = times[s + 1] - times[s];
                    lo = Math.Min(lo, iv);
                    hi = Math.Max(hi, iv);
                    if (hi > MaxIntervalRatio * lo)
                    {
                        break;
                    }
                    var d = dev2(s, e);
                    if (d == null)
                    {
                        // もっと長い区間なら、まっすぐなことがある（線から離れたノーツの先など）
                        continue;
                    }
                    double c = best[s] + runCost + d.Value;
                    if (c < best[e])
                    {
                        best[e] = c;
                        prev[e] = s;
                    }
                }
            }
            var runs = new List<(int S, int E)>();
            for (int e = m - 1; e > 0;)
            {
                int s = prev[e];
                if (e - s >= 2)
                {
                    runs.Add((s, e));
                }
                e = s;
            }
            runs.Reverse();
            return runs;
        }

        /// <summary>a を 2π で割った余り（0 以上 2π 未満。範囲の中の角度はそのまま）</summary>
        static double Mod2Pi(double a)
        {
            double r = a % TwoPi;
            return r < 0 ? r + TwoPi : r;
        }

        /// <summary>a を 2π で割った余り（-π 以上 π 未満）</summary>
        static double WrapPi(double a)
        {
            return Mod2Pi(a + Math.PI) - Math.PI;
        }
    }
}
