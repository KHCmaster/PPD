using System;
using System.Collections.Generic;

namespace PPDPlacement
{
    /// <summary>
    /// フレーズの検索。
    /// 譜面は、同じリズムが 4 / 8 / 16 / 32 拍前（か、それより前の同じリズムの所）にあると、その形をそのまま・鏡写しで・
    /// 前のノーツからの動きとしてくり返すことが多い。ノーツごとに、そのくり返し元（5 つ）を探し、8 つの変換をかけたときの値を
    /// 候補（スロット 5 × 8 = 40）にする。モデルは候補ごとの連続した一致数を入力に埋め込み、候補の値にゲートつきのボーナスを足す。
    /// </summary>
    public static class Phrase
    {
        public static readonly double[] Lags = { 4.0, 8.0, 16.0, 32.0 };   // 拍
        public const double LongMin = 33.0;            // 長い一致の元は少なくともこれだけ前
        public const int Ctx = 12;                      // 長い一致で比べるリズムのトークン数
        public static readonly int NSrc = Lags.Length + 1;
        public const int NTf = 8;
        public static readonly int NSlot = NSrc * NTf;
        public const int MaxC = 8;                      // 連続した一致数の上限
        public const int NSrcV = 2 + NTf * MaxC;        // 0 元なし、1 一致なし、2.. 最もよい変換 × 一致数
        public static readonly int[] TfSx = { 1, -1, 1, -1, 1, -1, 1, -1 };
        public static readonly int[] TfSy = { 1, 1, -1, -1, 1, 1, -1, -1 };
        public static readonly bool[] TfAbs = { true, true, true, true, false, false, false, false };
        const double BeatEps = 1.0 / 96;

        /// <summary>鏡写しの角度のビン（x の鏡写しで a → 180-a、y で a → -a）</summary>
        public static int AngleTf(int a, int sx, int sy)
        {
            int n = Vocab.NAngle;
            if (sx == 1 && sy == 1) return a;
            if (sx == -1 && sy == 1) return Mod(n / 2 - a, n);
            if (sx == 1 && sy == -1) return Mod(-a, n);
            return Mod(a + n / 2, n);
        }

        internal static int Mod(int a, int n) => ((a % n) + n) % n;

        /// <summary>拍の中の位置（1/48 拍の格子）</summary>
        public static int[] PhaseBins(double[] gtimes, double bpm, double phase)
        {
            var o = new int[gtimes.Length];
            for (int g = 0; g < gtimes.Length; g++)
            {
                double beat = (gtimes[g] - phase) * bpm / 60.0;
                double v = Math.Round((beat - Math.Floor(beat)) * Vocab.BeatRes, MidpointRounding.ToEven);
                o[g] = Mod((int)v, Vocab.BeatRes);
            }
            return o;
        }

        /// <summary>(G, Lags) のちょうど lag 拍前のグループ（なければ -1）</summary>
        internal static int[,] LagGroups(double[] beats)
        {
            int G = beats.Length;
            var o = new int[G, Lags.Length];
            for (int s = 0; s < Lags.Length; s++)
            {
                for (int g = 0; g < G; g++)
                {
                    double tgt = beats[g] - Lags[s];
                    int h = LowerBound(beats, tgt - BeatEps);
                    int hc = Math.Min(h, Math.Max(G - 1, 0));
                    o[g, s] = h < G && Math.Abs(beats[hc] - tgt) < BeatEps ? hc : -1;
                }
            }
            return o;
        }

        /// <summary>v 以上の最初の位置</summary>
        internal static int LowerBound(double[] a, double v)
        {
            int lo = 0, hi = a.Length;
            while (lo < hi)
            {
                int mid = (lo + hi) >> 1;
                if (a[mid] < v) lo = mid + 1;
                else hi = mid;
            }
            return lo;
        }

        /// <summary>v より大きい最初の位置</summary>
        internal static int UpperBound(List<double> a, double v)
        {
            int lo = 0, hi = a.Count;
            while (lo < hi)
            {
                int mid = (lo + hi) >> 1;
                if (v < a[mid]) hi = mid;
                else lo = mid + 1;
            }
            return lo;
        }

