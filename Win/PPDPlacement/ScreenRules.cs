using System;
using System.Collections.Generic;
using System.Linq;

namespace PPDPlacement
{
    /// <summary>
    /// ACFT のスライドの倍率（EventManager.GetSlideScale：その時刻までの最後の ChangeSlideScale の値。最初のものより前は 1）
    /// </summary>
    public sealed class SlideScale
    {
        readonly double[] times;
        readonly double[] values;
        readonly double constant;

        public static readonly SlideScale Default = new SlideScale(1.0);

        public SlideScale(double constant)
        {
            this.constant = constant;
        }

        /// <summary>(時刻, 倍率) のイベント。時刻の順（同じ時刻なら倍率の順）に並べ直す</summary>
        public SlideScale(IEnumerable<(double Time, double Scale)> events)
        {
            var sorted = events.OrderBy(e => e.Time).ThenBy(e => e.Scale).ToArray();
            times = sorted.Select(e => e.Time).ToArray();
            values = sorted.Select(e => e.Scale).ToArray();
        }

        public bool IsConstant => times == null;

        public double At(double t)
        {
            if (times == null) return constant;
            int i = Features.UpperBound(times, t) - 1;
            return i >= 0 ? values[i] : 1.0;
        }
    }

    /// <summary>
    /// 長押しと ACFT の長いスライド（R / L の長押し）を生成するときの規則。
    /// <list type="bullet">
    /// <item>長押しは次のタイミングより前に離す（スライドは 1/4 拍、ボタンは 1/8 拍以上前）</item>
    /// <item>スライドの鎖は画面からはみ出さない。鎖は int(24 × 秒 × 倍率) 個で、x + 24, x + 39, …（L は x - 24, …）、
    /// 頭と同じ y に並び、k 個目は t + (k + 1) / (24 × 倍率) に通過する</item>
    /// <item>表示中の鎖の上にはノーツを置かず、表示中のノーツの上に鎖を重ねない。ノーツは 260 / BPM 秒前から
    /// その時刻（長押しは終わり）まで、鎖はスライドが現れてから自分の時刻まで表示される</item>
    /// </list>
    /// </summary>
    public sealed class ScreenRules
    {
        public const double PiecesPerSec = 24;     // SlideExMark.ExFrameInvert：倍率 1 で 1 秒あたりの鎖の数
        public const double FirstPx = 24;          // ExMarkPosDiffStart：頭から最初の鎖まで
        public const double StepPx = 15;           // ExMarkPosDiff：鎖の間隔
        public const double AppearSecAt130 = 2.0;  // ノーツは 2 / (BPM / 130) 秒前に現れる（通常の表示）
        public const double SlideGapBeats = 1 / 4.0;
        public const double HoldGapBeats = 1 / 8.0;
        public const double NearDx = 15.0, NearDy = 30.0;

        struct Row
        {
            public double From, Until, X, Y;
            public bool Piece;
        }

        readonly double bpm;
        readonly double lead;
        readonly SlideScale scale;
        readonly List<Row> rows = [];
        static readonly double[] Beats = new[] { 0.0 }.Concat(Vocab.HoldBeats).ToArray();

        public ScreenRules(double bpm, SlideScale scale)
        {
            this.bpm = bpm;
            lead = AppearSecAt130 * 130.0 / bpm;
            this.scale = scale ?? SlideScale.Default;
        }

        public static bool IsSlide(int kindValue) => kindValue == 8 || kindValue == 9;

        public int Count => rows.Count;

        /// <summary>鎖の頭からの位置（px、符号つき）とそれぞれの時刻</summary>
        public (double[] Off, double[] Tau) Chain(int kindValue, double t, double end)
        {
            double s = scale.At(t);
            int n = s > 0 && end > t ? (int)(PiecesPerSec * (end - t) * s + 1e-3) : 0;
            var off = new double[n];
            var tau = new double[n];
            double sign = kindValue == 8 ? 1.0 : -1.0;
            for (int k = 0; k < n; k++)
            {
                off[k] = sign * (FirstPx + StepPx * k);
                tau[k] = t + (k + 1) / (PiecesPerSec * Math.Max(s, 1e-6));
            }
            return (off, tau);
        }

        /// <summary>ok（NHold 個）：次のタイミングまでに離せて、スライドなら鎖が画面に収まる長さのクラス</summary>
        public void HoldFits(int kindValue, double t, double? tNext, Span<bool> ok)
        {
            bool slide = IsSlide(kindValue);
            double room = tNext.HasValue ? (tNext.Value - t) * bpm / 60.0 - (slide ? SlideGapBeats : HoldGapBeats) : 0;
            double s = slide ? scale.At(t) : 0;
            for (int c = 0; c < Beats.Length; c++)
            {
                bool v = true;
                if (tNext.HasValue) v &= Beats[c] <= room + 1e-6;
                if (slide)
                {
                    double n = Math.Floor(PiecesPerSec * Beats[c] * 60.0 / bpm * s + 1e-3);
                    v &= FirstPx + StepPx * (n - 1) <= Vocab.ScreenW;
                }
                ok[c] = v;
            }
            ok[0] = true;
        }

