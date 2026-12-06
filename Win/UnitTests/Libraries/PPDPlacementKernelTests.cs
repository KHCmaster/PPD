using PPDPlacement;
using System;
using System.Linq;
using System.Runtime.Intrinsics;
using Xunit;

namespace UnitTests.Libraries
{
    /// <summary>
    /// 自動配置のライブラリ（PPDPlacement）の SIMD の計算、乱数、量子化の補助を、素直な計算や既知の値と比べるテストです。
    /// </summary>
    public sealed class PPDPlacementKernelTests
    {
        static float[] Rand(Random r, int n, float scale = 1f) => [.. Enumerable.Range(0, n).Select(_ => (float)(r.NextDouble() * 2 - 1) * scale)];

        [Fact]
        public void SplitMix64_MatchesTheStandardSequence()
        {
            // 標準の SplitMix64 の出力（シード 0 の最初の値は 0xE220A8397B1DCDAF）。NextDouble は上位 53 ビット
            var r = new SplitMix64(12345);
            Assert.Equal([2454886589211414944UL, 3778200017661327597UL, 2205171434679333405UL], new[] { r.Next(), r.Next(), r.Next() });
            r = new SplitMix64(0);
            Assert.Equal([0.8833108082136426, 0.43152799704850997, 0.026433771592597743], new[] { r.NextDouble(), r.NextDouble(), r.NextDouble() });
        }

        [Theory]
        [InlineData(-3.0, -0.9999779095030014)]
        [InlineData(-0.5, -0.5204998778130465)]
        [InlineData(0.0, 0.0)]
        [InlineData(1e-3, 0.0011283787909692365)]
        [InlineData(0.3, 0.3286267594591274)]
        [InlineData(1.0, 0.8427007929497149)]
        [InlineData(2.5, 0.999593047982555)]
        public void Erf_MatchesKnownValues(double x, double expected)
        {
            // 倍精度の erf の値
            Assert.True(Math.Abs(MathX.Erf(x) - expected) < 3e-7, $"erf({x})");
        }

        [Fact]
        public void VectorExp_IsAccurate()
        {
            if (!Simd.Accelerated)
            {
                return;
            }
            for (float x = -90f; x <= 5f; x += 0.0137f)
            {
                float e = Simd.Exp(Vector256.Create(x)).GetElement(0);
                float r = MathF.Exp(x);
                if (x < -87f)
                {
                    // 非正規化数の範囲は 0 でよい
                    Assert.True(Math.Abs(e - r) < 1e-37f, $"exp({x})");
                }
                else
                {
                    Assert.True(Math.Abs(e - r) <= 4e-7f * r, $"exp({x}) = {e}, expected {r}");
                }
            }
        }

        [Theory]
        [InlineData(1408, 512)]
        [InlineData(512, 1408)]
        [InlineData(81, 512)]
        [InlineData(7, 14)]
        [InlineData(13, 5)]
        public void Gemv_MatchesScalar(int rows, int cols)
        {
            var rnd = new Random(rows * 31 + cols);
            sbyte[] q = [.. Enumerable.Range(0, rows * cols).Select(_ => (sbyte)rnd.Next(-127, 128))];
            float[] scale = [.. Rand(rnd, rows, 0.01f).Select(Math.Abs)];
            var f = Rand(rnd, rows * cols);
            var x = Rand(rnd, cols);
            var yq = new float[rows];
            var yf = new float[rows];
            new Matrix(rows, cols, q, scale).Gemv(x, yq);
            new Matrix(rows, cols, f).Gemv(x, yf);
            for (int r = 0; r < rows; r++)
            {
                double eq = 0, ef = 0;
                for (int c = 0; c < cols; c++)
                {
                    eq += q[r * cols + c] * (double)x[c];
                    ef += f[r * cols + c] * (double)x[c];
                }
                eq *= scale[r];
                Assert.True(Math.Abs(yq[r] - eq) < 1e-4 * (1 + Math.Abs(eq)), $"int8 row {r}");
                Assert.True(Math.Abs(yf[r] - ef) < 1e-4 * (1 + Math.Abs(ef)), $"f32 row {r}");
            }
        }

        [Theory]
        [InlineData(37, 512, 70, false)]
        [InlineData(130, 64, 9, true)]
        [InlineData(5, 14, 64, false)]
        public void Gemm_MatchesGemv(int n, int cols, int rows, bool quantized)
        {
            var rnd = new Random(n + cols + rows);
            var m = quantized
                ? new Matrix(rows, cols, [.. Enumerable.Range(0, rows * cols).Select(_ => (sbyte)rnd.Next(-127, 128))], Rand(rnd, rows, 0.01f))
                : new Matrix(rows, cols, Rand(rnd, rows * cols));
            var x = Rand(rnd, n * cols);
            var y = new float[n * rows];
            m.Gemm(x, n, y);
            var yr = new float[rows];
            for (int i = 0; i < n; i++)
            {
                m.Gemv(new ReadOnlySpan<float>(x, i * cols, cols), yr);
                for (int j = 0; j < rows; j++)
                {
                    Assert.True(Math.Abs(y[i * rows + j] - yr[j]) < 1e-4f * (1 + Math.Abs(yr[j])));
                }
            }
        }