        /// <summary>連続した一致数の区分（1, 2, 3-4, 5-7, 8+）</summary>
        public static int RunBin(int c) => c <= 1 ? 0 : c == 2 ? 1 : c <= 4 ? 2 : c <= 7 ? 3 : 4;

        /// <summary>
        /// 元のノーツ j の値に変換 t をかけた候補を書く（1 スロット分）。
        /// prevX / prevY はこのノーツの前のノーツ、jPrevX / jPrevY は元の前のノーツ（なければ -1）。値がないときは語彙の大きさ。
        /// </summary>
        internal static bool SlotCandidate(int t, int jx, int jy, int ja, int jk, int jh, int prevX, int prevY, int jPrevX, int jPrevY,
            out int cx, out int cy, out int ca, out int ck, out int chh)
        {
            int sx = TfSx[t], sy = TfSy[t];
            bool v;
            int x, y;
            if (TfAbs[t])
            {
                x = sx == 1 ? jx : (Vocab.NX - 1) - jx;
                y = sy == 1 ? jy : (Vocab.NY - 1) - jy;
                v = true;
            }
            else
            {
                x = prevX + sx * (jx - jPrevX);
                y = prevY + sy * (jy - jPrevY);
                v = prevX >= 0 && jPrevX >= 0 && x >= 0 && x < Vocab.NX && y >= 0 && y < Vocab.NY;
            }
            cx = v ? x : Vocab.NX;
            cy = v ? y : Vocab.NY;
            ca = v ? AngleTf(ja, sx, sy) : Vocab.NAngle;
            ck = v ? (sx == 1 && sy == 1 ? jk : jk ^ 1) : Vocab.NKind;
            chh = v ? jh : Vocab.NHold;
            return v;
        }
    }

    /// <summary>1 つのノーツのフレーズ検索の結果（PhraseTracker.query の戻り値）</summary>
    public sealed class PhraseQuery
    {
        /// <summary>元ごとのデコーダー入力の番号（元 s の分は s * NSrcV を足してある）</summary>
        public readonly int[] Src = new int[Phrase.NSrc];
        /// <summary>スロットごとの連続した一致数</summary>
        public readonly int[] C = new int[Phrase.NSlot];
        /// <summary>手順（Vocab.StepKind..StepAngle）ごと、スロットごとの候補のビン（なければ語彙の大きさ）</summary>
        public readonly int[][] Cand = new int[Vocab.NSteps][];
        public readonly bool[] Valid = new bool[Phrase.NSlot];

        public PhraseQuery()
        {
            for (int s = Vocab.StepKind; s < Vocab.NSteps; s++) Cand[s] = new int[Phrase.NSlot];
        }

        /// <summary>一致数が最大のスロット（同じなら番号の小さいもの）と、その一致数</summary>
        public int Best(out int c)
        {
            int best = 0;
            for (int i = 1; i < C.Length; i++)
            {
                if (C[i] > C[best]) best = i;
            }
            c = C[best];
            return best;
        }
    }

    /// <summary>リズムの長い一致の索引</summary>
    internal sealed class LongIndex
    {
        readonly Dictionary<string, (List<int> idx, List<double> beats)> table = [];
        readonly List<int> dq = [];
        readonly System.Text.StringBuilder sb = new();

        public int QueryAdd(int i, int dtq, int idx, int pbin, double beat)
        {
            dq.Add(dtq);
            if (dq.Count < Phrase.Ctx) return -1;
            sb.Clear();
            for (int k = dq.Count - Phrase.Ctx; k < dq.Count; k++) sb.Append(dq[k]).Append(',');
            sb.Append('|').Append(idx).Append('|').Append(pbin);
            string key = sb.ToString();
            int j = -1;
            if (!table.TryGetValue(key, out var ent))
            {
                table[key] = ([i], [beat]);
            }
            else
            {
                int k = Phrase.UpperBound(ent.beats, beat - Phrase.LongMin) - 1;
                if (k >= 0) j = ent.idx[k];
                ent.idx.Add(i);
                ent.beats.Add(beat);
            }
            return j;
        }
    }

