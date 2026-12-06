using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace PPDPlacement
{
    /// <summary>
    /// 生成時の補正（学習曲の譜面に率を合わせた対数確率のオフセットと、区間コピーなどの設定）。
    /// 教師強制での予測は学習曲の譜面に合っていても、1 つずつ生成すると率がずれる（同じボタンが続きすぎる、など）ので、
    /// 前のタイミングとの間隔（速い / 半拍 / 1 拍 / 遅い）ごとのオフセットを足して選ぶ。
    /// </summary>
    public sealed class Calibration
    {
        public static readonly double[] Edges = { 0.3, 0.6, 1.1 };   // 前のタイミングまでの拍
        public const int RevisitBack = 8;
        public static readonly int[] Band = { 8, 72, 8, 36 };          // x 8..72、y 8..36 のビン（画面の帯）
        static readonly string[] StyleOne = { "cx_same", "cy_same", "ca_same", "x_odd", "y_odd", "x_m4", "y_m4", "band_out", "band_edge" };
        static readonly string[] PosKeysX = { "x_same", "x_rev", "cx_same", "x_marg", "x_odd", "x_m4", "band_out", "band_edge" };
        static readonly string[] PosKeysY = { "y_same", "y_rev", "y_flat", "cy_same", "y_marg", "y_far", "y_odd", "y_m4", "band_out", "band_edge" };
        static readonly string[] AngleKeys = { "a_marg", "a_same", "ca_same", "a_seen" };
        static readonly string[] AlignKeys = { "align_cont", "align_start", "align_resume" };

        readonly Dictionary<string, double[]> arrays = new(StringComparer.Ordinal);
        readonly Dictionary<string, double?> scalars = new(StringComparer.Ordinal);
        readonly Dictionary<string, string> strings = new(StringComparer.Ordinal);
        readonly Dictionary<string, double> styleSd = new(StringComparer.Ordinal);
        readonly Dictionary<string, double[]> styleQ = new(StringComparer.Ordinal);

        /// <summary>何も入っていない（補正なしと同じ）</summary>
        public bool IsEmpty => arrays.Count == 0 && scalars.Count == 0 && strings.Count == 0 && styleSd.Count == 0 && styleQ.Count == 0;

        public static Calibration FromFile(string path) => FromJson(File.ReadAllText(path));

        public static Calibration FromJson(string json)
        {
            using var doc = JsonDocument.Parse(json);
            var c = new Calibration();
            foreach (var p in doc.RootElement.EnumerateObject())
            {
                var v = p.Value;
                switch (p.Name)
                {
                    case "style_sd":
                        foreach (var q in v.EnumerateObject()) c.styleSd[q.Name] = q.Value.GetDouble();
                        continue;
                    case "style_q":
                        foreach (var q in v.EnumerateObject()) c.styleQ[q.Name] = q.Value.EnumerateArray().Select(e => e.GetDouble()).ToArray();
                        continue;
                    case "align_mode":
                        // 変えた揃え方（first / phase / chord / resume）は移植していない
                        if (v.ValueKind == JsonValueKind.Object)
                        {
                            foreach (var q in v.EnumerateObject())
                            {
                                bool def = q.Name switch
                                {
                                    "first" => q.Value.ValueKind == JsonValueKind.Number && q.Value.GetInt32() == 0,
                                    "phase" => q.Value.ValueKind == JsonValueKind.True,
                                    "chord" or "resume" => q.Value.ValueKind == JsonValueKind.False,
                                    _ => true,
                                };
                                if (!def) throw new NotSupportedException($"calibration align_mode {q.Name} is not supported");
                            }
                        }
                        continue;
                }
                switch (v.ValueKind)
                {
                    case JsonValueKind.Array:
                        c.arrays[p.Name] = v.EnumerateArray().Select(e => e.GetDouble()).ToArray();
                        break;
                    case JsonValueKind.Number:
                        c.scalars[p.Name] = v.GetDouble();
                        break;
                    case JsonValueKind.True:
                    case JsonValueKind.False:
                        c.scalars[p.Name] = v.GetBoolean() ? 1.0 : 0.0;
                        break;
                    case JsonValueKind.Null:
                        c.scalars[p.Name] = null;
                        break;
                    case JsonValueKind.String:
                        c.strings[p.Name] = v.GetString();
                        break;
                }
            }
            return c;
        }

        Calibration Clone()
        {
            var c = new Calibration();
            foreach (var kv in arrays) c.arrays[kv.Key] = kv.Value;
            foreach (var kv in scalars) c.scalars[kv.Key] = kv.Value;
            foreach (var kv in strings) c.strings[kv.Key] = kv.Value;
            foreach (var kv in styleSd) c.styleSd[kv.Key] = kv.Value;
            foreach (var kv in styleQ) c.styleQ[kv.Key] = kv.Value;
            return c;
        }

        public bool Has(string key) => arrays.ContainsKey(key);

        public double[] Get(string key) => arrays.TryGetValue(key, out var v) ? v : null;

        /// <summary>key の i 番目のオフセット（float にしたもの）</summary>
        public float Off(string key, int i) => (float)arrays[key][i];

        public double GetScalar(string key, double def) => scalars.TryGetValue(key, out var v) ? v ?? 0.0 : def;

        public double? GetScalarOrNull(string key) => scalars.TryGetValue(key, out var v) ? v : null;

        public string GetString(string key) => strings.TryGetValue(key, out var v) ? v : null;

        /// <summary>
        /// 譜面ごとの癖：style_sd の統計ごとに、譜面ごとに 1 回引いた z ~ N(0, 1) で
        /// オフセットを sd * z だけずらす（style_q があれば、その分位点の表を Φ(z) で読む）。乱数は <see cref="PyRandom"/>（シード "style|{seed}"）。
        /// </summary>
        public Calibration Jitter(string seed)
        {
            if (styleSd.Count == 0) return this;
            var rng = new PyRandom("style|" + seed);
            var o = Clone();
            foreach (var stat in styleSd.Keys.OrderBy(k => k, StringComparer.Ordinal))
            {
                double sd = styleSd[stat];
                double z = rng.Gauss(0.0, 1.0);
                if (sd == 0) continue;
                var b = arrays.TryGetValue(stat, out var bv) && bv.Length > 0
                    ? bv
                    : new double[Array.IndexOf(StyleOne, stat) >= 0 ? 1 : Edges.Length + 1];
                if (styleQ.TryGetValue(stat, out var q))
                {
                    int n = q.Length;
                    double u = Math.Min(Math.Max(0.5 * (1.0 + PreciseMath.Erf(z / Math.Sqrt(2.0))) * n - 0.5, 0.0), n - 1.0);
                    double v;
                    if (n > 1)
                    {
                        int j = Math.Min((int)u, n - 2);
                        v = q[j] + (q[j + 1] - q[j]) * (u - j);
                    }
                    else
                    {
                        v = q[0];
                    }
                    var a = new double[b.Length];
                    Array.Fill(a, v);
                    o.arrays[stat] = a;
                }
                else
                {
                    o.arrays[stat] = b.Select(x => x + sd * z).ToArray();
                }
            }
            return o;
        }

        /// <summary>前のタイミングまでの拍 → 区分（0 速い、1 半拍、2 1 拍、3 遅い）</summary>
        public static int Bucket(double dbeats)
        {
            int i = 0;
            while (i < Edges.Length && Edges[i] < dbeats) i++;
            return i;
        }

        bool AnyOf(string[] keys)
        {
            foreach (var k in keys)
            {
                if (arrays.ContainsKey(k)) return true;
            }
            return false;
        }

        // ── 手順ごとのオフセット（lg を書き換える）──────────────────────────────

        /// <summary>グループの大きさ：2 以上に chord[bucket]</summary>
        public void Size(Span<float> lg, int? bucket)
        {
            if (bucket == null || !Has("chord")) return;
            float v = Off("chord", bucket.Value);
            for (int i = 1; i < lg.Length; i++) lg[i] += v;
        }

        /// <summary>種類：前のノーツのボタンに same_kind[bucket]（グループの最初のノーツだけ）、R と L に slide[bucket]</summary>
        public void Kind(Span<float> lg, int? bucket, int? prevKind)
        {
            if (bucket == null) return;
            if (prevKind.HasValue && prevKind.Value < Vocab.NKind && Has("same_kind")) lg[prevKind.Value] += Off("same_kind", bucket.Value);
            if (Has("slide"))
            {
                float v = Off("slide", bucket.Value);
                lg[Vocab.KindIndex(8)] += v;
                lg[Vocab.KindIndex(9)] += v;
            }
        }

        /// <summary>x（y）：前の動きをそのまま続けるビンに straight[bucket]</summary>
        public void Straight(Span<float> lg, int? bucket, int? target)
        {
            if (bucket == null || target == null || !Has("straight") || target.Value < 0 || target.Value >= lg.Length) return;
            lg[target.Value] += Off("straight", bucket.Value);
        }

        /// <summary>画面の格子（x_odd / y_odd、x_m4 / y_m4）と帯（band_out / band_edge）</summary>
        void ScreenTilt(Span<float> lg, bool isX)
        {
            string ax = isX ? "x" : "y";
            if (Has(ax + "_odd"))
            {
                float v = Off(ax + "_odd", 0);
                for (int i = 1; i < lg.Length; i += 2) lg[i] += v;
            }
            if (Has(ax + "_m4"))
            {
                float v = Off(ax + "_m4", 0);
                for (int i = 2; i < lg.Length; i += 4) lg[i] += v;
            }
            int lo = isX ? Band[0] : Band[2], hi = isX ? Band[1] : Band[3];
            if (Has("band_out"))
            {
                float v = Off("band_out", 0);
                for (int i = 0; i < Math.Min(lo, lg.Length); i++) lg[i] += v;
                for (int i = hi + 1; i < lg.Length; i++) lg[i] += v;
            }
            if (Has("band_edge"))
            {
                float v = Off("band_edge", 0);
                lg[lo] += v;
                lg[hi] += v;
            }
        }

        void AddAt(Span<float> lg, string key, IEnumerable<int> idx, int b = 0)
        {
            if (!Has(key)) return;
            float v = Off(key, b);
            foreach (int i in idx.Distinct().OrderBy(i => i)) lg[i] += v;
        }

        /// <summary>
        /// x の位置のオフセット。recent は 2..8 タイミング前のノーツの位置。
        /// </summary>
        public void PosX(Span<float> lg, int i, int? bucket, int prevX, int prevY, List<(int x, int y)> recent)
        {
            if (!AnyOf(PosKeysX)) return;
            if (Has("x_marg"))
            {
                var m = arrays["x_marg"];
                for (int b = 0; b < lg.Length; b++) lg[b] += (float)m[b];
            }
            ScreenTilt(lg, true);
            if (prevX >= Vocab.NX || prevY >= Vocab.NY) return;
            if (i == 0 && bucket != null)
            {
                AddAt(lg, "x_same", [prevX], bucket.Value);
                AddAt(lg, "x_rev", recent.Select(q => q.x).Where(x => x != prevX), bucket.Value);
            }
            else if (i > 0)
            {
                AddAt(lg, "cx_same", [prevX]);
            }
        }

        /// <summary>y の位置のオフセット（xb は決めた x、far は 8 タイミングより前のノーツの x → y）</summary>
        public void PosY(Span<float> lg, int i, int? bucket, int prevX, int prevY, int xb, List<(int x, int y)> recent,
            Dictionary<int, HashSet<int>> far)
        {
            if (!AnyOf(PosKeysY)) return;
            if (Has("y_marg"))
            {
                var m = arrays["y_marg"];
                for (int b = 0; b < lg.Length; b++) lg[b] += (float)m[b];
            }
            ScreenTilt(lg, false);
            if (prevX >= Vocab.NX || prevY >= Vocab.NY) return;
            if (i == 0 && bucket != null)
            {
                if (xb == prevX)
                {
                    AddAt(lg, "y_same", [prevY], bucket.Value);
                }
                else
                {
                    var revY = new HashSet<int>(recent.Where(q => q.x == xb).Select(q => q.y));
                    AddAt(lg, "y_rev", revY, bucket.Value);
                    var flat = new List<int>();
                    for (int y = 0; y < Vocab.NY; y++)
                    {
                        if (2 * Math.Abs(y - prevY) < Math.Abs(xb - prevX)) flat.Add(y);
                    }
                    AddAt(lg, "y_flat", flat, bucket.Value);
                    if (far != null && far.Count > 0 && Has("y_far") && far.TryGetValue(xb, out var fy))
                    {
                        AddAt(lg, "y_far", fy.Where(y => !revY.Contains(y)), bucket.Value);
                    }
                }
            }
            else if (i > 0 && xb != prevX)
            {
                AddAt(lg, "cy_same", [prevY]);
            }
        }

        /// <summary>角度：a_marg、前のノーツの角度に a_same / ca_same、それまでの角度に a_seen</summary>
        public void AngleTilt(Span<float> lg, int i, int? bucket, int prevAngle, HashSet<int> seen)
        {
            if (!AnyOf(AngleKeys)) return;
            if (Has("a_marg"))
            {
                var m = arrays["a_marg"];
                for (int b = 0; b < lg.Length; b++) lg[b] += (float)m[b];
            }
            int pa = prevAngle;
            if (pa >= 0 && pa < Vocab.NAngle)
            {
                if (i == 0 && bucket != null && Has("a_same")) lg[pa] += Off("a_same", bucket.Value);
                else if (i > 0 && Has("ca_same")) lg[pa] += Off("ca_same", 0);
            }
            if (i == 0 && bucket != null && seen != null && seen.Count > 0 && Has("a_seen"))
            {
                AddAt(lg, "a_seen", seen.Where(a => a != pa), bucket.Value);
            }
        }

        // ── 揃えた区間のコピー ─────────

        public bool UsesAligner => Has("align_copy") || Has("align_startp") || AnyOf(AlignKeys);

        /// <summary>揃えた区間の候補の位置に align_cont[一致の長さ] / align_start[揃えてからの長さ]（x、y は決めた x のもの）</summary>
        public void AlignBonus(Span<float> lg, AlignQuery alq, int i, bool isX, int xb = -1)
        {
            if (alq == null || !AnyOf(AlignKeys)) return;
            var cand = isX ? alq.X : alq.Y;
            var vals = new SortedSet<int>();
            double off;
            if (alq.C >= 1)
            {
                int b = alq.Best;
                if (!Has("align_cont") || !alq.Valid[b] || (!isX && alq.X[b] != xb)) return;
                vals.Add(cand[b]);
                off = Get("align_cont")[Phrase.RunBin(alq.C)];
            }
            else if (i == 0 && Has("align_start") && alq.AnyValid)
            {
                for (int t = 0; t < Phrase.NTf; t++)
                {
                    if (alq.Valid[t] && (isX || alq.X[t] == xb)) vals.Add(cand[t]);
                }
                off = Get("align_start")[AlignTracker.AgeBin(alq.Age)];
            }
            else
            {
                return;
            }
            if (off == 0.0) return;
            foreach (int v in vals)
            {
                if (v >= 0 && v < lg.Length) lg[v] += (float)off;
            }
        }

        /// <summary>
        /// フレーズのコピー。揃えた区間の一致が続いていれば確率 align_copy でその位置に置く、
        /// 揃えた区間の候補の中から始める（align_startp）、モデルのフレーズの一致を続ける（phrase_copy）。draw は [0, 1) の一様乱数。
        /// </summary>
        public CopyChoice ChooseCopy(int i, AlignQuery alq, PhraseQuery phq, Func<double> draw)
        {
            if (alq != null && alq.C >= 1)
            {
                var w = Get("align_copy");
                if (w != null)
                {
                    double p = w[Phrase.RunBin(alq.C)];
                    if (p > 0 && draw() < p)
                    {
                        int b = alq.Best;
                        return new CopyChoice { Xy = (alq.X[b], alq.Y[b]), Size = alq.SrcSize };
                    }
                }
                return null;
            }
            if (alq != null && i == 0 && Has("align_startp") && alq.AnyValid)
            {
                double p = Get("align_startp")[AlignTracker.AgeBin(alq.Age)];
                if (p > 0 && draw() < p)
                {
                    var cx = new List<int>();
                    var cy = new List<int>();
                    for (int t = 0; t < Phrase.NTf; t++)
                    {
                        if (!alq.Valid[t]) continue;
                        cx.Add(alq.X[t]);
                        cy.Add(alq.Y[t]);
                    }
                    return new CopyChoice { CandX = cx.ToArray(), CandY = cy.ToArray() };
                }
            }
            if (phq != null && Has("phrase_copy"))
            {
                int best = phq.Best(out int c);
                if (c >= 1)
                {
                    double p = Get("phrase_copy")[Phrase.RunBin(c)];
                    if (p > 0 && draw() < p)
                    {
                        return new CopyChoice { Xy = (phq.Cand[Vocab.StepX][best], phq.Cand[Vocab.StepY][best]) };
                    }
                }
            }
            return null;
        }
    }

    /// <summary>コピーで決めた位置（Xy）、候補（CandX / CandY）、タイミングの大きさ（Size）</summary>
    public sealed class CopyChoice
    {
        public (int x, int y)? Xy;
        public int[] CandX, CandY;
        public int? Size;
    }
}
