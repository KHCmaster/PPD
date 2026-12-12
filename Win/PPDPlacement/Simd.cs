using System;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace PPDPlacement
{
    /// <summary>
    /// ベクトル演算。AVX2 と FMA が使える CPU では 256 ビットの SIMD 命令で、使えない CPU ではスカラーで計算する
    /// （Avx2.IsSupported などは JIT で定数になるので、使わない側のコードは消える）。
    /// </summary>
    internal static unsafe class Simd
    {
        public static bool Accelerated => Avx2.IsSupported && Fma.IsSupported;

        /// <summary>Σ a[i] b[i]</summary>
        public static float Dot(float* a, float* b, int n)
        {
            int i = 0;
            float s = 0;
            if (Avx2.IsSupported && Fma.IsSupported && n >= 8)
            {
                var s0 = Vector256<float>.Zero;
                var s1 = s0;
                var s2 = s0;
                var s3 = s0;
                for (; i <= n - 32; i += 32)
                {
                    s0 = Fma.MultiplyAdd(Avx.LoadVector256(a + i), Avx.LoadVector256(b + i), s0);
                    s1 = Fma.MultiplyAdd(Avx.LoadVector256(a + i + 8), Avx.LoadVector256(b + i + 8), s1);
                    s2 = Fma.MultiplyAdd(Avx.LoadVector256(a + i + 16), Avx.LoadVector256(b + i + 16), s2);
                    s3 = Fma.MultiplyAdd(Avx.LoadVector256(a + i + 24), Avx.LoadVector256(b + i + 24), s3);
                }
                for (; i <= n - 8; i += 8)
                {
                    s0 = Fma.MultiplyAdd(Avx.LoadVector256(a + i), Avx.LoadVector256(b + i), s0);
                }
                s = Vector256.Sum(Avx.Add(Avx.Add(s0, s1), Avx.Add(s2, s3)));
            }
            for (; i < n; i++) s += a[i] * b[i];
            return s;
        }

        /// <summary>Σ q[i] x[i]（q は int8）</summary>
        public static float DotI8(sbyte* q, float* x, int n)
        {
            int i = 0;
            float s = 0;
            if (Avx2.IsSupported && Fma.IsSupported && n >= 8)
            {
                var s0 = Vector256<float>.Zero;
                var s1 = s0;
                for (; i <= n - 16; i += 16)
                {
                    s0 = Fma.MultiplyAdd(I8ToF32(q + i), Avx.LoadVector256(x + i), s0);
                    s1 = Fma.MultiplyAdd(I8ToF32(q + i + 8), Avx.LoadVector256(x + i + 8), s1);
                }
                for (; i <= n - 8; i += 8)
                {
                    s0 = Fma.MultiplyAdd(I8ToF32(q + i), Avx.LoadVector256(x + i), s0);
                }
                s = Vector256.Sum(Avx.Add(s0, s1));
            }
            for (; i < n; i++) s += q[i] * x[i];
            return s;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static Vector256<float> I8ToF32(sbyte* p) => Avx.ConvertToVector256Single(Avx2.ConvertToVector256Int32(p));

        /// <summary>y[r] = Σ_k w[r, k] x[k]（r0 ≦ r &lt; r1。w は行優先で cols 列）</summary>
        public static void GemvF32(float* w, int cols, float* x, float* y, int r0, int r1)
        {
            int r = r0;
            if (Avx2.IsSupported && Fma.IsSupported && (cols & 7) == 0)
            {
                // 4 行ずつまとめて、x の読み込みを共有する
                for (; r <= r1 - 4; r += 4)
                {
                    float* p0 = w + (long)r * cols, p1 = p0 + cols, p2 = p1 + cols, p3 = p2 + cols;
                    var s0 = Vector256<float>.Zero;
                    var s1 = s0;
                    var s2 = s0;
                    var s3 = s0;
                    for (int k = 0; k < cols; k += 8)
                    {
                        var xv = Avx.LoadVector256(x + k);
                        s0 = Fma.MultiplyAdd(Avx.LoadVector256(p0 + k), xv, s0);
                        s1 = Fma.MultiplyAdd(Avx.LoadVector256(p1 + k), xv, s1);
                        s2 = Fma.MultiplyAdd(Avx.LoadVector256(p2 + k), xv, s2);
                        s3 = Fma.MultiplyAdd(Avx.LoadVector256(p3 + k), xv, s3);
                    }
                    y[r] = Vector256.Sum(s0);
                    y[r + 1] = Vector256.Sum(s1);
                    y[r + 2] = Vector256.Sum(s2);
                    y[r + 3] = Vector256.Sum(s3);
                }
            }
            for (; r < r1; r++) y[r] = Dot(w + (long)r * cols, x, cols);
        }

        /// <summary>y[r] = scale[r] Σ_k q[r, k] x[k]（r0 ≦ r &lt; r1。q は int8 で行優先）</summary>
        public static void GemvI8(sbyte* q, float* scale, int cols, float* x, float* y, int r0, int r1)
        {
            int r = r0;
            if (Avx2.IsSupported && Fma.IsSupported && (cols & 15) == 0)
            {
                // 4 行ずつ、列は 16 ずつ（行ごとに 2 本の累積で FMA の待ち時間を隠す）
                for (; r <= r1 - 4; r += 4)
                {
                    sbyte* p0 = q + (long)r * cols, p1 = p0 + cols, p2 = p1 + cols, p3 = p2 + cols;
                    // 2 ブロック先の 4 行を先読みしておく（重みは毎回メモリーから読むので、待ち時間を隠す）
                    if (r + 12 <= r1)
                    {
                        sbyte* pf = p0 + 8L * cols;
                        for (int i = 0; i < 4 * cols; i += 64) Sse.Prefetch0(pf + i);
                    }
                    var s0a = Vector256<float>.Zero;
                    var s0b = s0a;
                    var s1a = s0a;
                    var s1b = s0a;
                    var s2a = s0a;
                    var s2b = s0a;
                    var s3a = s0a;
                    var s3b = s0a;
                    for (int k = 0; k < cols; k += 16)
                    {
                        var xa = Avx.LoadVector256(x + k);
                        var xb = Avx.LoadVector256(x + k + 8);
                        s0a = Fma.MultiplyAdd(I8ToF32(p0 + k), xa, s0a);
                        s0b = Fma.MultiplyAdd(I8ToF32(p0 + k + 8), xb, s0b);
                        s1a = Fma.MultiplyAdd(I8ToF32(p1 + k), xa, s1a);
                        s1b = Fma.MultiplyAdd(I8ToF32(p1 + k + 8), xb, s1b);
                        s2a = Fma.MultiplyAdd(I8ToF32(p2 + k), xa, s2a);
                        s2b = Fma.MultiplyAdd(I8ToF32(p2 + k + 8), xb, s2b);
                        s3a = Fma.MultiplyAdd(I8ToF32(p3 + k), xa, s3a);
                        s3b = Fma.MultiplyAdd(I8ToF32(p3 + k + 8), xb, s3b);
                    }
                    y[r] = Vector256.Sum(Avx.Add(s0a, s0b)) * scale[r];
                    y[r + 1] = Vector256.Sum(Avx.Add(s1a, s1b)) * scale[r + 1];
                    y[r + 2] = Vector256.Sum(Avx.Add(s2a, s2b)) * scale[r + 2];
                    y[r + 3] = Vector256.Sum(Avx.Add(s3a, s3b)) * scale[r + 3];
                }
            }
            for (; r < r1; r++) y[r] = DotI8(q + (long)r * cols, x, cols) * scale[r];
        }

        /// <summary>y[i, j] = Σ_k x[i, k] w[j, k]（x は nRows × K、w は oRows × K、y の行の間隔は ldy）</summary>
        public static void GemmTile(float* x, int nRows, float* w, int oRows, int K, float* y, int ldy)
        {
            int i = 0;
            if (Avx2.IsSupported && Fma.IsSupported && (K & 7) == 0)
            {
                // x の 4 行 × w の 2 行を 8 本の累積で計算する
                for (; i <= nRows - 4; i += 4)
                {
                    float* x0 = x + (long)i * K, x1 = x0 + K, x2 = x1 + K, x3 = x2 + K;
                    float* yr = y + (long)i * ldy;
                    int j = 0;
                    for (; j <= oRows - 2; j += 2)
                    {
                        float* w0 = w + (long)j * K, w1 = w0 + K;
                        var a00 = Vector256<float>.Zero;
                        var a01 = a00;
                        var a10 = a00;
                        var a11 = a00;
                        var a20 = a00;
                        var a21 = a00;
                        var a30 = a00;
                        var a31 = a00;
                        for (int k = 0; k < K; k += 8)
                        {
                            var b0 = Avx.LoadVector256(w0 + k);
                            var b1 = Avx.LoadVector256(w1 + k);
                            var v = Avx.LoadVector256(x0 + k);
                            a00 = Fma.MultiplyAdd(v, b0, a00);
                            a01 = Fma.MultiplyAdd(v, b1, a01);
                            v = Avx.LoadVector256(x1 + k);
                            a10 = Fma.MultiplyAdd(v, b0, a10);
                            a11 = Fma.MultiplyAdd(v, b1, a11);
                            v = Avx.LoadVector256(x2 + k);
                            a20 = Fma.MultiplyAdd(v, b0, a20);
                            a21 = Fma.MultiplyAdd(v, b1, a21);
                            v = Avx.LoadVector256(x3 + k);
                            a30 = Fma.MultiplyAdd(v, b0, a30);
                            a31 = Fma.MultiplyAdd(v, b1, a31);
                        }
                        yr[j] = Vector256.Sum(a00);
                        yr[j + 1] = Vector256.Sum(a01);
                        yr[ldy + j] = Vector256.Sum(a10);
                        yr[ldy + j + 1] = Vector256.Sum(a11);
                        yr[2 * ldy + j] = Vector256.Sum(a20);
                        yr[2 * ldy + j + 1] = Vector256.Sum(a21);
                        yr[3 * ldy + j] = Vector256.Sum(a30);
                        yr[3 * ldy + j + 1] = Vector256.Sum(a31);
                    }
                    for (; j < oRows; j++)
                    {
                        float* wj = w + (long)j * K;
                        yr[j] = Dot(x0, wj, K);
                        yr[ldy + j] = Dot(x1, wj, K);
                        yr[2 * ldy + j] = Dot(x2, wj, K);
                        yr[3 * ldy + j] = Dot(x3, wj, K);
                    }
                }
            }
            for (; i < nRows; i++)
            {
                float* xi = x + (long)i * K;
                float* yr = y + (long)i * ldy;
                for (int j = 0; j < oRows; j++) yr[j] = Dot(xi, w + (long)j * K, K);
            }
        }

        /// <summary>y += a x</summary>
        public static void AddScaled(float* y, float a, float* x, int n)
        {
            int i = 0;
            if (Avx2.IsSupported && Fma.IsSupported)
            {
                var av = Vector256.Create(a);
                for (; i <= n - 8; i += 8)
                {
                    Avx.Store(y + i, Fma.MultiplyAdd(av, Avx.LoadVector256(x + i), Avx.LoadVector256(y + i)));
                }
            }
            for (; i < n; i++) y[i] += a * x[i];
        }

        /// <summary>y += x</summary>
        public static void Add(float* y, float* x, int n)
        {
            int i = 0;
            if (Avx.IsSupported)
            {
                for (; i <= n - 8; i += 8)
                {
                    Avx.Store(y + i, Avx.Add(Avx.LoadVector256(y + i), Avx.LoadVector256(x + i)));
                }
            }
            for (; i < n; i++) y[i] += x[i];
        }

        /// <summary>y += s q（q は int8）</summary>
        public static void AddScaledI8(float* y, float s, sbyte* q, int n)
        {
            int i = 0;
            if (Avx2.IsSupported && Fma.IsSupported)
            {
                var sv = Vector256.Create(s);
                for (; i <= n - 8; i += 8)
                {
                    Avx.Store(y + i, Fma.MultiplyAdd(I8ToF32(q + i), sv, Avx.LoadVector256(y + i)));
                }
            }
            for (; i < n; i++) y[i] += q[i] * s;
        }

        /// <summary>Σ x[i]^2</summary>
        public static float SumSquares(float* x, int n)
        {
            int i = 0;
            float s = 0;
            if (Avx2.IsSupported && Fma.IsSupported && n >= 8)
            {
                var s0 = Vector256<float>.Zero;
                var s1 = s0;
                for (; i <= n - 16; i += 16)
                {
                    var a = Avx.LoadVector256(x + i);
                    var b = Avx.LoadVector256(x + i + 8);
                    s0 = Fma.MultiplyAdd(a, a, s0);
                    s1 = Fma.MultiplyAdd(b, b, s1);
                }
                for (; i <= n - 8; i += 8)
                {
                    var a = Avx.LoadVector256(x + i);
                    s0 = Fma.MultiplyAdd(a, a, s0);
                }
                s = Vector256.Sum(Avx.Add(s0, s1));
            }
            for (; i < n; i++) s += x[i] * x[i];
            return s;
        }

        /// <summary>dst = x / sqrt(mean(x^2) + eps) * w（RMSNorm）</summary>
        public static void RmsNorm(float* x, float* w, float* dst, int n, float eps = 1e-6f)
        {
            float r = 1f / MathF.Sqrt(SumSquares(x, n) / n + eps);
            int i = 0;
            if (Avx.IsSupported)
            {
                var rv = Vector256.Create(r);
                for (; i <= n - 8; i += 8)
                {
                    Avx.Store(dst + i, Avx.Multiply(Avx.Multiply(Avx.LoadVector256(x + i), rv), Avx.LoadVector256(w + i)));
                }
            }
            for (; i < n; i++) dst[i] = x[i] * r * w[i];
        }

        /// <summary>
        /// 1 つのクエリーで n 個のキー・バリューを見る注意（1 ヘッド分）。k と v は n 行 × hd 列で隙間なく並ぶ。
        /// scores は n 個分の作業領域。
        /// </summary>
        public static void Attend(float* q, float* k, float* v, int n, int hd, float scale, float* scores, float* output)
        {
            float mx = Scores(q, k, n, hd, scale, scores);
            float sum = ExpSum(scores, n, mx);
            WeightedSum(scores, v, n, hd, 1f / sum, output);
        }

        /// <summary><see cref="Attend(float*, float*, float*, int, int, float, float*, float*)"/> を配列で呼ぶ（テスト用）</summary>
        public static void Attend(float[] q, float[] k, float[] v, int n, int hd, float scale, float[] scores, float[] output)
        {
            fixed (float* pq = q, pk = k, pv = v, ps = scores, po = output)
            {
                Attend(pq, pk, pv, n, hd, scale, ps, po);
            }
        }

        /// <summary>scores[t] = (q · k[t]) × scale（k は n 行 × hd 列）。最大値を返す</summary>
        public static float Scores(float* q, float* k, int n, int hd, float scale, float* scores)
        {
            int t = 0;
            float mx = float.NegativeInfinity;
            if (Avx2.IsSupported && Fma.IsSupported && (hd & 7) == 0)
            {
                // 4 つのキーを一度に（それぞれ別の累積で計算し、まとめて横に足す）
                var sv = Vector128.Create(scale);
                var mv = Vector128.Create(float.NegativeInfinity);
                for (; t <= n - 4; t += 4)
                {
                    float* k0 = k + (long)t * hd, k1 = k0 + hd, k2 = k1 + hd, k3 = k2 + hd;
                    var a0 = Vector256<float>.Zero;
                    var a1 = a0;
                    var a2 = a0;
                    var a3 = a0;
                    for (int j = 0; j < hd; j += 8)
                    {
                        var qv = Avx.LoadVector256(q + j);
                        a0 = Fma.MultiplyAdd(Avx.LoadVector256(k0 + j), qv, a0);
                        a1 = Fma.MultiplyAdd(Avx.LoadVector256(k1 + j), qv, a1);
                        a2 = Fma.MultiplyAdd(Avx.LoadVector256(k2 + j), qv, a2);
                        a3 = Fma.MultiplyAdd(Avx.LoadVector256(k3 + j), qv, a3);
                    }
                    var h = Avx.HorizontalAdd(Avx.HorizontalAdd(a0, a1), Avx.HorizontalAdd(a2, a3));
                    var s4 = Sse.Multiply(Sse.Add(h.GetLower(), h.GetUpper()), sv);
                    Sse.Store(scores + t, s4);
                    mv = Sse.Max(mv, s4);
                }
                mx = MathF.Max(MathF.Max(mv.GetElement(0), mv.GetElement(1)), MathF.Max(mv.GetElement(2), mv.GetElement(3)));
            }
            for (; t < n; t++)
            {
                float s = Dot(q, k + (long)t * hd, hd) * scale;
                scores[t] = s;
                if (s > mx) mx = s;
            }
            return mx;
        }

        /// <summary>s[t] = exp(s[t] - mx) にして、その合計を返す</summary>
        public static float ExpSum(float* s, int n, float mx)
        {
            int t = 0;
            float sum = 0;
            if (Avx2.IsSupported && Fma.IsSupported)
            {
                var m = Vector256.Create(mx);
                var acc = Vector256<float>.Zero;
                for (; t <= n - 8; t += 8)
                {
                    var e = Exp(Avx.Subtract(Avx.LoadVector256(s + t), m));
                    Avx.Store(s + t, e);
                    acc = Avx.Add(acc, e);
                }
                sum = Vector256.Sum(acc);
            }
            for (; t < n; t++)
            {
                float e = MathF.Exp(s[t] - mx);
                s[t] = e;
                sum += e;
            }
            return sum;
        }

        /// <summary>output = scale × Σ_t w[t] v[t]（v は n 行 × hd 列）</summary>
        public static void WeightedSum(float* w, float* v, int n, int hd, float scale, float* output)
        {
            if (Avx2.IsSupported && Fma.IsSupported && hd == 64)
            {
                // 64 次元なら出力の全体をレジスターに置いたまま足していく
                var o0 = Vector256<float>.Zero;
                var o1 = o0;
                var o2 = o0;
                var o3 = o0;
                var o4 = o0;
                var o5 = o0;
                var o6 = o0;
                var o7 = o0;
                for (int t = 0; t < n; t++)
                {
                    var a = Vector256.Create(w[t]);
                    float* vt = v + (long)t * 64;
                    o0 = Fma.MultiplyAdd(a, Avx.LoadVector256(vt), o0);
                    o1 = Fma.MultiplyAdd(a, Avx.LoadVector256(vt + 8), o1);
                    o2 = Fma.MultiplyAdd(a, Avx.LoadVector256(vt + 16), o2);
                    o3 = Fma.MultiplyAdd(a, Avx.LoadVector256(vt + 24), o3);
                    o4 = Fma.MultiplyAdd(a, Avx.LoadVector256(vt + 32), o4);
                    o5 = Fma.MultiplyAdd(a, Avx.LoadVector256(vt + 40), o5);
                    o6 = Fma.MultiplyAdd(a, Avx.LoadVector256(vt + 48), o6);
                    o7 = Fma.MultiplyAdd(a, Avx.LoadVector256(vt + 56), o7);
                }
                var sc = Vector256.Create(scale);
                Avx.Store(output, Avx.Multiply(o0, sc));
                Avx.Store(output + 8, Avx.Multiply(o1, sc));
                Avx.Store(output + 16, Avx.Multiply(o2, sc));
                Avx.Store(output + 24, Avx.Multiply(o3, sc));
                Avx.Store(output + 32, Avx.Multiply(o4, sc));
                Avx.Store(output + 40, Avx.Multiply(o5, sc));
                Avx.Store(output + 48, Avx.Multiply(o6, sc));
                Avx.Store(output + 56, Avx.Multiply(o7, sc));
                return;
            }
            new Span<float>(output, hd).Clear();
            for (int t = 0; t < n; t++) AddScaled(output, w[t], v + (long)t * hd, hd);
            for (int j = 0; j < hd; j++) output[j] *= scale;
        }

        /// <summary>
        /// exp を 8 個まとめて（Cephes の expf と同じ多項式。誤差は数 ulp。-88.38 より小さい値は 0 にする）
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Exp(Vector256<float> x)
        {
            var under = Avx.CompareLessThan(x, Vector256.Create(-88.3762626647949f));
            x = Avx.Min(x, Vector256.Create(88.3762626647949f));
            x = Avx.Max(x, Vector256.Create(-88.3762626647949f));
            var fx = Avx.RoundToNegativeInfinity(Fma.MultiplyAdd(x, Vector256.Create(1.44269504088896341f), Vector256.Create(0.5f)));
            x = Fma.MultiplyAddNegated(fx, Vector256.Create(0.693359375f), x);
            x = Fma.MultiplyAddNegated(fx, Vector256.Create(-2.12194440e-4f), x);
            var z = Avx.Multiply(x, x);
            var y = Vector256.Create(1.9875691500E-4f);
            y = Fma.MultiplyAdd(y, x, Vector256.Create(1.3981999507E-3f));
            y = Fma.MultiplyAdd(y, x, Vector256.Create(8.3334519073E-3f));
            y = Fma.MultiplyAdd(y, x, Vector256.Create(4.1665795894E-2f));
            y = Fma.MultiplyAdd(y, x, Vector256.Create(1.6666665459E-1f));
            y = Fma.MultiplyAdd(y, x, Vector256.Create(5.0000001201E-1f));
            y = Fma.MultiplyAdd(y, z, Avx.Add(x, Vector256.Create(1f)));
            var pow2 = Avx2.ShiftLeftLogical(Avx2.Add(Avx.ConvertToVector256Int32(fx), Vector256.Create(127)), 23).AsSingle();
            return Avx.AndNot(under, Avx.Multiply(y, pow2));
        }
    }

    /// <summary>活性化関数など、要素ごとの計算</summary>
    internal static class MathX
    {
        /// <summary>誤差関数。Numerical Recipes の erfc の近似（相対誤差 1.2e-7 以下）を倍精度で計算する</summary>
        public static double Erf(double x)
        {
            double z = Math.Abs(x);
            double t = 1.0 / (1.0 + 0.5 * z);
            double erfc = t * Math.Exp(-z * z - 1.26551223 + t * (1.00002368 + t * (0.37409196 + t * (0.09678418
                + t * (-0.18628806 + t * (0.27886807 + t * (-1.13520398 + t * (1.48851587
                + t * (-0.82215223 + t * 0.17087277)))))))));
            return x >= 0 ? 1.0 - erfc : erfc - 1.0;
        }

        /// <summary>GELU（tanh の近似ではなく誤差関数による正確な形）</summary>
        public static void Gelu(Span<float> x)
        {
            for (int i = 0; i < x.Length; i++)
            {
                double v = x[i];
                x[i] = (float)(0.5 * v * (1.0 + Erf(v * 0.70710678118654752440)));
            }
        }

        /// <summary>g = silu(g) * u（SwiGLU の中間）</summary>
        public static void SiluMul(Span<float> g, ReadOnlySpan<float> u)
        {
            for (int i = 0; i < g.Length; i++)
            {
                float v = g[i];
                g[i] = v / (1f + MathF.Exp(-v)) * u[i];
            }
        }
    }
}
