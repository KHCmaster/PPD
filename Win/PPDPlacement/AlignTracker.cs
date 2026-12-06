using System;
using System.Collections.Generic;

namespace PPDPlacement
{
    /// <summary>
    /// リズムを揃えた以前の区間（生成のときだけ使う）。
    /// 曲のタイミングは置く前にすべてわかっているので、タイミングごとに、その後のリズムまで同じ以前のタイミングを探して揃える：
    /// 前のタイミングの揃え先の次と、直前の間隔と拍の位置が同じなら揃えを続け、そうでなければ、その後の 8 つの間隔と拍の位置が同じ、
    /// 16 拍以上前のタイミングに新しく揃える（いくつもあれば、その前のリズムが長く一致するもの、次に新しいもの）。
    /// 揃えたノーツ（揃え先のタイミングの同じ番号のノーツ）は、フレーズの候補と同じ 8 つの候補を出す。
    /// align_mode（first / phase / chord / resume）は使わない（推奨の補正にはない）。
    /// </summary>
    public sealed class AlignTracker
    {
        public const int AlignF = 8;
        public const double AlignMinBeats = 16.0;
        public const int AlignBackCap = 32;
        public const int AlignScan = 64;
        public const int MaxC = 8;
        const double Eps = 1e-6;

        readonly int[] A;
        readonly int[] age;
        readonly Dictionary<int, int> first = [];
        readonly Dictionary<int, int> size = [];
        readonly List<int> vx = [], vy = [], va = [], vk = [], vh = [];
        readonly int[] run = new int[Phrase.NTf];
        int prevSrc = -2;
        AlignQuery pending;

        public AlignTracker(double[] gtimes, double bpm, double phase)
        {
            A = AlignGroups(gtimes, bpm, phase);
            age = new int[A.Length];
            for (int g = 0; g < A.Length; g++)
            {
                age[g] = -1;
                if (A[g] >= 0)
                {
                    bool cont = g > 0 && A[g - 1] >= 0 && A[g] == A[g - 1] + 1;
                    age[g] = cont ? age[g - 1] + 1 : 0;
                }
            }
        }

        /// <summary>タイミングごとの揃え先（なければ -1。first = 0、拍の位置も比べる）</summary>
        public static int[] AlignGroups(double[] gtimes, double bpm, double phase)
        {
            int G = gtimes.Length;
            var a = new int[G];
            Array.Fill(a, -1);
            if (G == 0) return a;
            var beats = new double[G];
            for (int g = 0; g < G; g++) beats[g] = gtimes[g] * bpm / 60.0;
            var q = new long[G];
            q[0] = -1;
            for (int g = 1; g < G; g++) q[g] = (long)Math.Round((beats[g] - beats[g - 1]) * 48.0, MidpointRounding.ToEven);
            var pb = Phrase.PhaseBins(gtimes, bpm, phase);
            var keys = new string[G];
            var sb = new System.Text.StringBuilder();
            for (int g = 0; g < G; g++)
            {
                if (g + AlignF >= G) continue;
                sb.Clear();
                for (int k = g + 1; k < g + 1 + AlignF; k++) sb.Append(q[k]).Append(',');
                sb.Append('|').Append(pb[g]);
                keys[g] = sb.ToString();
            }
            var index = new Dictionary<string, List<int>>();
            for (int g = 0; g < G; g++)
            {
                int h = g > 0 && a[g - 1] >= 0 ? a[g - 1] + 1 : -1;
                if (h >= 0 && q[g] == q[h] && pb[g] == pb[h])
                {
                    a[g] = h;
                }
                else if (keys[g] != null && index.TryGetValue(keys[g], out var list))
                {
                    int best = -1, bestLen = -1, seen = 0;
                    for (int li = list.Count - 1; li >= 0; li--)
                    {
                        int hh = list[li];
                        if (beats[g] - beats[hh] < AlignMinBeats - Eps) continue;
                        int n = 0;
                        while (n < AlignBackCap && hh - n >= 1 && q[g - n] == q[hh - n]) n++;
                        if (n > bestLen)
                        {
                            best = hh;
                            bestLen = n;
                        }
                        seen++;
                        if (seen >= AlignScan || bestLen >= AlignBackCap) break;
                    }
                    a[g] = best;
                }
                if (keys[g] != null)
                {
                    if (!index.TryGetValue(keys[g], out var l2)) index[keys[g]] = l2 = [];
                    l2.Add(g);
                }
            }
            return a;
        }

