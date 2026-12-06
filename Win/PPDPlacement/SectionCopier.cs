using System;
using System.Collections.Generic;
using System.Linq;

namespace PPDPlacement
{
    /// <summary>
    /// 区間のコピー。譜面は、以前と同じリズムの区間が来ると、
    /// その区間を同じ形（動かすか鏡写し）で置き直すことが多い。リズムが 16 タイミング以上くり返す区間を探し、
    /// 区間ごとに確率 sec_copy でコピーする：位置とタイミングのノーツの数を元の区間から写し、ボタンと長押しはモデルが決め、
    /// 角度は確率 sec_ang で元の角度（鏡写し）にする。乱数は <see cref="PyRandom"/>（シード "sec|{seed}"）。
    /// </summary>
    public sealed class SectionCopier
    {
        static readonly string[] TfNames = { "id", "xm", "ym", "xy" };
        static readonly (int sx, int sy)[] TfVals = { (1, 1), (-1, 1), (1, -1), (-1, -1) };
        static readonly double[] TfShares = { 0.28, 0.23, 0.14, 0.35 };

        sealed class Section
        {
            public int G0, H0, F;
            public int Sx, Sy;
            public bool Abs;
            public (double[] ct, double[] cs)? Anchor;
            public (double x, double y) Shift;
            public (int dx, int dy)[] Dev;
            public bool[] Ang;
            public (int x, int y)? Margin;
            public bool? AbsOk;
        }

        readonly int nx = Vocab.NX, ny = Vocab.NY, na = Vocab.NAngle;
        readonly Dictionary<int, (int j, Section sec)> plan = [];
        readonly string fallback;
        readonly int grid;
        readonly double? shiftMax;
        readonly int[] band;
        int[] curAng;

        /// <summary>コピーする区間の数</summary>
        public int Copied => plan.Values.Select(e => e.sec).Distinct().Count();

        /// <summary>[(g, h, F)]: タイミング g..g+F-1 の間隔が h..h+F-1 と同じ（h は最初に現れた所、minBeats 拍・minLen タイミング以上前）</summary>
        public static List<(int g, int h, int F)> PlanSections(double[] ts, double bpm, double phase, int minLen = 16, double minBeats = 8.0)
        {
            int G = ts.Length;
            var o = new List<(int, int, int)>();
            if (G < minLen + 1) return o;
            var beat = new double[G];
            for (int i = 0; i < G; i++) beat[i] = (ts[i] - phase) * bpm / 60.0;
            var q = new long[G - 1];
            for (int i = 0; i < G - 1; i++) q[i] = (long)Math.Round((beat[i + 1] - beat[i]) * 48, MidpointRounding.ToEven);
            int nk = G - minLen + 1;
            var keys = new string[nk];
            var distinct = new bool[nk];
            for (int s = 0; s < nk; s++)
            {
                var sb = new System.Text.StringBuilder();
                bool two = false;
                for (int k = s; k < s + minLen - 1; k++)
                {
                    sb.Append(q[k]).Append(',');
                    if (q[k] != q[s]) two = true;
                }
                keys[s] = sb.ToString();
                distinct[s] = two;
            }
            var seen = new Dictionary<string, int>();
            int g = 0;
            while (g < nk)
            {
                var key = keys[g];
                if (seen.TryGetValue(key, out int h) && beat[g] - beat[h] >= minBeats - 1e-6 && g - h >= minLen && distinct[g])
                {
                    int F = minLen;
                    while (h + F < g && g + F < G && q[g + F - 1] == q[h + F - 1]) F++;
                    o.Add((g, h, F));
                    for (int s = g; s < Math.Min(g + F, nk); s++) seen.TryAdd(keys[s], s);
                    g += F;
                    continue;
                }
                seen.TryAdd(key, g);
                g++;
            }
            return o;
        }

