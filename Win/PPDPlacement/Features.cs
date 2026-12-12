using System;

namespace PPDPlacement
{
    /// <summary>グループ（同じ時刻のノーツのまとまり）ごとのタイミングの特徴量</summary>
    public sealed class GroupFeatures
    {
        public int[] Dbp;          // 前のグループとの拍の差のビン
        public int[] Dbn;          // 次のグループとの拍の差のビン
        public int[] Phase;        // 拍の中の位置（1/48）
        public float[] Cont;       // G × NGroupCont
    }

    /// <summary>曲全体の特徴量</summary>
    public sealed class GlobalFeatures
    {
        public float[] Cont;       // NGlobalCont
        public int DiffBin;
        public int Mirror;
    }

    /// <summary>モデルの入力の特徴量（拍の格子のずれ、グループの特徴量、譜面全体の特徴量、グループの間隔）。計算を変えると、配っているモデルと合わなくなる</summary>
    public static class Features
    {
        // 拍の中の位置（1/48）の重み。×20 で整数にして、同点の扱いを決まったものにする
        static readonly int[] PhaseWeights20 = BuildPhaseWeights();

        static int[] BuildPhaseWeights()
        {
            var w = new int[48];
            (int pos, int w20)[] table =
            {
                (0, 20), (24, 12), (12, 7), (36, 7), (16, 6), (32, 6),
                (6, 3), (18, 3), (30, 3), (42, 3), (8, 2), (40, 2),
            };
            foreach (var (pos, w20) in table) w[pos] = w20;
            return w;
        }

        /// <summary>
        /// 拍の格子のずれ（秒）を推定する。グループの時刻の拍の端数を 1/48 のヒストグラムにして、
        /// 拍の重みとの巡回相関が最大になるずれを選ぶ。
        /// </summary>
        public static double EstimatePhase(double[] gtimes, double bpm)
        {
            if (bpm <= 0 || gtimes.Length == 0) return 0.0;
            var hist = new long[48];
            double prev = double.NaN;
            foreach (var t0 in gtimes)
            {
                double t = Math.Round(t0, 6);
                if (t == prev) continue;                     // 小数 6 桁に丸めて、同じ時刻は 1 回だけ数える（gtimes は昇順）
                prev = t;
                double u = t * bpm / 60.0;
                double frac = u - Math.Floor(u);
                long b = (long)Vocab.RoundEven(frac * 48);
                hist[((b % 48) + 48) % 48]++;
            }
            int best = 0;
            long bestScore = long.MinValue;
            for (int s = 0; s < 48; s++)
            {
                long score = 0;
                for (int i = 0; i < 48; i++) score += hist[(i + s) % 48] * PhaseWeights20[i];
                if (score > bestScore)
                {
                    bestScore = score;
                    best = s;
                }
            }
            return (best / 48.0) * 60.0 / bpm;
        }

