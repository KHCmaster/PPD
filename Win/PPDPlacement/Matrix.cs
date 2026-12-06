using System;
using System.IO;
using System.Threading.Tasks;

namespace PPDPlacement
{
    /// <summary>
    /// 重みの行列（出力 × 入力、行優先）。fp32 か、int8 と行ごとのスケール（重み = q × scale）で持つ。
    /// 埋め込みの表もこの形で持ち、行を取り出して使う。
    /// </summary>
    public sealed class Matrix
    {
        public int Rows { get; }
        public int Cols { get; }
        internal readonly float[] F;
        internal readonly sbyte[] Q;
        internal readonly float[] Scale;

        public bool IsQuantized => Q != null;

        public Matrix(int rows, int cols, float[] values)
        {
            if (values.Length != (long)rows * cols) throw new ArgumentException("size mismatch", nameof(values));
            Rows = rows;
            Cols = cols;
            F = values;
        }

        public Matrix(int rows, int cols, sbyte[] q, float[] scale)
        {
            if (q.Length != (long)rows * cols || scale.Length != rows) throw new ArgumentException("size mismatch");
            Rows = rows;
            Cols = cols;
            Q = q;
            Scale = scale;
        }

        /// <summary>name（2 次元）を読む。name.qscale があれば int8 として読む</summary>
        public static Matrix Load(SafeTensorsReader reader, string name)
        {
            var info = reader.Info(name);
            if (info.Shape.Length != 2) throw new InvalidDataException($"{name} is not a matrix");
            int rows = checked((int)info.Shape[0]), cols = checked((int)info.Shape[1]);
            if (reader.Contains(name + ".qscale"))
            {
                return new Matrix(rows, cols, reader.ReadInt8(name), reader.ReadFloat(name + ".qscale"));
            }
            return new Matrix(rows, cols, reader.ReadFloat(name));
        }

        public long ByteSize => Q != null ? Q.Length + Scale.Length * 4L : F.Length * 4L;

        /// <summary>y[r] = W[r, :] · x（r0 ≦ r &lt; r1）</summary>
        public unsafe void Gemv(ReadOnlySpan<float> x, Span<float> y, int r0, int r1)
        {
            if (x.Length < Cols || y.Length < r1) throw new ArgumentException("size mismatch");
            fixed (float* px = x)
            fixed (float* py = y)
            {
                if (Q != null)
                {
                    fixed (sbyte* pq = Q)
                    fixed (float* ps = Scale)
                    {
                        Simd.GemvI8(pq, ps, Cols, px, py, r0, r1);
                    }
                }
                else
                {
                    fixed (float* pw = F)
                    {
                        Simd.GemvF32(pw, Cols, px, py, r0, r1);
                    }
                }
            }
        }

        /// <summary>y = W x</summary>
        public void Gemv(ReadOnlySpan<float> x, Span<float> y) => Gemv(x, y, 0, Rows);

        /// <summary>W[r, :] · x</summary>
        public unsafe float DotRow(int r, ReadOnlySpan<float> x)
        {
            fixed (float* px = x)
            {
                if (Q != null)
                {
                    fixed (sbyte* pq = &Q[(long)r * Cols])
                    {
                        return Simd.DotI8(pq, px, Cols) * Scale[r];
                    }
                }
                fixed (float* pw = &F[(long)r * Cols])
                {
                    return Simd.Dot(pw, px, Cols);
                }
            }
        }

        /// <summary>dst += W[r, :]</summary>
        public unsafe void AddRow(int r, Span<float> dst)
        {
            if ((uint)r >= (uint)Rows) throw new ArgumentOutOfRangeException(nameof(r));
            fixed (float* pd = dst)
            {
                if (Q != null)
                {
                    fixed (sbyte* pq = &Q[(long)r * Cols])
                    {
                        Simd.AddScaledI8(pd, Scale[r], pq, Cols);
                    }
                }
                else
                {
                    fixed (float* pw = &F[(long)r * Cols])
                    {
                        Simd.Add(pd, pw, Cols);
                    }
                }
            }
        }

        /// <summary>行 r0..r1 を fp32 で dst に書く</summary>
        public void Dequantize(int r0, int r1, Span<float> dst)
        {
            int n = Cols;
            for (int r = r0; r < r1; r++)
            {
                var d = dst.Slice((r - r0) * n, n);
                if (Q != null)
                {
                    float s = Scale[r];
                    var q = new ReadOnlySpan<sbyte>(Q, r * n, n);
                    for (int i = 0; i < n; i++) d[i] = q[i] * s;
                }
                else
                {
                    new ReadOnlySpan<float>(F, r * n, n).CopyTo(d);
                }
            }
        }

        const int TileOut = 64;
        const int TileRows = 128;

        /// <summary>Y（n × Rows）= X（n × Cols）W^T。タイルに分けて並列に計算する</summary>
        public unsafe void Gemm(float[] x, int n, float[] y)
        {
            if (x.Length < (long)n * Cols || y.Length < (long)n * Rows) throw new ArgumentException("size mismatch");
            int K = Cols, O = Rows;
            int nTo = (O + TileOut - 1) / TileOut, nTn = (n + TileRows - 1) / TileRows;
            Parallel.For(0, nTo * nTn, () => Q != null ? new float[TileOut * K] : null, (tile, _, wbuf) =>
            {
                int to = tile % nTo, tn = tile / nTo;
                int o0 = to * TileOut, o1 = Math.Min(O, o0 + TileOut);
                int n0 = tn * TileRows, n1 = Math.Min(n, n0 + TileRows);
                if (Q != null) Dequantize(o0, o1, wbuf);
                fixed (float* px = x)
                fixed (float* py = y)
                fixed (float* pf = F)
                fixed (float* pb = wbuf)
                {
                    float* w = Q != null ? pb : pf + (long)o0 * K;
                    Simd.GemmTile(px + (long)n0 * K, n1 - n0, w, o1 - o0, K, py + (long)n0 * O + o0, O);
                }
                return wbuf;
            }, _ => { });
        }
    }

    /// <summary>全結合層（y = W x + b。b はないこともある）</summary>
    public sealed class Linear
    {
        public Matrix W { get; }
        public float[] Bias { get; }
        public int Out => W.Rows;
        public int In => W.Cols;

        public Linear(Matrix w, float[] bias)
        {
            if (bias != null && bias.Length != w.Rows) throw new ArgumentException("bias size mismatch");
            W = w;
            Bias = bias;
        }

        public static Linear Load(SafeTensorsReader reader, string prefix, bool bias)
        {
            return new Linear(Matrix.Load(reader, prefix + ".weight"), bias ? reader.ReadFloat(prefix + ".bias") : null);
        }

        public void Forward(ReadOnlySpan<float> x, Span<float> y)
        {
            W.Gemv(x, y);
            if (Bias != null)
            {
                for (int i = 0; i < Bias.Length; i++) y[i] += Bias[i];
            }
        }

        /// <summary>Y（n × Out）= X（n × In）W^T + b</summary>
        public void Forward(float[] x, int n, float[] y)
        {
            W.Gemm(x, n, y);
            if (Bias != null)
            {
                int o = Out;
                for (int r = 0; r < n; r++)
                {
                    for (int i = 0; i < o; i++) y[r * o + i] += Bias[i];
                }
            }
        }
    }
}