        public SectionCopier(double[] gtimes, double bpm, double phase, Calibration calib, string seed)
        {
            fallback = calib.GetString("sec_fallback") ?? "abs";
            grid = (int)calib.GetScalar("sec_grid", 0.0);
            shiftMax = grid > 0 ? calib.GetScalarOrNull("sec_shift_max") : null;
            var sband = calib.Get("sec_band");
            band = grid > 0
                ? (sband != null && sband.Length > 0 ? sband.Select(v => (int)v).ToArray() : [8, 72, 8, 36])
                : [0, nx - 1, 0, ny - 1];
            double p = calib.GetScalar("sec_copy", 0.0);
            if (p <= 0) return;
            var rng = new PyRandom("sec|" + seed);
            double kappa = calib.GetScalar("sec_kappa", 0.0);
            if (kappa > 0 && p < 1) p = rng.BetaVariate(p * kappa, (1 - p) * kappa);
            var shares = calib.Get("sec_tf") is { Length: > 0 } st ? st : TfShares;
            double tot = 0;
            foreach (var v in shares) tot += v;
            double pAbs = calib.GetScalar("sec_abs", 0.3);
            double dev = calib.GetScalar("sec_dev", 0.0);
            double ang = calib.GetScalar("sec_ang", 0.0);
            double absRest = calib.GetScalar("sec_abs_rest", 0.0);
            int margin = grid > 0 ? (int)calib.GetScalar("sec_margin", 0.0) : 0;
            var beats = new double[gtimes.Length];
            for (int i = 0; i < gtimes.Length; i++) beats[i] = gtimes[i] * bpm / 60.0;
            var steps = new List<(int, int)>();
            if (grid <= 0)
            {
                for (int dx = -2; dx <= 2; dx++)
                    for (int dy = -2; dy <= 2; dy++)
                        if (dx != 0 || dy != 0) steps.Add((dx, dy));
            }
            else
            {
                foreach (int dx in new[] { -grid, 0, grid })
                    foreach (int dy in new[] { -grid, 0, grid })
                        if (dx != 0 || dy != 0) steps.Add((dx, dy));
            }
            foreach (var (g0, h0, F) in PlanSections(gtimes, bpm, phase, (int)calib.GetScalar("sec_min_len", 16),
                         calib.GetScalar("sec_min_beats", 8.0)))
            {
                double rCopy = rng.Random(), rTf = rng.Random(), rAbs = rng.Random();
                if (rCopy >= p) continue;
                double acc = 0;
                int tf = TfNames.Length - 1;
                for (int k = 0; k < TfNames.Length && k < shares.Length; k++)
                {
                    acc += shares[k] / tot;
                    if (rTf < acc)
                    {
                        tf = k;
                        break;
                    }
                }
                bool isAbs = rAbs < pAbs;
                if (isAbs && absRest > 0 && g0 > 0 && beats[g0] - beats[g0 - 1] < absRest - 1e-6) isAbs = false;
                var sec = new Section
                {
                    G0 = g0,
                    H0 = h0,
                    F = F,
                    Sx = TfVals[tf].sx,
                    Sy = TfVals[tf].sy,
                    Abs = isAbs,
                    Dev = new (int, int)[F],
                    Ang = new bool[F],
                };
                if (dev > 0)
                {
                    for (int j = 0; j < F; j++)
                    {
                        sec.Dev[j] = j > 0 && rng.Random() < dev ? steps[rng.RandRange(steps.Count)] : (0, 0);
                    }
                }
                if (ang > 0)
                {
                    for (int j = 0; j < F; j++) sec.Ang[j] = rng.Random() < ang;
                }
                if (margin > 0)
                {
                    int mx = rng.RandInt(0, margin);
                    int my = rng.RandInt(0, margin);
                    sec.Margin = (mx, my);
                }
                if (shiftMax.HasValue)
                {
                    sec.AbsOk = absRest <= 0 || g0 == 0 || beats[g0] - beats[g0 - 1] >= absRest - 1e-6;
                }
                for (int j = 0; j < F; j++) plan[g0 + j] = (j, sec);
            }
        }

        (int x, int y) AbsPos(int x, int y, int sx, int sy)
        {
            if (grid > 0)
            {
                int bx = band[0] + band[1], by = band[2] + band[3];
                return (sx == -1 ? bx - x : x, sy == -1 ? by - y : y);
            }
            return (sx == -1 ? nx - 1 - x : x, sy == -1 ? ny - 1 - y : y);
        }