        public static GroupFeatures Groups(double[] gt, double bpm, double phase)
        {
            int G = gt.Length;
            var beat = new double[G];
            for (int i = 0; i < G; i++) beat[i] = (gt[i] - phase) * bpm / 60.0;
            var f = new GroupFeatures
            {
                Dbp = new int[G],
                Dbn = new int[G],
                Phase = new int[G],
                Cont = new float[G * Vocab.NGroupCont],
            };
            double spb = 60.0 / bpm;
            double total = G > 0 ? Math.Max(gt[G - 1] - gt[0], 1.0) : 1.0;
            for (int i = 0; i < G; i++)
            {
                double dbPrev = i > 0 ? beat[i] - beat[i - 1] : double.NaN;
                double dbNext = i < G - 1 ? beat[i + 1] - beat[i] : double.NaN;
                double dsPrev = i > 0 ? gt[i] - gt[i - 1] : double.NaN;
                double dsNext = i < G - 1 ? gt[i + 1] - gt[i] : double.NaN;
                double frac = beat[i] - Math.Floor(beat[i]);
                long pb = (long)Vocab.RoundEven(frac * Vocab.BeatRes);
                f.Phase[i] = (int)(((pb % Vocab.BeatRes) + Vocab.BeatRes) % Vocab.BeatRes);
                f.Dbp[i] = Vocab.DBeatToBin(dbPrev);
                f.Dbn[i] = Vocab.DBeatToBin(dbNext);

                var c = new Span<float>(f.Cont, i * Vocab.NGroupCont, Vocab.NGroupCont);
                c[0] = (float)(double.IsFinite(dsPrev) ? Math.Log(dsPrev + 0.01) : 0.0);
                c[1] = (float)(double.IsFinite(dsNext) ? Math.Log(dsNext + 0.01) : 0.0);
                c[2] = (float)(Math.Min(double.IsNaN(dbPrev) ? 8.0 : dbPrev, 8.0) / 8.0);
                c[3] = (float)(Math.Min(double.IsNaN(dbNext) ? 8.0 : dbNext, 8.0) / 8.0);
                c[4] = (float)((gt[i] - gt[0]) / total);
                c[5] = (float)(Math.Log(1.0 + Math.Max(gt[i], 0.0)) / 6.0);
                c[6] = (float)(Math.Log(1.0 + Count(gt, i, 1.0)) / 3.0);
                c[7] = (float)(Math.Log(1.0 + Count(gt, i, 2 * spb)) / 3.0);
                c[8] = (float)(Math.Log(1.0 + Count(gt, i, 8 * spb)) / 4.0);
                c[9] = (float)(Math.Log(1.0 + (i - LowerBound(gt, gt[i] - 4 * spb - 1e-9))) / 3.0);
                c[10] = (float)(Math.Log(1.0 + (UpperBound(gt, gt[i] + 4 * spb + 1e-9) - i - 1)) / 3.0);
                c[11] = double.IsNaN(dbPrev) ? 1f : 0f;
                c[12] = double.IsNaN(dbNext) ? 1f : 0f;
                c[13] = (float)Math.Sin(2 * Math.PI * frac);
            }
            return f;
        }

        static double Count(double[] gt, int i, double win)
        {
            int lo = LowerBound(gt, gt[i] - win - 1e-9);
            int hi = UpperBound(gt, gt[i] + win + 1e-9);
            return hi - lo - 1;
        }

        /// <summary>a[i] ≧ v となる最初の i（a は昇順。ないときは a.Length）</summary>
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

        /// <summary>a[i] &gt; v となる最初の i（a は昇順。ないときは a.Length）</summary>
        internal static int UpperBound(double[] a, double v)
        {
            int lo = 0, hi = a.Length;
            while (lo < hi)
            {
                int mid = (lo + hi) >> 1;
                if (a[mid] <= v) lo = mid + 1;
                else hi = mid;
            }
            return lo;
        }

        public static GlobalFeatures Global(double difficulty, double bpm, int nGroups, double duration, int mirror = 0)
        {
            double d = difficulty;
            return new GlobalFeatures
            {
                Cont = new[]
                {
                    (float)(d / 30.0),
                    (float)((d / 30.0) * (d / 30.0)),
                    (float)Math.Log(Math.Max(bpm, 1.0) / 150.0),
                    (float)Math.Log(Math.Max(nGroups, 1) / 500.0),
                    (float)Math.Log(Math.Max(duration, 1.0) / 120.0),
                },
                DiffBin = (int)Math.Clamp(Math.Floor(d), 0, Vocab.NDiffBins - 1),
                Mirror = mirror,
            };
        }

        /// <summary>
        /// 各グループの最初のノーツのタイミングの記号（前のグループとの差を 1/48 拍で数えたもの。最初のグループは -2）。
        /// 同時押しの 2 つ目以降のノーツは -1 を使う。
        /// </summary>
        public static int[] GroupDtq(double[] gtimes, double bpm)
        {
            int G = gtimes.Length;
            var q = new int[G];
            for (int g = 0; g < G; g++)
            {
                if (g == 0)
                {
                    q[g] = -2;
                    continue;
                }
                double d = gtimes[g] * bpm / 60.0 - gtimes[g - 1] * bpm / 60.0;
                q[g] = (int)Math.Min(Vocab.RoundEven(d * Vocab.BeatRes), 100_000);
            }
            return q;
        }
    }
}
