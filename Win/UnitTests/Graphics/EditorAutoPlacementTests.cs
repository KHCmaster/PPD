using PPDEditor;
using PPDEditor.Command.PPDSheet;
using PPDEditor.Models;
using PPDFramework;
using PPDPlacement;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace UnitTests.Graphics
{
    /// <summary>
    /// エディターの自動配置で、決めたノーツをレイヤーに置くところのテストです（元に戻す、選択範囲の置き換え、置き直すときの入力、文脈）。
    /// </summary>
    /// <remarks>
    /// マークは画像を持つので、本物のデバイスを使う（EditorMarkEnvironment）。モデルは使わず、決めたノーツは手で作る。
    /// </remarks>
    [Collection(GraphicsCollection.Name)]
    public sealed class EditorAutoPlacementTests(GraphicsDevice graphics) : IDisposable
    {
        static readonly AutoPlacementSettings settings = new(120, 20, 1, 1, true, false, false, true, true, true);

        readonly EditorMarkEnvironment environment = new(graphics);

        public void Dispose()
        {
            environment.Dispose();
        }

        static PPDSheet Sheet() => new() { GetVisibleRows = () => [.. Enumerable.Range(0, 10)], NextID = () => 1 };

        static void Select(PPDSheet sheet, float start, ButtonType firstRow, float end, ButtonType lastRow)
        {
            sheet.RecStart = new CustomPoint(start, (int)firstRow);
            sheet.RecEnd = new CustomPoint(end, (int)lastRow);
        }

        static NoteOutput Note(double time, ButtonType kind) => new() { Time = time, Kind = (int)kind, EndTime = time, X = 100, Y = 200 };

        // 同じ時間のマークの順は決まっていないので、時間とボタンの順にして比べる
        static Mark[] Sorted(IEnumerable<Mark> marks) => [.. marks.OrderBy(m => m.Time).ThenBy(m => m.Type)];

        /// <summary>
        /// 入力のタイミングに決めたノーツを、入力のマークと置き換えて置きます。
        /// </summary>
        static List<Mark> Replace(PPDSheet sheet, AutoPlacementInput input, params NoteOutput[] notes)
        {
            var request = AutoPlacement.CreateRequest(input.Timings, settings, []);
            return AutoPlacement.AddNotes(sheet, notes, request, input.Timings, input.Replaced);
        }

        [Fact]
        public void AddNotes_IsOneUndoStep()
        {
            var sheet = Sheet();
            (float, float?)[] timings = [(1.2345678f, null), (2, null), (2.5f, null)];
            var request = AutoPlacement.CreateRequest(timings, settings, []);
            NoteOutput[] notes =
            [
                // 生成した時間は小数 6 桁に丸めてある
                new() { Time = 1.234568, Kind = (int)ButtonType.Circle, X = 100, Y = 200, Angle = 0.5 },
                new() { Time = 1.234568, Kind = (int)ButtonType.Square, X = 300, Y = 200 },
                new() { Time = 2, Kind = (int)ButtonType.R, Hold = true, EndTime = 3, X = 50, Y = 60 },
                // 同じボタンのロングマークの間なので置けない
                new() { Time = 2.5, Kind = (int)ButtonType.R, X = 0, Y = 0 },
            ];

            var placed = AutoPlacement.AddNotes(sheet, notes, request, timings);

            var marks = sheet.GetSortedData();
            Assert.Equal(marks, placed);
            // 時間は元のマークの時間に戻す
            Assert.Equal([1.2345678f, 1.2345678f, 2f], marks.Select(m => m.Time));
            var circle = marks.Single(m => m.Type == ButtonType.Circle);
            Assert.Equal((100f, 200f, 0.5f), (circle.Position.X, circle.Position.Y, circle.Rotation));
            var hold = Assert.IsType<ExMark>(marks.Single(m => m.Type == ButtonType.R));
            Assert.Equal((3f, 50f, 60f), (hold.EndTime, hold.Position.X, hold.Position.Y));
            // 自動配置の印を付ける（印を保存できるように ID も付ける）
            Assert.All(marks, m => Assert.NotEqual(0u, m.ID));
            Assert.All(marks, m => Assert.Equal("v17", m[AutoPlacementFlag.Key]));

            // 1 回の「元に戻す」で全部消える
            Assert.True(sheet.CanUndo);
            Assert.False(sheet.Undo());
            Assert.Empty(sheet.GetSortedData());

            // 置けるノーツがないときは、元に戻す手順を増やさない
            Assert.Empty(AutoPlacement.AddNotes(sheet, [], request, timings));
            Assert.False(sheet.CanUndo);
        }

        [Fact]
        public void ReplacingTheSelection_KeepsTheOtherMarksAndIsOneUndoStep()
        {
            var sheet = Sheet();
            var square = sheet.AddMark(1, (int)ButtonType.Square, false);
            var cross = sheet.AddExMark(1.5f, 1.75f, (int)ButtonType.Cross, false);
            // 範囲の時間にある、選んでいない行のマークと、範囲の後のマーク
            var r = sheet.AddMark(1.5f, (int)ButtonType.R, false);
            var after = sheet.AddMark(3, (int)ButtonType.Square, false);
            var focused = sheet.AddMark(4, (int)ButtonType.Circle);
            Select(sheet, 0.9f, ButtonType.Square, 2, ButtonType.Circle);
            var area = sheet.GetAreaData();
            Assert.Equal([square, cross], area);

            var input = AutoPlacement.CreateInput(sheet, area);
            (float, float?)[] timings = [(1, null), (1.5f, 1.75f)];
            Assert.Equal(timings, input.Timings);
            Assert.Equal([square, cross], input.Replaced);
            // R は残したマークと重なるので置けない
            var placed = Replace(sheet, input, Note(1, ButtonType.Triangle), Note(1, ButtonType.Circle), Note(1.5, ButtonType.R), Note(1.5, ButtonType.Square));

            Assert.Equal(3, placed.Count);
            Assert.Equal(Sorted([.. placed, r, after, focused]), Sorted(sheet.GetSortedData()));
            // 選んでいたマークは、並びの番号が変わるので選ぶのをやめる。範囲はそのまま
            Assert.Equal([-1, -1], sheet.FocusedMark);
            Assert.True(sheet.HasAreaSelection);

            // 1 回の「元に戻す」で元に戻る
            sheet.Undo();
            Assert.Equal(Sorted([square, cross, r, after, focused]), Sorted(sheet.GetSortedData()));
        }

        [Fact]
        public void PlacingAgain_UsesTheTimingsOfTheOriginalMarks()
        {
            var sheet = Sheet();
            // 1 秒は □、2 秒は × と ○ の同時押し、3 秒は △ のロングマーク
            sheet.AddMark(1, (int)ButtonType.Square, false);
            sheet.AddMark(2, (int)ButtonType.Cross, false);
            sheet.AddMark(2, (int)ButtonType.Circle, false);
            sheet.AddExMark(3, 3.5f, (int)ButtonType.Triangle, false);
            var original = AutoPlacement.CreateInput(sheet, sheet.GetSortedData());
            (float, float?)[] timings = [(1, null), (2, null), (2, null), (3, 3.5f)];
            Assert.Equal(timings, original.Timings);
            // 1 秒は R との同時押しにして、3 秒はロングマークにしない
            var placed = Replace(sheet, original, Note(1, ButtonType.Square), Note(1, ButtonType.R), Note(2, ButtonType.Triangle), Note(2, ButtonType.Cross),
                Note(3, ButtonType.Circle));
            Assert.Equal(5, placed.Count);

            // 置いたマークがそのまま残っていれば、元のマークのタイミングを使い、そのタイミングに置いたマークを全部置き換える
            // （選んでいない行の R も）
            Select(sheet, 0.5f, ButtonType.Square, 3.5f, ButtonType.Triangle);
            var again = AutoPlacement.CreateInput(sheet, sheet.GetAreaData());
            Assert.Equal(timings, again.Timings);
            Assert.Equal(Sorted(placed), Sorted(again.Replaced));

            // 置き直したマークも、最初のマークのタイミングを受け継ぐ
            var placedAgain = Replace(sheet, again, Note(1, ButtonType.Circle), Note(2, ButtonType.Square), Note(2, ButtonType.Triangle), Note(3, ButtonType.Cross));
            Assert.Equal(4, placedAgain.Count);
            Assert.Equal(Sorted(placedAgain), Sorted(sheet.GetSortedData()));
            Assert.Equal(timings, AutoPlacement.CreateInput(sheet, sheet.GetSortedData()).Timings);

            // 元に戻しても、やり直しても（置いたマークがそのまま戻るので）同じ
            sheet.Undo();
            Assert.Equal(Sorted(placed), Sorted(sheet.GetSortedData()));
            Assert.Equal(timings, AutoPlacement.CreateInput(sheet, sheet.GetSortedData()).Timings);
            sheet.Redo();
            Assert.Equal(Sorted(placedAgain), Sorted(sheet.GetSortedData()));
            Assert.Equal(timings, AutoPlacement.CreateInput(sheet, sheet.GetSortedData()).Timings);

            // 置いたマークを消したり、マークを足したりしたタイミングは、今のマークを使う（ほかのタイミングは最初のまま）
            sheet.DeleteMarks([placedAgain.Single(m => m.Type == ButtonType.Square)]);
            sheet.AddMark(1, (int)ButtonType.L, false);
            var edited = AutoPlacement.CreateInput(sheet, sheet.GetSortedData());
            (float, float?)[] editedTimings = [(1, null), (1, null), (2, null), (3, 3.5f)];
            Assert.Equal(editedTimings, edited.Timings);
        }

        [Fact]
        public void SelectContext_TakesTheMarksAroundTheReplacedOnes()
        {
            var sheet = Sheet();
            var squares = Enumerable.Range(0, 100).Select(i => sheet.AddMark(i * 0.1f, (int)ButtonType.Square, false)).ToArray();
            var r = sheet.AddMark(squares[75].Time, (int)ButtonType.R, false);
            var input = AutoPlacement.CreateInput(sheet, squares[70..81]);

            var context = AutoPlacement.SelectContext(sheet.GetSortedData(), input);

            // 置き換えるマークの前と後の決まった数のタイミングと、置き換えるタイミングの間の置き換えないマーク（時間の順）
            var before = squares[(70 - AutoPlacement.ContextGroupsBefore)..70];
            var after = squares[81..(81 + AutoPlacement.ContextGroupsAfter)];
            Assert.Equal([.. before, r, .. after], context);

            // 前後にマークがなければ、間のものだけ
            Assert.Empty(AutoPlacement.SelectContext(squares[..5], AutoPlacement.CreateInput(sheet, squares[..5])));
            Assert.Empty(AutoPlacement.SelectContext(sheet.GetSortedData(), new AutoPlacementInput([], [])));
        }

        [Fact]
        public void ToContext_CopiesTheWholeMark()
        {
            var sheet = Sheet();
            var hold = AutoPlacement.ToContext(sheet.AddExMark(2, 2.5f, 300, 100, 1.25f, (int)ButtonType.L, 0, false));
            var normal = AutoPlacement.ToContext(sheet.AddMark(1, 10, 20, 0, (int)ButtonType.Circle, 0, false));

            Assert.True(hold.IsComplete);
            Assert.Equal(2.0, hold.Time);
            Assert.Equal((int)ButtonType.L, hold.Kind);
            Assert.True(hold.Hold);
            Assert.Equal(2.5, hold.EndTime);
            Assert.Equal((300.0, 100.0, 1.25), (hold.X.Value, hold.Y.Value, hold.Angle.Value));
            Assert.True(normal.IsComplete);
            Assert.False(normal.Hold);
            Assert.Null(normal.EndTime);
        }
    }
}
