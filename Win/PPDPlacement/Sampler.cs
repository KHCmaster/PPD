using System;

namespace PPDPlacement
{
    /// <summary>SplitMix64 の乱数（標準の SplitMix64 と同じ列。シードが同じなら同じ譜面になる）</summary>
    public sealed class SplitMix64
    {
        ulong state;

        public SplitMix64(ulong seed)
        {
            state = seed;
        }

        public ulong Next()
        {
            state += 0x9E3779B97F4A7C15UL;
            ulong z = state;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }

        /// <summary>[0, 1) の一様乱数（53 ビット）</summary>
        public double NextDouble() => (Next() >> 11) * (1.0 / (1UL << 53));
    }

    /// <summary>
    /// ロジットから値を 1 つ選ぶ（許可された値だけに絞り、温度で割り、top-p で上位に絞る）。
    /// 分布は倍精度で計算し、一様乱数 1 つで累積分布を逆にたどる（計算の順番を変えると、同じシードでも選ぶ値が変わることがある）。
    /// </summary>
    public sealed class Sampler
    {
        readonly double temperature;
        readonly double topP;
        readonly SplitMix64 rng;
        readonly ByProbability byProbability = new();
        double[] p = new double[128];
        int[] order = new int[128];

        public Sampler(double temperature, double topP, ulong seed)
        {
            this.temperature = temperature;
            this.topP = topP;
            rng = new SplitMix64(seed);
        }

        /// <summary>[0, 1) の一様乱数（サンプリングと同じ列から。コピーするかどうかを決める）</summary>
        public double Draw() => rng.NextDouble();

        /// <summary>allowed が null か、すべて false のときは絞らない</summary>
        public int Sample(ReadOnlySpan<float> logits, ReadOnlySpan<bool> allowed = default)
        {
            int n = logits.Length;
            bool mask = false;
            if (!allowed.IsEmpty)
            {
                if (allowed.Length != n) throw new ArgumentException("mask size mismatch");
                foreach (var a in allowed)
                {
                    if (a)
                    {
                        mask = true;
                        break;
                    }
                }
            }
            if (p.Length < n)
            {
                p = new double[n];
                order = new int[n];
            }
            for (int i = 0; i < n; i++) p[i] = mask && !allowed[i] ? double.NegativeInfinity : logits[i];
            if (temperature <= 0)
            {
                int best = 0;
                for (int i = 1; i < n; i++)
                {
                    if (p[i] > p[best]) best = i;
                }
                return best;
            }
            double mx = double.NegativeInfinity;
            for (int i = 0; i < n; i++)
            {
                p[i] /= temperature;
                if (p[i] > mx) mx = p[i];
            }
            double s = 0;
            for (int i = 0; i < n; i++)
            {
                p[i] = Math.Exp(p[i] - mx);
                s += p[i];
            }
            for (int i = 0; i < n; i++) p[i] /= s;
            if (topP < 1.0)
            {
                // 確率の大きい順（同じなら番号の小さい順）に、それより前の合計が top_p 未満のものを残す
                for (int i = 0; i < n; i++) order[i] = i;
                byProbability.P = p;
                Array.Sort(order, 0, n, byProbability);
                double c = 0;
                Span<bool> keep = n <= 128 ? stackalloc bool[n] : new bool[n];
                for (int j = 0; j < n; j++)
                {
                    int i = order[j];
                    if (j == 0 || c < topP) keep[i] = true;
                    c += p[i];
                }
                for (int i = 0; i < n; i++)
                {
                    if (!keep[i]) p[i] = 0.0;
                }
            }
            double total = 0;
            for (int i = 0; i < n; i++) total += p[i];
            double target = rng.NextDouble() * total;
            double cum = 0;
            int last = -1;
            for (int i = 0; i < n; i++)
            {
                if (p[i] > 0)
                {
                    cum += p[i];
                    last = i;
                    if (target < cum) return i;
                }
            }
            return last;
        }

        /// <summary>確率の大きい順、同じなら番号の小さい順</summary>
        sealed class ByProbability : System.Collections.Generic.IComparer<int>
        {
            public double[] P;

            public int Compare(int a, int b)
            {
                int r = P[b].CompareTo(P[a]);
                return r != 0 ? r : a.CompareTo(b);
            }
        }
    }
}
