using System;
using System.Security.Cryptography;
using System.Text;

namespace PPDPlacement
{
    /// <summary>
    /// Python の random.Random（メルセンヌ・ツイスター）と同じ乱数。文字列のシード（version 2: 文字列 + その SHA-512 を整数にしたもの）、
    /// random / gauss / betavariate / gammavariate / randrange / randint が Python と同じ列を返す。
    /// 生成時の補正のうち、譜面ごとの癖の揺らぎと区間コピーの計画に使う（モデルのサンプリングは <see cref="Sampler"/>）。
    /// </summary>
    public sealed class PyRandom
    {
        const int N = 624, M = 397;
        const uint MatrixA = 0x9908b0dfU, UpperMask = 0x80000000U, LowerMask = 0x7fffffffU;
        static readonly double Log4 = Math.Log(4.0);
        static readonly double SgMagicConst = 1.0 + Math.Log(4.5);

        readonly uint[] mt = new uint[N];
        int mti = N + 1;
        double? gaussNext;

        public PyRandom(string seed)
        {
            var a = Encoding.UTF8.GetBytes(seed);
            var bytes = new byte[a.Length + 64];
            Array.Copy(a, bytes, a.Length);
            SHA512.HashData(a, bytes.AsSpan(a.Length));
            // int.from_bytes(bytes)（ビッグエンディアン）を 32 ビットずつ下の桁から並べる。上の桁の 0 は使わない
            int first = 0;
            while (first < bytes.Length && bytes[first] == 0) first++;
            int nbytes = bytes.Length - first;
            int words = nbytes == 0 ? 1 : (nbytes + 3) / 4;
            var key = new uint[words];
            for (int i = 0; i < nbytes; i++)
            {
                int b = bytes[bytes.Length - 1 - i];
                key[i / 4] |= (uint)b << (8 * (i % 4));
            }
            InitByArray(key);
        }

        void InitGenrand(uint s)
        {
            mt[0] = s;
            for (mti = 1; mti < N; mti++)
            {
                mt[mti] = (uint)(1812433253U * (mt[mti - 1] ^ (mt[mti - 1] >> 30)) + (uint)mti);
            }
        }

        void InitByArray(uint[] key)
        {
            InitGenrand(19650218U);
            int i = 1, j = 0;
            int k = N > key.Length ? N : key.Length;
            for (; k > 0; k--)
            {
                mt[i] = (uint)((mt[i] ^ ((mt[i - 1] ^ (mt[i - 1] >> 30)) * 1664525U)) + key[j] + (uint)j);
                i++;
                j++;
                if (i >= N)
                {
                    mt[0] = mt[N - 1];
                    i = 1;
                }
                if (j >= key.Length) j = 0;
            }
            for (k = N - 1; k > 0; k--)
            {
                mt[i] = (uint)((mt[i] ^ ((mt[i - 1] ^ (mt[i - 1] >> 30)) * 1566083941U)) - (uint)i);
                i++;
                if (i >= N)
                {
                    mt[0] = mt[N - 1];
                    i = 1;
                }
            }
            mt[0] = 0x80000000U;
        }

        uint GenrandUInt32()
        {
            uint y;
            if (mti >= N)
            {
                int kk;
                for (kk = 0; kk < N - M; kk++)
                {
                    y = (mt[kk] & UpperMask) | (mt[kk + 1] & LowerMask);
                    mt[kk] = mt[kk + M] ^ (y >> 1) ^ ((y & 1U) != 0 ? MatrixA : 0U);
                }
                for (; kk < N - 1; kk++)
                {
                    y = (mt[kk] & UpperMask) | (mt[kk + 1] & LowerMask);
                    mt[kk] = mt[kk + (M - N)] ^ (y >> 1) ^ ((y & 1U) != 0 ? MatrixA : 0U);
                }
                y = (mt[N - 1] & UpperMask) | (mt[0] & LowerMask);
                mt[N - 1] = mt[M - 1] ^ (y >> 1) ^ ((y & 1U) != 0 ? MatrixA : 0U);
                mti = 0;
            }
            y = mt[mti++];
            y ^= y >> 11;
            y ^= (y << 7) & 0x9d2c5680U;
            y ^= (y << 15) & 0xefc60000U;
            y ^= y >> 18;
            return y;
        }

