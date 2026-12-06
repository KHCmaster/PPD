using PPDPlacement;
using System;
using System.Linq;
using Xunit;

namespace UnitTests.Libraries
{
    /// <summary>
    /// 自動配置の画面の規則（ScreenRules：長押しの長さと、ACFT の長いスライドの鎖をほかのノーツと重ねないこと）を、手で確かめた場合と比べるテストです。
    /// </summary>
    public sealed class PPDPlacementScreenRulesTests
    {
        const int NX = Vocab.NX, NY = Vocab.NY;
        static readonly double[] holdBeats = [0.0, .. Vocab.HoldBeats];

        static double MaxFit(ScreenRules rules, int kind, double t, double? tNext)
        {
            var ok = new bool[Vocab.NHold];
            rules.HoldFits(kind, t, tNext, ok);
            return holdBeats.Where((_, i) => ok[i]).Max();
        }

        static bool[] Free(ScreenRules rules, int kind, double t, bool hold, double end, out bool any)
        {
            var free = new bool[NX * NY];
            any = rules.FreeCells(kind, t, hold, end, free);
            return free;
        }

        [Fact]
        public void HoldLengths_EndBeforeTheNextOnset()
        {
            // 1 拍 = 0.5 秒
            var rules = new ScreenRules(120.0, null);
            // スライド：1 - 1/4 まで
            Assert.Equal(0.75, MaxFit(rules, 8, 10.0, 10.5));
            // ボタン：1 - 1/8 = 0.875 まで → 3/4 が最長のクラス
            Assert.Equal(0.75, MaxFit(rules, 0, 10.0, 10.5));
            Assert.Equal(1.0, MaxFit(rules, 0, 10.0, 10.0 + 0.5 * 1.125));
            // 次まで 1/4 拍のスライドは単押しだけ
            Assert.Equal(0.0, MaxFit(rules, 9, 10.0, 10.0 + 0.5 * 0.25));
            // 最後のノーツは画面の幅だけで決まる：4 拍 = 2 秒 = 48 個 = 729 px、5 拍 = 60 個 = 909 px
            Assert.Equal(4.0, MaxFit(rules, 8, 10.0, null));
        }

        [Fact]
        public void Chain_Geometry()
        {
            var rules = new ScreenRules(120.0, null);
            var (off, tau) = rules.Chain(8, 0.0, 1.0);
            Assert.Equal(24, off.Length);
            Assert.Equal(24, off[0]);
            Assert.Equal(24 + 15 * 23, off[^1]);
            Assert.Equal(1 / 24.0, tau[0], 9);
            Assert.Equal(1.0, tau[^1], 9);
            (off, _) = rules.Chain(9, 0.0, 1.0);
            Assert.Equal(-24, off[0]);
            Assert.Equal(-(24 + 15 * 23), off[^1]);
            var scaled = new ScreenRules(120.0, new SlideScale([(5.0, 0.5)]));
            Assert.Equal(24, scaled.Chain(8, 0.0, 1.0).Off.Length);
            Assert.Equal(12, scaled.Chain(8, 5.0, 6.0).Off.Length);
            var scale = new SlideScale([(7.0, 2.0), (5.0, 0.5)]);
            double[] times = [0.0, 5.0, 6.9, 7.0, 100.0];
            Assert.Equal([1.0, 0.5, 0.5, 2.0, 2.0], times.Select(scale.At));
            Assert.Equal(0.8, new SlideScale(0.8).At(3.0));
        }

        [Fact]
        public void Note_AvoidsADisplayedChain()
        {
            var rules = new ScreenRules(120.0, null);
            // R のスライド：鎖は x 124..469、t = 1/24..1 まで
            rules.Add(8, 0.0, true, 1.0, 100.0, 200.0);
            // 1.5 秒の単押しは -0.67 秒に現れる：鎖はすべて表示中
            var free = Free(rules, 0, 1.5, false, 1.5, out var any);
            Assert.True(any);
            for (int xb = 0; xb < NX; xb++)
            {
                for (int yb = 0; yb < NY; yb++)
                {
                    double x = xb * 10, y = yb * 10;
                    bool onChain = x >= 124 - 15 && x <= 469 + 15 && Math.Abs(y - 200) <= 30;
                    Assert.Equal(!onChain, free[xb * NY + yb]);
                }
            }
            // 0.83 秒に現れる：それより前に通過した鎖は消えている
            free = Free(rules, 0, 3.0, false, 3.0, out _);
            double lead = 260 / 120.0;
            int[] alive = [.. Enumerable.Range(0, 24).Where(k => (k + 1) / 24.0 >= 3.0 - lead).Select(k => 24 + 15 * k)];
            int blocked = 0;
            for (int xb = 0; xb < NX; xb++)
            {
                for (int yb = 0; yb < NY; yb++)
                {
                    if (free[xb * NY + yb])
                    {
                        continue;
                    }
                    blocked++;
                    Assert.InRange(xb * 10.0, alive.Min() - 15, alive.Max() + 15 + 100);
                }
            }
            Assert.True(blocked > 0);
            // 3.2 秒のノーツが現れる前に鎖はすべて消える
            rules.Prune(3.2);
            free = Free(rules, 0, 3.2, false, 3.2, out _);
            Assert.All(free, Assert.True);
        }

