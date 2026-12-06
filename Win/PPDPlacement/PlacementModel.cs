using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;

namespace PPDPlacement
{
    /// <summary>モデルの構成（チェックポイントの metadata の "config"）</summary>
    public sealed class ModelConfig
    {
        public int DModel = 512, NHeads = 8, NEncLayers = 4, NDecLayers = 8, DFF = 1408, NMirror = 2;
        public bool HeadAttn, HeadFfn, RelLogits, Retrieve, DeltaEmbed, PrevDelta, Phrase;
        public int CopyHeads, PosLayers;

        public int HeadDim => DModel / NHeads;

        public static ModelConfig FromJson(string json)
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            int I(string k, int d) => r.TryGetProperty(k, out var v) ? v.GetInt32() : d;
            bool B(string k) => r.TryGetProperty(k, out var v) && v.GetBoolean();
            var c = new ModelConfig
            {
                DModel = I("d_model", 512),
                NHeads = I("n_heads", 8),
                NEncLayers = I("n_enc_layers", 4),
                NDecLayers = I("n_dec_layers", 8),
                DFF = I("d_ff", 1408),
                NMirror = I("n_mirror", 2),
                HeadAttn = B("head_attn"),
                HeadFfn = B("head_ffn"),
                RelLogits = B("rel_logits"),
                CopyHeads = I("copy_heads", 0),
                Retrieve = B("retrieve"),
                PosLayers = I("pos_layers", 0),
                DeltaEmbed = B("delta_embed"),
                PrevDelta = B("prev_delta"),
                Phrase = B("phrase"),
            };
            if (c.DModel % c.NHeads != 0 || c.HeadDim % 2 != 0) throw new InvalidDataException("invalid model shape");
            return c;
        }
    }

    /// <summary>Transformer の 1 層（RMSNorm → 自己注意 → RMSNorm → SwiGLU）</summary>
    internal sealed class Block
    {
        public float[] N1, N2;
        public Matrix Qkv, Out, Gate, Up, Down;

        public static Block Load(SafeTensorsReader r, string p) => new Block
        {
            N1 = r.ReadFloat(p + ".n1.weight"),
            N2 = r.ReadFloat(p + ".n2.weight"),
            Qkv = Matrix.Load(r, p + ".attn.qkv.weight"),
            Out = Matrix.Load(r, p + ".attn.out.weight"),
            Gate = Matrix.Load(r, p + ".ffn.w_gate.weight"),
            Up = Matrix.Load(r, p + ".ffn.w_up.weight"),
            Down = Matrix.Load(r, p + ".ffn.w_down.weight"),
        };
    }

    /// <summary>属性ごとの出力（残差の MLP と分類）</summary>
    internal sealed class HeadBlock
    {
        public float[] N1, N2;
        public Linear Ff0, Ff3, Cls;

        public static HeadBlock Load(SafeTensorsReader r, string p) => new HeadBlock
        {
            N1 = r.ReadFloat(p + ".n1.weight"),
            N2 = r.ReadFloat(p + ".n2.weight"),
            Ff0 = Linear.Load(r, p + ".ff.0", true),
            Ff3 = Linear.Load(r, p + ".ff.3", true),
            Cls = Linear.Load(r, p + ".cls", true),
        };
    }

    /// <summary>属性の手順から、それまでのノーツのデコーダーの状態を見る注意</summary>
    internal sealed class HeadAttention
    {
        public float[] Norm;
        public Matrix Q, Out;

        public static HeadAttention Load(SafeTensorsReader r, string p) => new HeadAttention
        {
            Norm = r.ReadFloat(p + ".norm.weight"),
            Q = Matrix.Load(r, p + ".q.weight"),
            Out = Matrix.Load(r, p + ".out.weight"),
        };
    }

    /// <summary>回転位置埋め込み（隣り合う 2 要素の組を回す）</summary>
    internal sealed class Rope
    {
        public readonly int Dim;
        readonly float[] inv;

        public Rope(int dim)
        {
            Dim = dim;
            inv = new float[dim / 2];
            for (int i = 0; i < inv.Length; i++)
            {
                float e = (2 * i) / (float)dim;
                inv[i] = 1f / (float)Math.Pow(10000.0, e);
            }
        }

        public void Angles(int pos, Span<float> cos, Span<float> sin)
        {
            for (int i = 0; i < inv.Length; i++)
            {
                float f = pos * inv[i];
                cos[i] = MathF.Cos(f);
                sin[i] = MathF.Sin(f);
            }
        }

        /// <summary>v（Dim 要素）を回す。cos / sin は Angles で求めたもの</summary>
        public static void Apply(Span<float> v, ReadOnlySpan<float> cos, ReadOnlySpan<float> sin)
        {
            for (int i = 0; i < cos.Length; i++)
            {
                float x1 = v[2 * i], x2 = v[2 * i + 1];
                float c = cos[i], s = sin[i];
                v[2 * i] = x1 * c - x2 * s;
                v[2 * i + 1] = x1 * s + x2 * c;
            }
        }
    }

    /// <summary>
    /// v3 の配置モデル（推論だけ）。重みは読み込んだ後は変えないので、
    /// 複数の生成で共有できる（生成ごとの状態は DecodeSession が持つ）。
    /// </summary>
    public sealed class PlacementModel
    {
        public const string Format = "ppd-placement-v3";

        /// <summary>AVX2 と FMA の SIMD 命令で計算するか（使えない CPU ではスカラーで計算する）</summary>
        public static bool SimdAccelerated => Simd.Accelerated;

        public ModelConfig Config { get; private set; }
        /// <summary>重みの持ち方（"int8-row" か "f32"）</summary>
        public string Weights { get; private set; }
        public string Epoch { get; private set; }

        internal int D;
        internal Rope HeadRope, CopyRope;

        // 曲全体
        internal Linear GlobCont;
        internal Matrix GlobDiff, GlobMirror;
        // エンコーダー
        internal Matrix EDbp, EDbn, EPhase;
        internal Linear ECont0, ECont2;
        internal Block[] EncLayers;
        internal float[] EncNorm;
        // デコーダーの入力
        internal Matrix DEnc, DIdx, DKnownNg, PKind, PHold, PX, PY, PAngle, PSame;
        internal Block[] DecLayers;
        internal float[] DecNorm;
        // 属性の手順
        internal HeadBlock[] Heads;                 // 手順ごと（ngroup, kind, hold, x, y, angle）
        internal Matrix[] AttrEmb;                  // a_ngroup .. a_y（angle の後はない）
        internal float[] HkvNorm;
        internal Matrix Hkv;
        internal HeadAttention[] HAtt;              // kind .. angle（ngroup は null）
        internal Linear[] Rel;                      // x, y, angle だけ
        internal Block[] PosLayers;
        internal Matrix DxEmb, DyEmb, PdxEmb, PdyEmb;
        internal Matrix QLen, QKind, QHold, QX, QY, QAngle;
        internal Linear[] QGate;                    // kind .. angle
        internal Matrix[] CpQ, CpK;                 // kind .. angle
        internal Matrix PhSrc;                      // フレーズの元ごとの埋め込み（phrase）
        internal Linear[] PhGate;                   // kind .. angle：スロットごとのゲート
        internal float[][] PhBias;                  // kind .. angle：(スロット, 一致数, x / y の一致) ごとのボーナス

        /// <summary>重みファイルの metadata に入っていた生成時の補正（"calib"。なければ null）</summary>
        public Calibration Calibration { get; private set; }

        public long ParameterBytes { get; private set; }

        public static PlacementModel Load(string path)
        {
            using var r = new SafeTensorsReader(path);
            if (!r.Metadata.TryGetValue("format", out var format) || format != Format)
            {
                throw new InvalidDataException($"{path} is not a v3 placement model");
            }
            var c = ModelConfig.FromJson(r.Metadata["config"]);
            var m = new PlacementModel
            {
                Config = c,
                D = c.DModel,
                Weights = r.Metadata.TryGetValue("weights", out var w) ? w : "f32",
                Epoch = r.Metadata.TryGetValue("epoch", out var e) ? e : "?",
                HeadRope = new Rope(c.HeadDim),
                CopyRope = new Rope(Vocab.CopyDK),
            };
            Matrix M(string name) => Matrix.Load(r, name + ".weight");
            m.GlobCont = Linear.Load(r, "glob_cont", true);
            m.GlobDiff = M("glob_diff");
            m.GlobMirror = M("glob_mirror");
            m.EDbp = M("e_dbp");
            m.EDbn = M("e_dbn");
            m.EPhase = M("e_phase");
            m.ECont0 = Linear.Load(r, "e_cont.0", true);
            m.ECont2 = Linear.Load(r, "e_cont.2", true);
            m.EncLayers = new Block[c.NEncLayers];
            for (int i = 0; i < c.NEncLayers; i++) m.EncLayers[i] = Block.Load(r, $"enc_layers.{i}");
            m.EncNorm = r.ReadFloat("enc_norm.weight");
            m.DEnc = M("d_enc");
            m.DIdx = M("d_idx");
            m.DKnownNg = M("d_known_ng");
            m.PKind = M("p_kind");
            m.PHold = M("p_hold");
            m.PX = M("p_x");
            m.PY = M("p_y");
            m.PAngle = M("p_angle");
            m.PSame = M("p_same");
            m.DecLayers = new Block[c.NDecLayers];
            for (int i = 0; i < c.NDecLayers; i++) m.DecLayers[i] = Block.Load(r, $"dec_layers.{i}");
            m.DecNorm = r.ReadFloat("dec_norm.weight");
            m.Heads = new HeadBlock[Vocab.NSteps];
            m.AttrEmb = new Matrix[Vocab.NSteps];
            for (int s = 0; s < Vocab.NSteps; s++)
            {
                m.Heads[s] = HeadBlock.Load(r, "h_" + Vocab.StepNames[s]);
                if (s != Vocab.StepAngle) m.AttrEmb[s] = M("a_" + Vocab.StepNames[s]);
            }
            if (c.HeadAttn)
            {
                m.HkvNorm = r.ReadFloat("hkv_norm.weight");
                m.Hkv = M("hkv");
                m.HAtt = new HeadAttention[Vocab.NSteps];
                for (int s = Vocab.StepKind; s < Vocab.NSteps; s++) m.HAtt[s] = HeadAttention.Load(r, "hatt." + Vocab.StepNames[s]);
            }
            if (c.RelLogits)
            {
                m.Rel = new Linear[Vocab.NSteps];
                for (int s = Vocab.StepX; s < Vocab.NSteps; s++) m.Rel[s] = Linear.Load(r, "r_" + Vocab.StepNames[s], true);
            }
            if (c.PosLayers > 0)
            {
                m.PosLayers = new Block[c.PosLayers];
                for (int i = 0; i < c.PosLayers; i++) m.PosLayers[i] = Block.Load(r, $"pos_layers.{i}");
            }
            if (c.DeltaEmbed)
            {
                m.DxEmb = M("dx_emb");
                m.DyEmb = M("dy_emb");
            }
            if (c.PrevDelta)
            {
                m.PdxEmb = M("pdx_emb");
                m.PdyEmb = M("pdy_emb");
            }
            if (c.Retrieve)
            {
                m.QLen = M("q_len");
                m.QKind = M("q_kind");
                m.QHold = M("q_hold");
                m.QX = M("q_x");
                m.QY = M("q_y");
                m.QAngle = M("q_angle");
                m.QGate = new Linear[Vocab.NSteps];
                for (int s = Vocab.StepKind; s < Vocab.NSteps; s++) m.QGate[s] = Linear.Load(r, "q_gate." + Vocab.StepNames[s], true);
            }
            if (c.CopyHeads > 0)
            {
                m.CpQ = new Matrix[Vocab.NSteps];
                m.CpK = new Matrix[Vocab.NSteps];
                for (int s = Vocab.StepKind; s < Vocab.NSteps; s++)
                {
                    m.CpQ[s] = M("cp_q." + Vocab.StepNames[s]);
                    m.CpK[s] = M("cp_k." + Vocab.StepNames[s]);
                }
            }
            if (c.Phrase)
            {
                m.PhSrc = M("ph_src");
                m.PhGate = new Linear[Vocab.NSteps];
                m.PhBias = new float[Vocab.NSteps][];
                for (int s = Vocab.StepKind; s < Vocab.NSteps; s++)
                {
                    m.PhGate[s] = Linear.Load(r, "ph_gate." + Vocab.StepNames[s], true);
                    m.PhBias[s] = r.ReadFloat("ph_bias." + Vocab.StepNames[s] + ".weight");
                }
            }
            if (r.Metadata.TryGetValue("calib", out var calib) && !string.IsNullOrWhiteSpace(calib))
            {
                m.Calibration = Calibration.FromJson(calib);
            }
            long bytes = 0;
            foreach (var t in r.Tensors.Values) bytes += t.End - t.Begin;
            m.ParameterBytes = bytes;
            return m;
        }

        // ── 曲全体 ───────────────────────────────────────────────────────────────

        internal float[] GlobalVector(GlobalFeatures gl)
        {
            var g = new float[D];
            GlobCont.Forward(gl.Cont, g);
            GlobDiff.AddRow(gl.DiffBin, g);
            GlobMirror.AddRow(gl.Mirror, g);
            return g;
        }

        // ── エンコーダー ─────────────────────────────────────────────────────────

        /// <summary>タイミングのエンコーダーの出力を d_enc に通したもの（G × D）</summary>
        internal float[] EncodeProjected(GroupFeatures gf, float[] gvec, int G)
        {
            int d = D;
            var x = new float[G * d];
            var h0 = new float[G * d];
            ECont0.Forward(gf.Cont, G, h0);
            Parallel.For(0, G, i => MathX.Gelu(new Span<float>(h0, i * d, d)));
            ECont2.Forward(h0, G, x);
            Parallel.For(0, G, i =>
            {
                var row = new Span<float>(x, i * d, d);
                EDbp.AddRow(gf.Dbp[i], row);
                EDbn.AddRow(gf.Dbn[i], row);
                EPhase.AddRow(gf.Phase[i], row);
                for (int j = 0; j < d; j++) row[j] += gvec[j];
            });
            var rope = BuildRopeTable(HeadRope, G);
            foreach (var layer in EncLayers) BlockFull(layer, x, G, rope);
            NormRows(x, G, EncNorm, x);
            var proj = new float[G * d];
            DEnc.Gemm(x, G, proj);
            return proj;
        }

        static (float[] cos, float[] sin) BuildRopeTable(Rope rope, int n)
        {
            int half = rope.Dim / 2;
            var cos = new float[n * half];
            var sin = new float[n * half];
            for (int p = 0; p < n; p++) rope.Angles(p, cos.AsSpan(p * half, half), sin.AsSpan(p * half, half));
            return (cos, sin);
        }

        unsafe void NormRows(float[] x, int n, float[] w, float[] dst)
        {
            int d = D;
            Parallel.For(0, n, i =>
            {
                fixed (float* px = &x[i * d])
                fixed (float* pd = &dst[i * d])
                fixed (float* pw = w)
                {
                    Simd.RmsNorm(px, pw, pd, d);
                }
            });
        }

        /// <summary>全位置の 1 層（双方向の注意。エンコーダー用）</summary>
        unsafe void BlockFull(Block b, float[] x, int G, (float[] cos, float[] sin) rope)
        {
            int d = D, H = Config.NHeads, hd = Config.HeadDim, half = hd / 2, ff = Config.DFF;
            var xn = new float[G * d];
            NormRows(x, G, b.N1, xn);
            var qkv = new float[G * 3 * d];
            b.Qkv.Gemm(xn, G, qkv);
            Parallel.For(0, G, i =>
            {
                var c = new ReadOnlySpan<float>(rope.cos, i * half, half);
                var s = new ReadOnlySpan<float>(rope.sin, i * half, half);
                for (int h = 0; h < H; h++)
                {
                    Rope.Apply(new Span<float>(qkv, i * 3 * d + h * hd, hd), c, s);
                    Rope.Apply(new Span<float>(qkv, i * 3 * d + d + h * hd, hd), c, s);
                }
            });
            // キーとバリューをヘッドごとに隙間なく並べ直す（ヘッド h の位置 t は (h * G + t) * hd から）
            var kh = new float[G * d];
            var vh = new float[G * d];
            Parallel.For(0, G, t =>
            {
                for (int h = 0; h < H; h++)
                {
                    Array.Copy(qkv, t * 3 * d + d + h * hd, kh, (h * G + t) * hd, hd);
                    Array.Copy(qkv, t * 3 * d + 2 * d + h * hd, vh, (h * G + t) * hd, hd);
                }
            });
            var att = new float[G * d];
            float scale = 1f / MathF.Sqrt(hd);
            Parallel.For(0, G, () => new float[G], (i, _, scores) =>
            {
                fixed (float* pq = qkv)
                fixed (float* pk = kh)
                fixed (float* pv = vh)
                fixed (float* pa = att)
                fixed (float* ps = scores)
                {
                    for (int h = 0; h < H; h++)
                    {
                        Simd.Attend(pq + (long)i * 3 * d + h * hd, pk + (long)h * G * hd, pv + (long)h * G * hd, G, hd, scale,
                            ps, pa + (long)i * d + h * hd);
                    }
                }
                return scores;
            }, _ => { });
            var o = new float[G * d];
            b.Out.Gemm(att, G, o);
            AddInPlace(x, o);
            NormRows(x, G, b.N2, xn);
            var g = new float[G * ff];
            var u = new float[G * ff];
            b.Gate.Gemm(xn, G, g);
            b.Up.Gemm(xn, G, u);
            Parallel.For(0, G, i => MathX.SiluMul(new Span<float>(g, i * ff, ff), new ReadOnlySpan<float>(u, i * ff, ff)));
            b.Down.Gemm(g, G, o);
            AddInPlace(x, o);
        }

        static unsafe void AddInPlace(float[] y, float[] x)
        {
            fixed (float* py = y)
            fixed (float* px = x)
            {
                Simd.Add(py, px, y.Length);
            }
        }

        // ── 1 ノーツずつのデコード ───────────────────────────────────────────────

        /// <summary>1 位置分の 1 層（キャッシュに足してから、それまでの全位置を見る）</summary>
        internal unsafe void BlockStep(Block b, KVCache cache, float[] x, DecodeSession s)
        {
            int d = D, H = Config.NHeads, hd = Config.HeadDim;
            fixed (float* px = x)
            fixed (float* pxn = s.Xn)
            fixed (float* pn1 = b.N1)
            {
                Simd.RmsNorm(px, pn1, pxn, d);
            }
            s.Gemv(b.Qkv, s.Xn, s.Qkv);
            for (int h = 0; h < H; h++)
            {
                Rope.Apply(new Span<float>(s.Qkv, h * hd, hd), s.RopeCos, s.RopeSin);
                Rope.Apply(new Span<float>(s.Qkv, d + h * hd, hd), s.RopeCos, s.RopeSin);
            }
            cache.Append(new ReadOnlySpan<float>(s.Qkv, d, d), new ReadOnlySpan<float>(s.Qkv, 2 * d, d));
            s.AttendHeads(s.Qkv, cache, H, hd, s.Att);
            s.Gemv(b.Out, s.Att, s.O);
            fixed (float* px = x)
            fixed (float* po = s.O)
            fixed (float* pxn = s.Xn)
            fixed (float* pn2 = b.N2)
            {
                Simd.Add(px, po, d);
                Simd.RmsNorm(px, pn2, pxn, d);
            }
            s.Gemv2(b.Gate, s.G, b.Up, s.U, s.Xn);
            MathX.SiluMul(s.G, s.U);
            s.Gemv(b.Down, s.G, s.O);
            fixed (float* px = x)
            fixed (float* po = s.O)
            {
                Simd.Add(px, po, d);
            }
        }

        /// <summary>デコーダーを 1 位置進める。x（入力）は書き換える。h に dec_norm の後の状態を書く</summary>
        internal unsafe void DecodeStep(DecodeSession s, float[] x, float[] h)
        {
            for (int i = 0; i < DecLayers.Length; i++) BlockStep(DecLayers[i], s.DecCaches[i], x, s);
            fixed (float* px = x)
            fixed (float* ph = h)
            fixed (float* pw = DecNorm)
            {
                Simd.RmsNorm(px, pw, ph, D);
            }
            if (Config.HeadAttn)
            {
                // 属性の手順の注意が見るキーとバリュー（キーにだけ RoPE を掛ける）
                fixed (float* ph = h)
                fixed (float* pxn = s.Xn)
                fixed (float* pw = HkvNorm)
                {
                    Simd.RmsNorm(ph, pw, pxn, D);
                }
                s.Gemv(Hkv, s.Xn, s.Kv2);
                int hd = Config.HeadDim;
                for (int hh = 0; hh < Config.NHeads; hh++)
                {
                    Rope.Apply(new Span<float>(s.Kv2, hh * hd, hd), s.RopeCos, s.RopeSin);
                }
                s.HeadCache.Append(new ReadOnlySpan<float>(s.Kv2, 0, D), new ReadOnlySpan<float>(s.Kv2, D, D));
            }
        }

        /// <summary>
        /// 属性の手順を 1 つ進める。z は手順の状態で、head_ffn のときは MLP の後の値に置き換える。
        /// logits と f（分類の直前の特徴）を書く。prev は前のノーツのビン（相対ロジット用）、retrieved は取り出した値。
        /// </summary>
        internal unsafe void HeadStep(int step, DecodeSession s, float[] z, int prev, int retrieved, float[] logits, float[] f,
            PhraseQuery phrase = null, int curX = 0, int curY = 0)
        {
            int d = D;
            if (Config.HeadAttn && step != Vocab.StepNGroup)
            {
                var ha = HAtt[step];
                fixed (float* pz = z)
                fixed (float* pxn = s.Xn)
                fixed (float* pw = ha.Norm)
                {
                    Simd.RmsNorm(pz, pw, pxn, d);
                }
                s.Gemv(ha.Q, s.Xn, s.Q);
                int H = Config.NHeads, hd = Config.HeadDim;
                for (int h = 0; h < H; h++) Rope.Apply(new Span<float>(s.Q, h * hd, hd), s.RopeCos, s.RopeSin);
                s.AttendHeads(s.Q, s.HeadCache, H, hd, s.Att);
                s.Gemv(ha.Out, s.Att, s.O);
                fixed (float* pz = z)
                fixed (float* po = s.O)
                {
                    Simd.Add(pz, po, d);
                }
            }
            var hb = Heads[step];
            fixed (float* pz = z)
            fixed (float* pxn = s.Xn)
            fixed (float* pw = hb.N1)
            {
                Simd.RmsNorm(pz, pw, pxn, d);
            }
            s.Forward(hb.Ff0, s.Xn, s.Ff);
            MathX.Gelu(s.Ff);
            s.Forward(hb.Ff3, s.Ff, s.O);
            // u = z + ff(n1(z))
            for (int i = 0; i < d; i++) s.U2[i] = z[i] + s.O[i];
            fixed (float* pu = s.U2)
            fixed (float* pf = f)
            fixed (float* pw = hb.N2)
            {
                Simd.RmsNorm(pu, pw, pf, d);
            }
            int C = Vocab.StepSizes[step];
            hb.Cls.Forward(f, logits.AsSpan(0, C));
            if (Config.RelLogits && step >= Vocab.StepX && prev < C)
            {
                // 前のノーツとの差（offset 表）と和（mirror 表）で決まる項
                var rel = Rel[step];
                rel.Forward(f, s.RelOut.AsSpan(0, rel.Out));
                var r = s.RelOut;
                int p = Math.Min(prev, C - 1);
                if (step == Vocab.StepAngle)
                {
                    for (int b = 0; b < C; b++) logits[b] += r[((b - p) % C + C) % C] + r[C + (b + p) % C];
                }
                else
                {
                    int R = 2 * C - 1;
                    for (int b = 0; b < C; b++) logits[b] += r[b - p + C - 1] + r[R + b + p];
                }
            }
            if (Config.Retrieve && step != Vocab.StepNGroup && retrieved < C)
            {
                var gate = QGate[step];
                logits[retrieved] += gate.W.DotRow(0, f) + gate.Bias[0];
            }
            if (Config.Phrase && step != Vocab.StepNGroup && phrase != null) PhraseTerm(step, s, f, phrase, curX, curY, logits, C);
            if (Config.HeadFfn) Array.Copy(s.U2, z, d);
        }

        /// <summary>
        /// フレーズの候補へのゲートつきのボーナス。スロットごとに、ゲート（特徴からの線形）と
        /// (スロット, 一致数, 決めた x / y と候補が同じか) の表の和を、そのスロットの候補の値に足す。
        /// </summary>
        void PhraseTerm(int step, DecodeSession s, float[] f, PhraseQuery ph, int curX, int curY, float[] logits, int C)
        {
            int n = Phrase.NSlot;
            var gate = s.PhGate;
            PhGate[step].Forward(f, gate.AsSpan(0, n));
            var bias = PhBias[step];
            var extra = s.PhExtra;
            Array.Clear(extra, 0, C + 1);
            var cand = ph.Cand[step];
            var cx = ph.Cand[Vocab.StepX];
            var cy = ph.Cand[Vocab.StepY];
            for (int slot = 0; slot < n; slot++)
            {
                int c = cand[slot];
                if (c >= C) continue;                   // 候補なし（0 を足すのと同じ）
                int cnt = Math.Clamp(ph.C[slot], 0, Phrase.MaxC);
                int m = 0;
                if (step == Vocab.StepY) m = cx[slot] == curX ? 1 : 0;
                else if (step == Vocab.StepAngle) m = (cx[slot] == curX ? 1 : 0) + 2 * (cy[slot] == curY ? 1 : 0);
                int bi = (slot * (Phrase.MaxC + 1) + cnt) * 4 + m;
                extra[c] += gate[slot] + bias[bi];
            }
            for (int i = 0; i < C; i++) logits[i] += extra[i];
        }

        /// <summary>フレーズの元の埋め込みの和（デコーダーの入力に足す。sum に書く）</summary>
        internal void PhraseSourceSum(PhraseQuery ph, float[] sum)
        {
            Array.Clear(sum);
            foreach (int v in ph.Src) PhSrc.AddRow(v, sum);
        }

        /// <summary>
        /// コピー注意：生成の分布と、似た状態だった以前のノーツの値を混ぜた対数確率を logProbs に書く。
        /// このノーツのキーは s に保留し、値が決まったら CopyCommit で足す。
        /// </summary>
        internal void CopyStep(int step, DecodeSession s, float[] f, float[] logits, float[] logProbs)
        {
            int H = Config.CopyHeads, dk = Vocab.CopyDK, C = Vocab.StepSizes[step];
            var kNew = s.CopyPendingK[step];
            s.Gemv2(CpQ[step], s.CopyQ, CpK[step], kNew, f);
            for (int h = 0; h < H; h++)
            {
                Rope.Apply(new Span<float>(s.CopyQ, h * dk, dk), s.CopyCos, s.CopySin);
                Rope.Apply(new Span<float>(kNew, h * dk, dk), s.CopyCos, s.CopySin);
            }
            var cache = s.CopyCaches[step];
            int n = cache.Count;
            var a = s.CopyWeights(H, n);
            if (n == 0)
            {
                a[0][0] = 1f;
            }
            else
            {
                // ヘッドごとに [生成, 以前のノーツ 0..n-1] の注意の重みを求め、ヘッドの平均を a[0] に足す
                s.ForHeads(H, h => s.CopyHead(h, cache, n, a[h]));
                var a0 = a[0];
                for (int h = 1; h < H; h++)
                {
                    var ah = a[h];
                    for (int j = 0; j <= n; j++) a0[j] += ah[j];
                }
                for (int j = 0; j <= n; j++) a0[j] /= H;
            }
            var w = a[0];
            // p = a[0] softmax(logits) + Σ a[1 + j] [値 = v_j]
            float lmx = float.NegativeInfinity;
            for (int i = 0; i < C; i++) lmx = MathF.Max(lmx, logits[i]);
            float lsum = 0;
            for (int i = 0; i < C; i++)
            {
                float e = MathF.Exp(logits[i] - lmx);
                logProbs[i] = e;
                lsum += e;
            }
            for (int i = 0; i < C; i++) logProbs[i] = w[0] * (logProbs[i] / lsum);
            var vals = cache.Values;
            for (int j = 0; j < n; j++) logProbs[vals[j]] += w[j + 1];
            for (int i = 0; i < C; i++) logProbs[i] = MathF.Log(MathF.Max(logProbs[i], 1e-9f));
        }

        internal static void CopyCommit(int step, DecodeSession s, int value)
        {
            s.CopyCaches[step].Append(s.CopyPendingK[step], value);
        }

        /// <summary>位置の層（pos_layers。HOLD の後の状態に掛ける）</summary>
        internal void PosStack(DecodeSession s, float[] z)
        {
            for (int i = 0; i < PosLayers.Length; i++) BlockStep(PosLayers[i], s.PosCaches[i], z, s);
        }

        /// <summary>value - prev の表の番号（どちらかが「なし」= n なら 2n - 1）</summary>
        internal static int DeltaIndex(int value, int prev, int n)
        {
            if (value >= n || prev >= n) return 2 * n - 1;
            return value - prev + (n - 1);
        }
    }

    /// <summary>
    /// 自己注意のキーとバリューのキャッシュ。ヘッドごとに位置の順で隙間なく並べる
    /// （ヘッド h の位置 t は (h * Capacity + t) * hd から。注意の計算でメモリーを順に読めるように）。
    /// </summary>
    internal sealed class KVCache
    {
        public float[] K, V;
        public int Count, Capacity;
        readonly int heads, hd;

        public KVCache(int heads, int hd, int capacity = 256)
        {
            this.heads = heads;
            this.hd = hd;
            Capacity = capacity;
            K = new float[heads * hd * capacity];
            V = new float[heads * hd * capacity];
        }

        /// <summary>ヘッド h の先頭の位置（K / V の中の添字）</summary>
        public long HeadOffset(int h) => (long)h * Capacity * hd;

        /// <summary>k と v は heads × hd（ヘッドの順）</summary>
        public void Append(ReadOnlySpan<float> k, ReadOnlySpan<float> v)
        {
            if (Count == Capacity) Grow();
            for (int h = 0; h < heads; h++)
            {
                k.Slice(h * hd, hd).CopyTo(new Span<float>(K, (h * Capacity + Count) * hd, hd));
                if (!v.IsEmpty) v.Slice(h * hd, hd).CopyTo(new Span<float>(V, (h * Capacity + Count) * hd, hd));
            }
            Count++;
        }

        void Grow()
        {
            int cap = Capacity * 2;
            var k = new float[heads * hd * cap];
            var v = new float[heads * hd * cap];
            for (int h = 0; h < heads; h++)
            {
                Array.Copy(K, h * Capacity * hd, k, h * cap * hd, Count * hd);
                Array.Copy(V, h * Capacity * hd, v, h * cap * hd, Count * hd);
            }
            K = k;
            V = v;
            Capacity = cap;
        }
    }

    /// <summary>コピー注意のキー（KVCache と同じ並び。バリューは使わない）と、各ノーツの値</summary>
    internal sealed class CopyCache
    {
        public readonly KVCache Keys;
        public int[] Values = new int[256];

        public CopyCache(int heads, int dk)
        {
            Keys = new KVCache(heads, dk);
        }

        public int Count => Keys.Count;

        public void Append(ReadOnlySpan<float> k, int value)
        {
            if (Count == Values.Length) Array.Resize(ref Values, Values.Length * 2);
            Values[Count] = value;
            Keys.Append(k, ReadOnlySpan<float>.Empty);
        }
    }

    /// <summary>1 回の生成の状態（キャッシュと作業領域）</summary>
    internal sealed class DecodeSession
    {
        public readonly KVCache[] DecCaches, PosCaches;
        public readonly KVCache HeadCache;
        public readonly CopyCache[] CopyCaches;
        public readonly float[][] CopyPendingK;
        public readonly float[] Xn, Qkv, Att, O, G, U, U2, Q, Kv2, Ff, RelOut, CopyQ;
        public readonly float[] PhGate = new float[Phrase.NSlot], PhExtra = new float[Vocab.NX + 1];
        public readonly float[] RopeCos, RopeSin, CopyCos, CopySin;
        /// <summary>並列に計算するときのワーカー（null なら呼び出し元のスレッドだけで計算する）</summary>
        public WorkerPool Pool;
        float[][] workerScores = { new float[256] };
        readonly float attScale;

        // これより小さい行列は分けない（分ける手間の方が大きい）
        const int MinParallelRows = 64;
        const long MinParallelSize = 64 * 1024;

        public DecodeSession(PlacementModel m)
        {
            var c = m.Config;
            int d = c.DModel;
            DecCaches = new KVCache[c.NDecLayers];
            for (int i = 0; i < DecCaches.Length; i++) DecCaches[i] = new KVCache(c.NHeads, c.HeadDim);
            PosCaches = new KVCache[c.PosLayers];
            for (int i = 0; i < PosCaches.Length; i++) PosCaches[i] = new KVCache(c.NHeads, c.HeadDim);
            HeadCache = c.HeadAttn ? new KVCache(c.NHeads, c.HeadDim) : null;
            CopyCaches = new CopyCache[Vocab.NSteps];
            CopyPendingK = new float[Vocab.NSteps][];
            if (c.CopyHeads > 0)
            {
                for (int s = Vocab.StepKind; s < Vocab.NSteps; s++)
                {
                    CopyCaches[s] = new CopyCache(c.CopyHeads, Vocab.CopyDK);
                    CopyPendingK[s] = new float[c.CopyHeads * Vocab.CopyDK];
                }
            }
            Xn = new float[d];
            Qkv = new float[3 * d];
            Att = new float[d];
            O = new float[d];
            G = new float[c.DFF];
            U = new float[c.DFF];
            U2 = new float[d];
            Q = new float[d];
            Kv2 = new float[2 * d];
            Ff = new float[2 * d];
            RelOut = new float[2 * (2 * Vocab.NX - 1)];
            CopyQ = new float[Math.Max(1, c.CopyHeads) * Vocab.CopyDK];
            RopeCos = new float[c.HeadDim / 2];
            RopeSin = new float[c.HeadDim / 2];
            CopyCos = new float[Vocab.CopyDK / 2];
            CopySin = new float[Vocab.CopyDK / 2];
            attScale = 1f / MathF.Sqrt(c.HeadDim);
        }

        public void SetPool(WorkerPool pool)
        {
            Pool = pool != null && pool.Count > 1 ? pool : null;
            workerScores = new float[Pool?.Count ?? 1][];
            for (int i = 0; i < workerScores.Length; i++) workerScores[i] = new float[256];
        }

        bool Split(Matrix m) => Pool != null && m.Rows >= MinParallelRows && (long)m.Rows * m.Cols >= MinParallelSize;

        /// <summary>仕事 p の受け持つ行（4 行単位で分けるので、行ごとの計算はスレッドの数によらない）</summary>
        static (int, int) Part(int rows, int parts, int p)
        {
            int chunk = ((rows + parts - 1) / parts + 3) & ~3;
            int r0 = Math.Min(rows, p * chunk);
            return (r0, Math.Min(rows, r0 + chunk));
        }

        /// <summary>y = m x</summary>
        public void Gemv(Matrix m, float[] x, float[] y)
        {
            if (!Split(m))
            {
                m.Gemv(x, y);
                return;
            }
            int P = Pool.Count;
            Pool.Run(p =>
            {
                var (r0, r1) = Part(m.Rows, P, p);
                if (r0 < r1) m.Gemv(x, y, r0, r1);
            });
        }

        /// <summary>ya = a x と yb = b x を一緒に</summary>
        public void Gemv2(Matrix a, float[] ya, Matrix b, float[] yb, float[] x)
        {
            if (!Split(a) || !Split(b))
            {
                Gemv(a, x, ya);
                Gemv(b, x, yb);
                return;
            }
            int P = Pool.Count;
            Pool.Run(p =>
            {
                var (a0, a1) = Part(a.Rows, P, p);
                if (a0 < a1) a.Gemv(x, ya, a0, a1);
                var (b0, b1) = Part(b.Rows, P, p);
                if (b0 < b1) b.Gemv(x, yb, b0, b1);
            });
        }

        /// <summary>y = W x + b</summary>
        public void Forward(Linear l, float[] x, float[] y)
        {
            Gemv(l.W, x, y);
            if (l.Bias != null)
            {
                for (int i = 0; i < l.Bias.Length; i++) y[i] += l.Bias[i];
            }
        }

        /// <summary>q（H × hd）でキャッシュの全位置を見る注意。ヘッドごとに分けて並列に計算する</summary>
        public void AttendHeads(float[] q, KVCache cache, int H, int hd, float[] output)
        {
            int n = cache.Count;
            if (workerScores[0].Length < n)
            {
                for (int i = 0; i < workerScores.Length; i++) workerScores[i] = new float[Math.Max(n, workerScores[i].Length * 2)];
            }
            if (Pool == null || n < 32)
            {
                AttendRange(q, cache, 0, 1, H, hd, output, workerScores[0]);
                return;
            }
            int P = Pool.Count;
            Pool.Run(p => AttendRange(q, cache, p, P, H, hd, output, workerScores[p]));
        }

        unsafe void AttendRange(float[] q, KVCache cache, int h0, int hStep, int H, int hd, float[] output, float[] scores)
        {
            fixed (float* pq = q)
            fixed (float* pk = cache.K)
            fixed (float* pv = cache.V)
            fixed (float* pa = output)
            fixed (float* ps = scores)
            {
                for (int h = h0; h < H; h += hStep)
                {
                    long o = cache.HeadOffset(h);
                    Simd.Attend(pq + h * hd, pk + o, pv + o, cache.Count, hd, attScale, ps, pa + h * hd);
                }
            }
        }

        float[][] copyWeights = Array.Empty<float[]>();

        /// <summary>コピー注意のヘッドごとの重み（n + 1 個ずつ）の作業領域</summary>
        public float[][] CopyWeights(int H, int n)
        {
            if (copyWeights.Length < H || copyWeights[0].Length < n + 1)
            {
                int len = Math.Max(n + 1, copyWeights.Length > 0 ? copyWeights[0].Length * 2 : 256);
                copyWeights = new float[H][];
                for (int h = 0; h < H; h++) copyWeights[h] = new float[len];
            }
            return copyWeights;
        }

        /// <summary>work(h) を h = 0..H-1 について（ワーカーがあれば分けて）実行する</summary>
        public void ForHeads(int H, Action<int> work)
        {
            if (Pool == null)
            {
                for (int h = 0; h < H; h++) work(h);
                return;
            }
            int P = Pool.Count;
            Pool.Run(p =>
            {
                for (int h = p; h < H; h += P) work(h);
            });
        }

        /// <summary>コピー注意のヘッド h：a[0] = 生成、a[1 + j] = ノーツ j の重み（softmax）</summary>
        public unsafe void CopyHead(int h, CopyCache cache, int n, float[] a)
        {
            const int dk = Vocab.CopyDK;
            float sNull = (float)(Vocab.CopyNullBias + Math.Log(n + 1));
            fixed (float* pq = CopyQ)
            fixed (float* pk = cache.Keys.K)
            fixed (float* pa = a)
            {
                float mx = Simd.Scores(pq + h * dk, pk + cache.Keys.HeadOffset(h), n, dk, 1f / MathF.Sqrt(dk), pa + 1);
                pa[0] = sNull;
                mx = MathF.Max(mx, sNull);
                float sum = Simd.ExpSum(pa, n + 1, mx);
                float inv = 1f / sum;
                for (int j = 0; j <= n; j++) pa[j] *= inv;
            }
        }

        /// <summary>この位置の RoPE の角度を求めておく</summary>
        public void SetPosition(PlacementModel m, int pos)
        {
            m.HeadRope.Angles(pos, RopeCos, RopeSin);
            m.CopyRope.Angles(pos, CopyCos, CopySin);
        }
    }
}