        [Theory]
        [InlineData(1, 64)]
        [InlineData(7, 64)]
        [InlineData(300, 64)]
        [InlineData(33, 16)]
        public void Attend_MatchesScalar(int n, int hd)
        {
            var rnd = new Random(n * hd);
            var q = Rand(rnd, hd);
            var k = Rand(rnd, n * hd);
            var v = Rand(rnd, n * hd);
            var scores = new float[n];
            var o = new float[hd];
            float scale = 1f / MathF.Sqrt(hd);
            Simd.Attend(q, k, v, n, hd, scale, scores, o);
            var s = new double[n];
            for (int t = 0; t < n; t++)
            {
                for (int j = 0; j < hd; j++)
                {
                    s[t] += q[j] * (double)k[t * hd + j];
                }
                s[t] *= scale;
            }
            double max = s.Max(), sum = s.Sum(value => Math.Exp(value - max));
            for (int j = 0; j < hd; j++)
            {
                double e = 0;
                for (int t = 0; t < n; t++)
                {
                    e += Math.Exp(s[t] - max) / sum * v[t * hd + j];
                }
                Assert.True(Math.Abs(o[j] - e) < 1e-5, $"dim {j}");
            }
        }

        [Fact]
        public void QuantisationHelpers_MapValuesToBins()
        {
            // 丸めは偶数への丸め（5 / 10 = 0.5 は 0、15 / 10 = 1.5 は 2）
            Assert.Equal(0, Vocab.XToBin(5.0));
            Assert.Equal(2, Vocab.XToBin(15.0));
            Assert.Equal(80, Vocab.XToBin(900.0));
            Assert.Equal(0, Vocab.YToBin(-20.0));
            Assert.Equal(45, Vocab.YToBin(449.0));
            Assert.Equal(0, Vocab.AngleToBin(0.0));
            Assert.Equal(71, Vocab.AngleToBin(-5 * Math.PI / 180));
            Assert.Equal(36, Vocab.AngleToBin(Math.PI));
            Assert.Equal(0, Vocab.AngleToBin(2 * Math.PI - 1e-9));
            Assert.Equal(0, Vocab.HoldToClass(false, 1.0));
            // HoldBeats[12] = 1
            Assert.Equal(13, Vocab.HoldToClass(true, 1.0));
            Assert.Equal(1, Vocab.HoldToClass(true, 0.0));
            Assert.Equal(26, Vocab.HoldToClass(true, 100.0));
            Assert.Equal(0, Vocab.DBeatToBin(double.NaN));
            Assert.Equal(1, Vocab.DBeatToBin(0.0));
            Assert.Equal(48, Vocab.DBeatToBin(1.0));
            Assert.Equal(192, Vocab.DBeatToBin(4.0));
            Assert.Equal(193, Vocab.DBeatToBin(4.5));
            Assert.Equal(197, Vocab.DBeatToBin(8.0));
            Assert.Equal(208, Vocab.DBeatToBin(1e6));
        }

        [Fact]
        public void Sampler_HonoursMaskTemperatureAndTopP()
        {
            float[] logits = [2f, 1f, 0.5f, -1f, 3f];
            var greedy = new Sampler(0, 1, 1);
            Assert.Equal(4, greedy.Sample(logits));
            Assert.Equal(0, greedy.Sample(logits, [true, true, false, false, false]));
            // 何も許さない指定は無視する
            Assert.Equal(4, greedy.Sample(logits, new bool[5]));
            var s = new Sampler(1, 1, 7);
            var counts = new int[5];
            bool[] allowed = [false, true, true, true, false];
            for (int i = 0; i < 20000; i++)
            {
                counts[s.Sample(logits, allowed)]++;
            }
            Assert.Equal(0, counts[0]);
            Assert.Equal(0, counts[4]);
            double z = Math.Exp(1) + Math.Exp(0.5) + Math.Exp(-1);
            Assert.InRange(counts[1] / 20000.0, Math.Exp(1) / z - 0.02, Math.Exp(1) / z + 0.02);
            // top-p 0.7：確率の大きい順（値 4 が 0.62、値 0 が 0.23）に、それより前の合計が 0.7 未満のものだけ → 値 4 と 0
            var topP = new Sampler(1, 0.7, 3);
            int[] top = [4, 0];
            for (int i = 0; i < 2000; i++)
            {
                Assert.Contains(topP.Sample(logits), top);
            }
            // 同じシードなら同じ列
            var a = new Sampler(0.9, 0.95, 42);
            var b = new Sampler(0.9, 0.95, 42);
            for (int i = 0; i < 100; i++)
            {
                Assert.Equal(a.Sample(logits), b.Sample(logits));
            }
        }
    }
}
