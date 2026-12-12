using PPDPlacement;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace UnitTests.Libraries
{
    /// <summary>
    /// 自動配置で、決めた後に単押しの並びを整える処理（NoteCorrection：まっすぐな並びを等間隔に、角度を一定の割合で変わるように）のテストです。
    /// </summary>
    public sealed class PPDPlacementCorrectionTests
    {
        /// <summary>
        /// 0.25 秒ごとの単押しです。
        /// </summary>
        static List<NoteOutput> Notes(params (double X, double Y)[] positions)
        {
            return [.. positions.Select((p, i) => new NoteOutput { Time = i * 0.25, X = p.X, Y = p.Y })];
        }

        /// <summary>
        /// 0.25 秒ごとの単押しです（角度は度で指定する）。
        /// </summary>
        static List<NoteOutput> AngleNotes(params double[] degrees)
        {
            return [.. degrees.Select((d, i) => new NoteOutput { Time = i * 0.25, X = 400, Y = 225, Angle = d * Math.PI / 180 })];
        }

        static bool[] All(int count)
        {
            return [.. Enumerable.Repeat(true, count)];
        }

        static (double, double)[] Positions(IEnumerable<NoteOutput> notes)
        {
            return [.. notes.Select(n => (Math.Round(n.X, 9), Math.Round(n.Y, 9)))];
        }

        static double[] Degrees(IEnumerable<NoteOutput> notes)
        {
            return [.. notes.Select(n => Math.Round(n.Angle * 180 / Math.PI, 9))];
        }

        [Fact]
        public void Spacing_EvensOutADiagonalRunAndKeepsItsEnds()
        {
            // (100, 100) から (340, 200) への並びを、10 px 刻みに丸めたもの
            var notes = Notes((100, 100), (160, 130), (220, 150), (280, 180), (340, 200));

            Assert.Equal(2, NoteCorrection.CorrectSpacing(notes, All(notes.Count)));

            Assert.Equal([(100, 100), (160, 125), (220, 150), (280, 175), (340, 200)], Positions(notes));
        }

        [Fact]
        public void Spacing_KeepsTheCornerBetweenTwoStraightRuns()
        {
            // 横の並びと縦の並び。角の (250, 100) はどちらの端にもなる
            var notes = Notes((100, 100), (150, 100), (200, 105), (250, 100), (250, 150), (255, 200), (250, 250));

            Assert.Equal(2, NoteCorrection.CorrectSpacing(notes, All(notes.Count)));

            Assert.Equal([(100, 100), (150, 100), (200, 100), (250, 100), (250, 150), (250, 200), (250, 250)], Positions(notes));
        }

        [Fact]
        public void Spacing_LeavesNotesFarFromTheLine()
        {
            // 線から 7.5 px より離れたノーツがあると、1 つの並びにしない
            var notes = Notes((100, 100), (150, 108), (200, 100));

            Assert.Equal(0, NoteCorrection.CorrectSpacing(notes, All(notes.Count)));

            Assert.Equal([(100, 100), (150, 108), (200, 100)], Positions(notes));
        }

        [Fact]
        public void Spacing_DoesNotMoveFixedNotes()
        {
            // 動かせるなら、全部を 1 つの並びにする
            (double, double)[] positions = [(100, 100), (150, 104), (200, 104), (250, 98), (300, 100)];
            var notes = Notes(positions);
            Assert.Equal(3, NoteCorrection.CorrectSpacing(notes, All(notes.Count)));
            Assert.Equal([(100, 100), (150, 100), (200, 100), (250, 100), (300, 100)], Positions(notes));

            // 動かせないノーツが線の上になければ、そこで並びを分ける
            notes = Notes(positions);
            bool[] movable = [true, true, false, true, true];
            Assert.Equal(2, NoteCorrection.CorrectSpacing(notes, movable));
            Assert.Equal([(100, 100), (150, 102), (200, 104), (250, 102), (300, 100)], Positions(notes));

            // 線の上にあれば、並びの中にあってよい
            notes = Notes((100, 100), (150, 104), (200, 100), (250, 96), (300, 100));
            Assert.Equal(2, NoteCorrection.CorrectSpacing(notes, movable));
            Assert.Equal([(100, 100), (150, 100), (200, 100), (250, 100), (300, 100)], Positions(notes));
        }

        [Fact]
        public void Spacing_LeavesARunWhenAMovedNoteWouldBeCovered()
        {
            var notes = Notes((100, 100), (160, 130), (220, 150), (280, 180), (340, 200));
            var asked = new List<(int, double, double)>();

            Assert.Equal(0, NoteCorrection.CorrectSpacing(notes, All(notes.Count), (i, x, y) =>
            {
                asked.Add((i, x, y));
                return i == 3;
            }));

            // 動かすノーツとその位置で確かめて、どれかがだめなら並び全体を動かさない
            Assert.Equal([(1, 160, 125), (3, 280, 175)], asked);
            Assert.Equal([(100, 100), (160, 130), (220, 150), (280, 180), (340, 200)], Positions(notes));
        }

        [Fact]
        public void Spacing_KeepsValuesAlreadyOnTheLine()
        {
            // タイミングがマイクロ秒ずれていても、線の上の値は書き換えない
            var notes = Notes((100, 100), (150, 104), (200, 100));
            notes[1].Time = 0.2500001;

            Assert.Equal(1, NoteCorrection.CorrectSpacing(notes, All(notes.Count)));

            Assert.Equal(150.0, notes[1].X);
            Assert.Equal(100.0, notes[1].Y);
        }

        [Fact]
        public void Runs_AreBrokenByChords()
        {
            // 0.75 秒と 2 秒は同時押し。単押しが 2 つしか続かないところは整えない
            double[] times = [0, 0.25, 0.5, 0.75, 0.75, 1, 1.25, 1.5, 1.75, 2, 2, 2.25, 2.5];
            var notes = times.Select(t => new NoteOutput { Time = t }).ToList();

            var runs = NoteCorrection.SingleRuns(notes);

            Assert.Equal([[0, 1, 2], [5, 6, 7, 8]], runs);
        }

        [Fact]
        public void Runs_DoNotSpanALongRest()
        {
            // 間隔の比が 4 より大きいところでは分ける
            double[] times = [0, 0.25, 0.5, 0.75, 2.75, 3, 3.25];

            var runs = NoteCorrection.BestRuns(times, (s, e) => 0.0, NoteCorrection.SpacingRunCost);

            Assert.Equal([(0, 3), (4, 6)], runs);
        }

        [Fact]
        public void Runs_HaveALimitedLength()
        {
            double[] times = [.. Enumerable.Range(0, 40).Select(i => i * 0.25)];

            var runs = NoteCorrection.BestRuns(times, (s, e) => 0.0, NoteCorrection.SpacingRunCost);

            // 2 つの並びで、端を共有して全体を覆う
            Assert.Equal(2, runs.Count);
            Assert.Equal((0, 39), (runs[0].S, runs[^1].E));
            Assert.Equal(runs[0].E, runs[1].S);
            Assert.All(runs, r => Assert.InRange(r.E - r.S, 2, NoteCorrection.MaxRunIntervals));
        }

        [Fact]
        public void Angles_ChangeAtAConstantRate()
        {
            // 5° 刻みに丸めた角度のふらつきを、最初と最後の間で一定の割合にする
            var notes = AngleNotes(0, 20, 45, 60, 80);

            Assert.Equal(1, NoteCorrection.CorrectAngles(notes, All(notes.Count)));

            Assert.Equal([0, 20, 40, 60, 80], Degrees(notes));
        }

        [Fact]
        public void Angles_TurnTheShortWayAcrossZero()
        {
            var notes = AngleNotes(340, 352, 5, 16, 28);

            Assert.Equal(1, NoteCorrection.CorrectAngles(notes, All(notes.Count)));

            // 364° ではなく 4°（0 以上 360° 未満）
            Assert.Equal([340, 352, 4, 16, 28], Degrees(notes));
            Assert.All(notes, n => Assert.InRange(n.Angle, 0, 2 * Math.PI - 1e-12));
        }

        [Fact]
        public void Angles_DoNotChangeFixedAngles()
        {
            var notes = AngleNotes(0, 20, 45, 60, 80);

            Assert.Equal(2, NoteCorrection.CorrectAngles(notes, [true, true, false, true, true]));

            // 動かせない 45° を端にして、2 つの並びにする
            Assert.Equal([0, 22.5, 45, 62.5, 80], Degrees(notes));
        }

        [Fact]
        public void Angles_LeaveTurnsFarFromTheLine()
        {
            var notes = AngleNotes(0, 90, 0, 90, 0);

            Assert.Equal(0, NoteCorrection.CorrectAngles(notes, All(notes.Count)));

            Assert.Equal([0, 90, 0, 90, 0], Degrees(notes));
        }
    }
}