        [Fact]
        public void LongSlide_AvoidsDisplayedNotesAndStaysOnScreen()
        {
            var rules = new ScreenRules(120.0, null);
            // × が (300, 100)、t = 0 まで表示
            rules.Add(1, 0.0, false, 0.0, 300.0, 100.0);
            // 1 秒から 0.5 秒の R：鎖は 12 個、24..189 px
            var free = Free(rules, 8, 1.0, true, 1.5, out var any);
            Assert.True(any);
            double[] xs = [.. Enumerable.Range(0, NX).Select(i => i * 10.0)];
            // y = 100 の行で、鎖が画面に収まる位置のうち、置けないもの：鎖が 300 を覆う x = 96..291
            double[] headsX = [.. Enumerable.Range(0, NX).Where(xb => !free[xb * NY + 10] && xs[xb] + 189 <= 800).Select(xb => xs[xb])];
            Assert.Equal(100, headsX.Min());
            Assert.Equal(290, headsX.Max());
            for (int xb = 0; xb < NX; xb++)
            {
                // y = 0 は 100 px 離れている：画面の制限だけ
                Assert.Equal(xs[xb] + 189 <= 800, free[xb * NY + 0]);
                if (xs[xb] + 189 > 800)
                {
                    for (int yb = 0; yb < NY; yb++)
                    {
                        Assert.False(free[xb * NY + yb]);
                    }
                }
            }
            // L：鎖は左へ、x - 189 ≧ 0
            free = Free(rules, 9, 1.0, true, 1.5, out _);
            for (int xb = 0; xb < NX; xb++)
            {
                if (xs[xb] - 189 < 0)
                {
                    for (int yb = 0; yb < NY; yb++)
                    {
                        Assert.False(free[xb * NY + yb]);
                    }
                }
            }
            // × はこのスライドが現れる前に消えている
            free = Free(rules, 8, 3.0, true, 3.5, out _);
            for (int xb = 0; xb < NX; xb++)
            {
                if (xs[xb] + 189 <= 800)
                {
                    for (int yb = 0; yb < NY; yb++)
                    {
                        Assert.True(free[xb * NY + yb]);
                    }
                }
            }
        }

        [Fact]
        public void LongSlide_AvoidsALaterContextNote()
        {
            var rules = new ScreenRules(120.0, null);
            // 2 秒の □（-0.17 秒に現れる）
            rules.Add(0, 2.0, false, 2.0, 400.0, 300.0);
            // 0 秒から 1 秒の R：鎖の k 個目は (k + 1) / 24 まで
            var free = Free(rules, 8, 0.0, true, 1.0, out _);
            for (int xb = 0; xb < NX; xb++)
            {
                double rel = 400 - xb * 10.0;
                if (rel >= 9 && rel <= 24 + 15 * 23 + 15)
                {
                    Assert.False(free[xb * NY + 30]);
                }
            }
        }

        [Fact]
        public void ChainPieces_CoverNotesShownWithThem()
        {
            var rules = new ScreenRules(120.0, null);
            // 長いスライドだけが鎖を持つ。10 秒から 11 秒の R（100, 200）：鎖は x 124..469、7.83 秒に現れ、k 個目は 10 + (k + 1) / 24 秒まで
            NoteOutput[] notes =
            [
                new() { Time = 9, Kind = 0, Hold = true, EndTime = 9.5, X = 300, Y = 300 },
                new() { Time = 10, Kind = 8, Hold = true, EndTime = 11, X = 100, Y = 200 },
                new() { Time = 12, Kind = 9, X = 500, Y = 100 },
            ];
            var pieces = rules.ChainPieces(notes);
            Assert.Equal(24, pieces.Count);
            double lead = 2.0 * 130 / 120;
            Assert.Equal((10 - lead, 10 + 1 / 24.0, 124.0, 200.0), pieces[0]);
            Assert.Equal((10 - lead, 11.0, 469.0, 200.0), pieces[^1]);

            // 一緒に表示されるノーツ（10.5 秒の単押しは 8.33 秒から）は、鎖から横 15 px、縦 30 px 以内に描けない
            var note = new NoteOutput { Time = 10.5, Kind = 0 };
            Assert.True(rules.Covers(pieces, note, 150, 210));
            Assert.True(rules.Covers(pieces, note, 480, 200));
            Assert.False(rules.Covers(pieces, note, 150, 240));
            Assert.False(rules.Covers(pieces, note, 490, 200));
            // 鎖が消えてから現れるノーツ
            Assert.False(rules.Covers(pieces, new NoteOutput { Time = 13.5, Kind = 0 }, 150, 200));
            // 長押しは終わりまで表示される
            var hold = new NoteOutput { Time = 5, Kind = 1, Hold = true, EndTime = 8 };
            Assert.True(rules.Covers(pieces, hold, 150, 200));
            hold.Hold = false;
            Assert.False(rules.Covers(pieces, hold, 150, 200));
        }
    }
}