        /// <summary>ノーツ（タイミング g の idx 番目）の前に呼ぶ。揃えたノーツがなければ null</summary>
        public AlignQuery Query(int g, int idx)
        {
            int i = vx.Count;
            if (idx == 0)
            {
                first[g] = i;
                size[g] = 0;
            }
            size[g]++;
            int h = A[g];
            int j = h >= 0 && first.TryGetValue(h, out int f) && idx < size[h] ? f + idx : -1;
            if (j < 0 || j != prevSrc + 1) Array.Clear(run);
            prevSrc = j;
            if (j < 0)
            {
                pending = null;
                return null;
            }
            var o = new AlignQuery();
            int px = i > 0 ? vx[i - 1] : -1;
            int py = i > 0 ? vy[i - 1] : -1;
            int jpx = j >= 1 ? vx[j - 1] : -1;
            int jpy = j >= 1 ? vy[j - 1] : -1;
            for (int t = 0; t < Phrase.NTf; t++)
            {
                bool v = Phrase.SlotCandidate(t, vx[j], vy[j], va[j], vk[j], vh[j], px, py, jpx, jpy,
                    out int cx, out int cy, out int ca, out int ck, out int ch);
                o.Valid[t] = v;
                o.X[t] = cx;
                o.Y[t] = cy;
                o.Angle[t] = ca;
                o.Kind[t] = ck;
                o.Hold[t] = ch;
            }
            int best = 0;
            for (int t = 1; t < Phrase.NTf; t++)
            {
                if (run[t] > run[best]) best = t;
            }
            o.C = run[best];
            o.Best = best;
            o.SrcSize = size[h];
            o.Age = age[g];
            pending = o;
            return o;
        }

        public void Add(int kind, int hold, int x, int y, int angle)
        {
            var q = pending;
            if (q == null)
            {
                Array.Clear(run);
            }
            else
            {
                for (int t = 0; t < Phrase.NTf; t++)
                {
                    bool m = q.Valid[t] && q.X[t] == x && q.Y[t] == y;
                    run[t] = m ? Math.Min(run[t] + 1, MaxC) : 0;
                }
            }
            pending = null;
            vx.Add(x);
            vy.Add(y);
            va.Add(angle);
            vk.Add(kind);
            vh.Add(hold);
        }

        /// <summary>揃えが始まってからのタイミングの数の区分（0, 1, 2-3, 4-7, 8+）</summary>
        public static int AgeBin(int k) => k <= 0 ? 0 : k == 1 ? 1 : k <= 3 ? 2 : k <= 7 ? 3 : 4;
    }

    /// <summary>揃えたノーツの 8 つの候補（変換ごと）と、続いている一致</summary>
    public sealed class AlignQuery
    {
        public readonly int[] X = new int[Phrase.NTf], Y = new int[Phrase.NTf], Angle = new int[Phrase.NTf],
            Kind = new int[Phrase.NTf], Hold = new int[Phrase.NTf];
        public readonly bool[] Valid = new bool[Phrase.NTf];
        /// <summary>最も長く続いている一致の長さと、その変換</summary>
        public int C, Best;
        /// <summary>揃え先のタイミングのノーツの数</summary>
        public int SrcSize;
        /// <summary>揃えが始まってからのタイミングの数</summary>
        public int Age;

        public bool AnyValid
        {
            get
            {
                foreach (var v in Valid)
                {
                    if (v) return true;
                }
                return false;
            }
        }
    }
}