        double? GridShift(int lo, int hi, int a, int b)
        {
            if (hi - lo > b - a) return null;
            int g = grid;
            if (lo < a) return CeilDiv(a - lo, g) * g;
            if (hi > b) return -CeilDiv(hi - b, g) * g;
            return 0.0;
        }

        static int CeilDiv(int a, int b) => -FloorDiv(-a, b);

        static int FloorDiv(int a, int b) => (int)Math.Floor(a / (double)b);

        double Inward(double sh, int lo, int hi, int a, int b, int k)
        {
            if (sh == 0 || k <= 0) return sh;
            int step = sh > 0 ? grid : -grid;
            for (int i = 0; i < k; i++)
            {
                if (lo + sh + step < a || hi + sh + step > b) break;
                sh += step;
            }
            return sh;
        }

        (int, int) Clamp(int x, int y) => (Math.Min(Math.Max(x, 0), nx - 1), Math.Min(Math.Max(y, 0), ny - 1));

        static double[] Mean(List<(int x, int y)> pts)
        {
            double sx = 0, sy = 0;
            foreach (var (x, y) in pts)
            {
                sx += x;
                sy += y;
            }
            return [sx / pts.Count, sy / pts.Count];
        }

        /// <summary>
        /// タイミング g の最初のノーツの前に呼ぶ。コピーするタイミングなら、そのノーツの位置のビン（並べたもの。数がタイミングの大きさ）、
        /// そうでなければ null。onsetHist / onsetAng は、それまでのタイミングのノーツの位置と角度のビン。
        /// </summary>
        public List<(int x, int y)> Positions(int g, List<List<(int x, int y)>> onsetHist, List<List<int>> onsetAng)
        {
            curAng = null;
            if (!plan.TryGetValue(g, out var e)) return null;
            var (j, sec) = e;
            int sx = sec.Sx, sy = sec.Sy;
            var src = onsetHist[sec.H0 + j];
            if (src.Count == 0) return null;
            if (!sec.Abs)
            {
                if (j == 0) return null;                 // 動かすコピーは、最初のタイミングをモデルが置いた所から始める
                if (sec.Anchor == null && grid > 0)
                {
                    var ct = Mean(onsetHist[sec.G0]);
                    var cs = Mean(onsetHist[sec.H0]);
                    int g2 = grid;
                    int base0 = g2 * (int)Math.Round((ct[0] - sx * cs[0]) / g2, MidpointRounding.ToEven);
                    int base1 = g2 * (int)Math.Round((ct[1] - sy * cs[1]) / g2, MidpointRounding.ToEven);
                    sec.Anchor = (new[] { base0 + sx * cs[0], base1 + sy * cs[1] }, cs);
                    int loX = int.MaxValue, hiX = int.MinValue, loY = int.MaxValue, hiY = int.MinValue;
                    for (int k = 1; k < sec.F; k++)
                    {
                        foreach (var (x, y) in onsetHist[sec.H0 + k])
                        {
                            int qx = base0 + sx * x, qy = base1 + sy * y;
                            loX = Math.Min(loX, qx);
                            hiX = Math.Max(hiX, qx);
                            loY = Math.Min(loY, qy);
                            hiY = Math.Max(hiY, qy);
                        }
                    }
                    var shx = GridShift(loX, hiX, band[0], band[1]);
                    var shy = GridShift(loY, hiY, band[2], band[3]);
                    if (shx == null || shy == null || ((shx.Value != 0 || shy.Value != 0) && fallback != "shift"))
                    {
                        sec.Abs = true;                  // 帯に収まらない：動かさないコピーにする
                    }
                    else
                    {
                        double vx = shx.Value, vy = shy.Value;
                        if (sec.Margin.HasValue)
                        {
                            vx = Inward(vx, loX, hiX, band[0], band[1], sec.Margin.Value.x);
                            vy = Inward(vy, loY, hiY, band[2], band[3], sec.Margin.Value.y);
                        }
                        if (sec.AbsOk == true && Math.Abs(vx) + Math.Abs(vy) > shiftMax.Value) sec.Abs = true;
                        sec.Shift = (vx, vy);
                    }
                }
                if (sec.Anchor == null)
                {
                    var ct = Mean(onsetHist[sec.G0]);
                    var cs = Mean(onsetHist[sec.H0]);
                    sec.Anchor = (ct, cs);
                    double loX = double.MaxValue, hiX = double.MinValue, loY = double.MaxValue, hiY = double.MinValue;
                    for (int k = 1; k < sec.F; k++)
                    {
                        foreach (var (x, y) in onsetHist[sec.H0 + k])
                        {
                            double qx = ct[0] + sx * (x - cs[0]), qy = ct[1] + sy * (y - cs[1]);
                            loX = Math.Min(loX, qx);
                            hiX = Math.Max(hiX, qx);
                            loY = Math.Min(loY, qy);
                            hiY = Math.Max(hiY, qy);
                        }
                    }
                    if (loX < -0.5 || hiX > nx - 0.5 || loY < -0.5 || hiY > ny - 0.5)
                    {
                        if (fallback == "shift")
                        {
                            double shx = loX < 0 ? -loX : (hiX > nx - 1 ? (nx - 1) - hiX : 0.0);
                            double shy = loY < 0 ? -loY : (hiY > ny - 1 ? (ny - 1) - hiY : 0.0);
                            sec.Shift = (shx, shy);
                        }
                        else
                        {
                            sec.Abs = true;
                        }
                    }
                }
            }
            var pts = new List<(int x, int y, int k)>();
            if (sec.Abs)
            {
                for (int k = 0; k < src.Count; k++)
                {
                    var (x, y) = AbsPos(src[k].x, src[k].y, sx, sy);
                    pts.Add((x, y, k));
                }
            }
            else
            {
                var (ct, cs) = sec.Anchor.Value;
                var (shx, shy) = sec.Shift;
                for (int k = 0; k < src.Count; k++)
                {
                    int x = (int)Math.Round(ct[0] + sx * (src[k].x - cs[0]) + shx, MidpointRounding.ToEven);
                    int y = (int)Math.Round(ct[1] + sy * (src[k].y - cs[1]) + shy, MidpointRounding.ToEven);
                    var (cx, cy) = Clamp(x, y);
                    pts.Add((cx, cy, k));
                }
            }
            var (dx, dy) = sec.Dev[j];
            if ((dx != 0 || dy != 0) && grid > 0)
            {
                for (int n = 0; n < pts.Count; n++)
                {
                    var (x, y, k) = pts[n];
                    if (band[0] <= x + dx && x + dx <= band[1] && band[2] <= y + dy && y + dy <= band[3]) pts[n] = (x + dx, y + dy, k);
                }
            }
            else if (dx != 0 || dy != 0)
            {
                for (int n = 0; n < pts.Count; n++)
                {
                    var (x, y, k) = pts[n];
                    var (cx, cy) = Clamp(x + dx, y + dy);
                    pts[n] = (cx, cy, k);
                }
            }
            pts.Sort();
            if (sec.Ang[j] && onsetAng != null && onsetAng.Count > sec.H0 + j)
            {
                var srcA = onsetAng[sec.H0 + j];
                if (srcA.Count == src.Count)
                {
                    curAng = new int[pts.Count];
                    for (int n = 0; n < pts.Count; n++) curAng[n] = TfAngleBin(srcA[pts[n].k], sx, sy, na);
                }
            }
            return pts.Select(p => (p.x, p.y)).ToList();
        }

        /// <summary>最後の Positions のタイミングの i 番目のノーツの角度のビン（元の角度を鏡写ししたもの）。null ならモデルが決める</summary>
        public int? Angle(int i) => curAng != null && i < curAng.Length ? curAng[i] : null;

        public static int TfAngleBin(int b, int sx, int sy, int n = 72)
        {
            if (sx == -1) b = Phrase.Mod(n / 2 - b, n);
            if (sy == -1) b = Phrase.Mod(-b, n);
            return b;
        }
    }
}