    /// <summary>生成しながらのフレーズ検索。ノーツの前に Query、決めた後に Add</summary>
    public sealed class PhraseTracker
    {
        readonly double[] beats;
        readonly int[,] lag;
        readonly int[] pb;
        readonly LongIndex longIndex = new();
        readonly Dictionary<int, int> first = [];
        readonly Dictionary<int, int> size = [];
        readonly List<int> vx = [], vy = [], va = [], vk = [], vh = [];
        readonly List<int> dtqs = [];
        readonly int[] run = new int[Phrase.NSlot];
        PhraseQuery pending;

        public PhraseTracker(double[] gtimes, double bpm, double phase)
        {
            beats = new double[gtimes.Length];
            for (int g = 0; g < gtimes.Length; g++) beats[g] = gtimes[g] * bpm / 60.0;
            lag = Phrase.LagGroups(beats);
            pb = Phrase.PhaseBins(gtimes, bpm, phase);
        }

        public PhraseQuery Query(int g, int idx, int dtq)
        {
            int i = dtqs.Count;
            int nsrc = Phrase.NSrc;
            Span<int> J = stackalloc int[nsrc];
            for (int s = 0; s < Phrase.Lags.Length; s++)
            {
                J[s] = -1;
                int h = lag[g, s];
                if (h >= 0 && first.TryGetValue(h, out int f) && idx < size[h])
                {
                    int j = f + idx;
                    if (dtqs[j] == dtq) J[s] = j;
                }
            }
            J[nsrc - 1] = longIndex.QueryAdd(i, dtq, idx, pb[g], beats[g]);
            dtqs.Add(dtq);
            if (idx == 0)
            {
                first[g] = i;
                size[g] = 0;
            }
            size[g]++;
            int px = i > 0 ? vx[i - 1] : -1;
            int py = i > 0 ? vy[i - 1] : -1;
            var q = new PhraseQuery();
            for (int s = 0; s < nsrc; s++)
            {
                int j = J[s];
                bool has = j >= 0;
                int jj = Math.Max(j, 0);
                // vals に 0 を 1 つ足したもの（まだ値のない位置 i を読むとき）
                int Val(List<int> l, int k) => k < l.Count ? l[k] : 0;
                int jpx = j >= 1 ? Val(vx, j - 1) : -1;
                int jpy = j >= 1 ? Val(vy, j - 1) : -1;
                for (int t = 0; t < Phrase.NTf; t++)
                {
                    int slot = s * Phrase.NTf + t;
                    bool v = Phrase.SlotCandidate(t, Val(vx, jj), Val(vy, jj), Val(va, jj), Val(vk, jj), Val(vh, jj),
                        px, py, jpx, jpy, out int cx, out int cy, out int ca, out int ck, out int ch);
                    v &= has;
                    q.Valid[slot] = v;
                    q.Cand[Vocab.StepX][slot] = v ? cx : Vocab.NX;
                    q.Cand[Vocab.StepY][slot] = v ? cy : Vocab.NY;
                    q.Cand[Vocab.StepAngle][slot] = v ? ca : Vocab.NAngle;
                    q.Cand[Vocab.StepKind][slot] = v ? ck : Vocab.NKind;
                    q.Cand[Vocab.StepHold][slot] = v ? ch : Vocab.NHold;
                }
            }
            Array.Copy(run, q.C, run.Length);
            for (int s = 0; s < nsrc; s++)
            {
                int best = 0, cb = q.C[s * Phrase.NTf];
                for (int t = 1; t < Phrase.NTf; t++)
                {
                    int c = q.C[s * Phrase.NTf + t];
                    if (c > cb)
                    {
                        cb = c;
                        best = t;
                    }
                }
                int v = J[s] < 0 ? 0 : cb == 0 ? 1 : 2 + best * Phrase.MaxC + (Math.Min(cb, Phrase.MaxC) - 1);
                q.Src[s] = v + s * Phrase.NSrcV;
            }
            pending = q;
            return q;
        }

        public void Add(int kind, int hold, int x, int y, int angle)
        {
            var q = pending;
            for (int s = 0; s < Phrase.NSlot; s++)
            {
                bool m = q.Valid[s] && q.Cand[Vocab.StepX][s] == x && q.Cand[Vocab.StepY][s] == y;
                run[s] = m ? Math.Min(run[s] + 1, Phrase.MaxC) : 0;
            }
            vx.Add(x);
            vy.Add(y);
            va.Add(angle);
            vk.Add(kind);
            vh.Add(hold);
        }
    }
}