        /// <summary>random.random(): [0, 1) の一様乱数（53 ビット）</summary>
        public double Random()
        {
            uint a = GenrandUInt32() >> 5, b = GenrandUInt32() >> 6;
            return (a * 67108864.0 + b) * (1.0 / 9007199254740992.0);
        }

        /// <summary>random.getrandbits(k)（k は 32 以下）</summary>
        uint GetRandBits(int k) => k <= 0 ? 0U : GenrandUInt32() >> (32 - k);

        /// <summary>random.randrange(n): 0 以上 n 未満の整数</summary>
        public int RandRange(int n)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(n);
            int k = 32 - System.Numerics.BitOperations.LeadingZeroCount((uint)n);
            uint r = GetRandBits(k);
            while (r >= (uint)n) r = GetRandBits(k);
            return (int)r;
        }

        /// <summary>random.randint(a, b): a 以上 b 以下の整数</summary>
        public int RandInt(int a, int b) => a + RandRange(b - a + 1);

        /// <summary>random.gauss(mu, sigma)（2 つずつ作り、2 つ目を次の呼び出しで返す）</summary>
        public double Gauss(double mu = 0.0, double sigma = 1.0)
        {
            double z;
            if (gaussNext.HasValue)
            {
                z = gaussNext.Value;
                gaussNext = null;
            }
            else
            {
                double x2pi = Random() * (2.0 * Math.PI);
                double g2rad = Math.Sqrt(-2.0 * Math.Log(1.0 - Random()));
                z = Math.Cos(x2pi) * g2rad;
                gaussNext = Math.Sin(x2pi) * g2rad;
            }
            return mu + z * sigma;
        }

        /// <summary>random.gammavariate(alpha, beta)</summary>
        public double GammaVariate(double alpha, double beta)
        {
            if (alpha <= 0.0 || beta <= 0.0) throw new ArgumentException("gammavariate: alpha and beta must be > 0.0");
            if (alpha > 1.0)
            {
                double ainv = Math.Sqrt(2.0 * alpha - 1.0);
                double bbb = alpha - Log4;
                double ccc = alpha + ainv;
                while (true)
                {
                    double u1 = Random();
                    if (!(1e-7 < u1 && u1 < 0.9999999)) continue;
                    double u2 = 1.0 - Random();
                    double v = Math.Log(u1 / (1.0 - u1)) / ainv;
                    double x = alpha * Math.Exp(v);
                    double z = u1 * u1 * u2;
                    double r = bbb + ccc * v - x;
                    if (r + SgMagicConst - 4.5 * z >= 0.0 || r >= Math.Log(z)) return x * beta;
                }
            }
            if (alpha == 1.0) return -Math.Log(1.0 - Random()) * beta;
            double xx;
            while (true)
            {
                double u = Random();
                double b = (Math.E + alpha) / Math.E;
                double p = b * u;
                xx = p <= 1.0 ? Math.Pow(p, 1.0 / alpha) : -Math.Log((b - p) / alpha);
                double u1 = Random();
                if (p > 1.0)
                {
                    if (u1 <= Math.Pow(xx, alpha - 1.0)) break;
                }
                else if (u1 <= Math.Exp(-xx))
                {
                    break;
                }
            }
            return xx * beta;
        }

        /// <summary>random.betavariate(alpha, beta)</summary>
        public double BetaVariate(double alpha, double beta)
        {
            double y = GammaVariate(alpha, 1.0);
            return y != 0.0 ? y / (y + GammaVariate(beta, 1.0)) : 0.0;
        }
    }
}