        public void Add(int kindValue, double t, bool hold, double end, double x, double y)
        {
            rows.Add(new Row { From = t - lead, Until = hold ? end : t, X = x, Y = y });
            if (hold && IsSlide(kindValue))
            {
                var (off, tau) = Chain(kindValue, t, end);
                for (int k = 0; k < off.Length; k++)
                {
                    rows.Add(new Row { From = t - lead, Until = tau[k], X = x + off[k], Y = y, Piece = true });
                }
            }
        }

        /// <summary>notes のうちの長いスライドの鎖（表示の始まりと終わり、位置。<see cref="Add"/> と同じもの）</summary>
        public List<(double From, double Until, double X, double Y)> ChainPieces(IEnumerable<NoteOutput> notes)
        {
            var pieces = new List<(double From, double Until, double X, double Y)>();
            foreach (var n in notes)
            {
                if (!n.Hold || !IsSlide(n.Kind)) continue;
                var (off, tau) = Chain(n.Kind, n.Time, n.EndTime);
                for (int k = 0; k < off.Length; k++)
                {
                    pieces.Add((n.Time - lead, tau[k], n.X + off[k], n.Y));
                }
            }
            return pieces;
        }

        /// <summary>note を (x, y) に描くと、一緒に表示される鎖（<see cref="ChainPieces"/>）の上になるか</summary>
        public bool Covers(List<(double From, double Until, double X, double Y)> pieces, NoteOutput note, double x, double y)
        {
            double t0 = note.Time - lead, until = note.Hold ? note.EndTime : note.Time;
            foreach (var p in pieces)
            {
                if (p.Until >= t0 && p.From <= until && Math.Abs(x - p.X) <= NearDx && Math.Abs(y - p.Y) <= NearDy) return true;
            }
            return false;
        }

        /// <summary>t（以降）のノーツが現れる前に消えるものを忘れる</summary>
        public void Prune(double t)
        {
            double limit = t - lead;
            rows.RemoveAll(r => !(r.Until >= limit));
        }

        /// <summary>
        /// このノーツを置いてよい位置を free（NX × NY、x * NY + y）に書く。長いスライドの鎖が表示中のノーツに重ならない
        /// 位置がなければ、画面に収まる規則だけを残す。どこも置けないときは false を返す（規則なしで置く）。
        /// </summary>
        public bool FreeCells(int kindValue, double t, bool hold, double end, Span<bool> free)
        {
            const int NX = Vocab.NX, NY = Vocab.NY;
            double t0 = t - lead, until = hold ? end : t;
            Span<bool> blocked = stackalloc bool[NX * NY];
            blocked.Clear();
            // 頭と一緒に表示される鎖の近く
            foreach (var r in rows)
            {
                if (!(r.Until >= t0) || !r.Piece || !(r.From <= until)) continue;
                MarkNear(blocked, r.Y, x => Math.Abs(x - r.X) <= NearDx);
            }
            bool hasOnscreen = false;
            Span<bool> onscreen = stackalloc bool[NX];
            if (hold && IsSlide(kindValue))
            {
                var (off, tau) = Chain(kindValue, t, end);
                if (off.Length > 0)
                {
                    hasOnscreen = true;
                    double lastOff = off[off.Length - 1];
                    for (int xb = 0; xb < NX; xb++)
                    {
                        double last = xb * Vocab.XYStep + lastOff;
                        onscreen[xb] = last >= 0 && last <= Vocab.ScreenW;
                    }
                    double sign = Math.Sign(off[0]);
                    double hi = Math.Abs(lastOff) + NearDx;
                    foreach (var r in rows)
                    {
                        if (!(r.Until >= t0)) continue;
                        int k0 = Features.LowerBound(tau, r.From);       // そのノーツと一緒に表示される最初の鎖
                        if (k0 >= off.Length) continue;
                        double lo = FirstPx + StepPx * k0 - NearDx;
                        MarkNear(blocked, r.Y, x =>
                        {
                            double rel = sign * (r.X - x);
                            return rel >= lo && rel <= hi;
                        });
                    }
                }
            }
            bool any = false;
            for (int i = 0; i < NX * NY; i++)
            {
                free[i] = !blocked[i];
                any |= free[i];
            }
            if (hasOnscreen)
            {
                bool anyOn = false;
                for (int xb = 0; xb < NX && !anyOn; xb++)
                {
                    if (!onscreen[xb]) continue;
                    for (int yb = 0; yb < NY; yb++)
                    {
                        if (free[xb * NY + yb])
                        {
                            anyOn = true;
                            break;
                        }
                    }
                }
                any = false;
                for (int xb = 0; xb < NX; xb++)
                {
                    for (int yb = 0; yb < NY; yb++)
                    {
                        int i = xb * NY + yb;
                        free[i] = anyOn ? free[i] && onscreen[xb] : onscreen[xb];
                        any |= free[i];
                    }
                }
            }
            return any;
        }

        /// <summary>x が条件を満たし、y が oy から NearDy 以内のマスに印を付ける</summary>
        static void MarkNear(Span<bool> blocked, double oy, Func<double, bool> xNear)
        {
            const int NX = Vocab.NX, NY = Vocab.NY;
            for (int xb = 0; xb < NX; xb++)
            {
                if (!xNear(xb * Vocab.XYStep)) continue;
                for (int yb = 0; yb < NY; yb++)
                {
                    if (Math.Abs(yb * Vocab.XYStep - oy) <= NearDy) blocked[xb * NY + yb] = true;
                }
            }
        }
    }
}
