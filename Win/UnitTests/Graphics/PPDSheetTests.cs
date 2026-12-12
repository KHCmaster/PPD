using PPDEditor;
using PPDEditor.Command.PPDSheet;
using PPDFramework;
using PPDFramework.PPDStructure.EVDData;
using PPDFramework.PPDStructure.PPDData;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Xunit;

namespace UnitTests.Graphics
{
    /// <summary>
    /// エディターの譜面（PPDSheet）のマークの編集と、元に戻す・やり直しのテストです。
    /// </summary>
    /// <remarks>
    /// マークは画像を持つので、本物のデバイスを使う（EditorMarkEnvironment）。
    /// 時間軸の行と ID は、ウィンドウの代わりに PPDSheet の差し替え口から渡す。
    /// </remarks>
    [Collection(GraphicsCollection.Name)]
    public sealed class PPDSheetTests(GraphicsDevice graphics) : IDisposable
    {
        readonly EditorMarkEnvironment environment = new(graphics);
        readonly GraphicsDevice graphics = graphics;
        uint lastID = 100;

        public void Dispose()
        {
            environment.Dispose();
        }

        PPDSheet Sheet() => new() { GetVisibleRows = () => [.. Enumerable.Range(0, 10)], NextID = () => ++lastID };

        static float[] Times(PPDSheet sheet, ButtonType type) => [.. sheet.Data[(int)type].Keys];

        static void Select(PPDSheet sheet, float start, ButtonType firstRow, float end, ButtonType lastRow)
        {
            sheet.RecStart = new CustomPoint(start, (int)firstRow);
            sheet.RecEnd = new CustomPoint(end, (int)lastRow);
        }

        [Fact]
        public void AddMarks_UndoAndRedo()
        {
            var sheet = Sheet();
            var changed = 0;
            sheet.CommandChanged += (s, e) => changed++;

            var mark = sheet.AddMark(1, 900, -5, 7, (int)ButtonType.Circle, 0, [new("key", "value")]);
            // 位置は画面の中、角度は 0～2π に収める
            Assert.Equal(new Vector2(800, 0), mark.Position);
            Assert.Equal(7 - MathF.PI * 2, mark.Rotation, 4);
            Assert.Equal("value", mark["key"]);
            Assert.Same(mark, sheet.SelectedMark);
            Assert.Equal([(int)ButtonType.Circle, 0], sheet.FocusedMark);
            var hold = sheet.AddExMark(2, 3, (int)ButtonType.Circle, selectMark: false);
            Assert.IsType<ExMark>(hold);
            Assert.Same(mark, sheet.SelectedMark);

            // 同じ時間、長押しの間、範囲の外のボタンには足せない
            Assert.Null(sheet.AddMark(1, (int)ButtonType.Circle));
            Assert.Null(sheet.AddMark(2.5f, (int)ButtonType.Circle));
            Assert.Null(sheet.AddExMark(3, 4, (int)ButtonType.Circle));
            Assert.Null(sheet.AddMark(1, 10));
            Assert.Null(sheet.AddExMark(1, 2, -1));
            Assert.NotNull(sheet.AddMark(1, (int)ButtonType.Cross, selectMark: false));
            Assert.Equal(3, changed);

            var marks = sheet.GetSortedDataAsMarkData();
            Assert.Equal([1f, 1f, 2f], marks.Select(m => m.Time));
            var exData = Assert.IsType<ExMarkData>(marks[2]);
            Assert.Equal(3f, exData.EndTime);
            Assert.Equal(3, sheet.GetSortedData().Length);

            Assert.True(sheet.CanUndo);
            Assert.True(sheet.Undo());
            Assert.Empty(sheet.Data[(int)ButtonType.Cross]);
            Assert.True(sheet.Undo());
            Assert.False(sheet.Undo());
            Assert.False(sheet.CanUndo);
            Assert.False(sheet.Undo());
            Assert.Empty(sheet.GetSortedData());
            Assert.True(sheet.CanRedo);
            Assert.True(sheet.Redo());
            Assert.True(sheet.Redo());
            Assert.False(sheet.Redo());
            Assert.False(sheet.Redo());
            Assert.Equal(3, sheet.GetSortedData().Length);

            sheet.ClearHistory();
            Assert.False(sheet.CanUndo || sheet.CanRedo);
        }

        [Fact]
        public void DisplaySettings_RaiseChanged()
        {
            var sheet = Sheet();
            var changed = 0;
            sheet.DisplayDataChanged += (s, e) => changed++;

            sheet.BPM = 150;
            sheet.BPMStart = 0.5f;
            sheet.DisplayWidth = 300;
            sheet.DisplayMode = DisplayLineMode.Eigth;
            sheet.BeatType = DisplayBeatType.Third;
            sheet.DisplayName = "レイヤー";

            Assert.Equal(5, changed);
            Assert.Equal((150f, 0.5f, 300, DisplayLineMode.Eigth, DisplayBeatType.Third, "レイヤー"),
                (sheet.BPM, sheet.BPMStart, sheet.DisplayWidth, sheet.DisplayMode, sheet.BeatType, sheet.DisplayName));
        }

        [Fact]
        public void SelectAndShiftSelection()
        {
            var sheet = Sheet();
            var square = sheet.AddMark(1, (int)ButtonType.Square, false);
            var cross = sheet.AddMark(1, (int)ButtonType.Cross, false);
            var circle = sheet.AddMark(2, (int)ButtonType.Circle, false);
            var hold = sheet.AddExMark(3, 5, (int)ButtonType.Circle, false);
            sheet.RecStart = new CustomPoint(1, 0);

            // 少しずれた時間でも選べる。長押しは間のどこでも選べる
            Assert.True(sheet.SelectMark(2.05f, (int)ButtonType.Circle, 0.1f));
            Assert.Same(circle, sheet.SelectedMark);
            Assert.Equal(-1, sheet.RecStart.X);
            Assert.True(sheet.SelectMark(4.5f, (int)ButtonType.Circle, 0.1f));
            Assert.Same(hold, sheet.SelectedMark);
            Assert.False(sheet.SelectMark(2.5f, (int)ButtonType.Circle, 0.1f));

            // 同じ行で前後へ
            Assert.False(sheet.ShiftSelectedMark(1));
            Assert.True(sheet.ShiftSelectedMark(-1));
            Assert.Same(circle, sheet.SelectedMark);
            Assert.False(sheet.ShiftSelectedMark(-1));
            Assert.False(sheet.ShiftSelectedMark(0));

            // すべての行で、ボタンの順に前後へ
            ButtonType[] order = [.. Enum.GetValues<ButtonType>()];
            sheet.SelectMark(1, (int)ButtonType.Square, 0);
            Assert.True(sheet.ShiftSelectedMarkInAll(1, order));
            Assert.Same(cross, sheet.SelectedMark);
            Assert.True(sheet.ShiftSelectedMarkInAll(1, order));
            Assert.Same(circle, sheet.SelectedMark);
            Assert.True(sheet.ShiftSelectedMarkInAll(-1, order));
            Assert.Same(cross, sheet.SelectedMark);
            Assert.True(sheet.ShiftSelectedMarkInAll(-1, order));
            Assert.Same(square, sheet.SelectedMark);
            Assert.False(sheet.ShiftSelectedMarkInAll(-1, order));

            sheet.FocusedMark = [-1, -1];
            Assert.Null(sheet.SelectedMark);
            Assert.False(sheet.ShiftSelectedMark(1));
            Assert.False(sheet.ShiftSelectedMarkInAll(1, order));
            Assert.False(sheet.GetSortedData(false, false, out _));
            Assert.False(sheet.DeleteSelectedMark());
        }

        [Fact]
        public void ShiftSelectedMarkInAll_ReachesMarkAtTimeZero()
        {
            var sheet = Sheet();
            var first = sheet.AddMark(0, (int)ButtonType.Circle, false);
            var last = sheet.AddMark(1, (int)ButtonType.Circle);
            ButtonType[] order = [.. Enum.GetValues<ButtonType>()];

            Assert.True(sheet.ShiftSelectedMarkInAll(-1, order));
            Assert.Same(first, sheet.SelectedMark);
            Assert.True(sheet.ShiftSelectedMarkInAll(1, order));
            Assert.Same(last, sheet.SelectedMark);
        }

        [Fact]
        public void EditSelectedMark()
        {
            var sheet = Sheet();
            var first = sheet.AddMark(1, 100, 100, 0.5f, (int)ButtonType.Circle, 0, false);
            var mark = sheet.AddMark(2, (int)ButtonType.Circle);

            // 前のマークの角度と位置を写す（続けて写すと 1 回で戻る）
            Assert.True(sheet.CopyPreviousMarkAngle());
            Assert.True(sheet.CopyPreviousMarkAngle());
            Assert.Equal(0.5f, mark.Rotation);
            Assert.True(sheet.CopyPreviousMarkPosition());
            Assert.True(sheet.CopyPreviousMarkPosition());
            Assert.Equal(new Vector2(100, 100), mark.Position);
            sheet.Undo();
            Assert.Equal(new Vector2(400, 225), mark.Position);
            sheet.Undo();
            Assert.Equal(0, mark.Rotation);
            sheet.FocusedMark = [(int)ButtonType.Circle, 0];
            Assert.False(sheet.CopyPreviousMarkAngle());
            Assert.False(sheet.CopyPreviousMarkPosition());
            sheet.FocusedMark = [(int)ButtonType.Circle, 1];

            Assert.True(sheet.RotateMark(mark, -1));
            Assert.Equal(MathF.PI * 2 - 1, mark.Rotation, 4);
            Assert.False(sheet.RotateMark(null, 1));
            Assert.True(sheet.MoveMark(mark, new Vector2(-10, 1000)));
            Assert.Equal(new Vector2(0, 450), mark.Position);
            Assert.False(sheet.MoveMark(null, Vector2.Zero));

            // 時間を変える、写す
            Assert.True(sheet.MoveMarkInSame(3));
            Assert.Equal([1f, 3f], Times(sheet, ButtonType.Circle));
            Assert.False(sheet.MoveMarkInSame(1));
            Assert.True(sheet.CopyMarkInSame(4));
            Assert.Equal([1f, 3f, 4f], Times(sheet, ButtonType.Circle));
            Assert.False(sheet.CopyMarkInSame(4));
            Assert.Equal(mark.Position, sheet.Data[(int)ButtonType.Circle][4].Position);

            // 別のボタンに写す、変える
            sheet.FocusedMark = [(int)ButtonType.Circle, 0];
            Assert.True(sheet.CopyMark((int)ButtonType.Square));
            Assert.Equal([(int)ButtonType.Square, 0], sheet.FocusedMark);
            Assert.False(sheet.CopyMark((int)ButtonType.Square));
            Assert.NotSame(first, sheet.SelectedMark);
            Assert.Equal(first.Rotation, sheet.SelectedMark.Rotation);
            Assert.True(sheet.ChangeMarkType((int)ButtonType.Triangle));
            Assert.Equal(ButtonType.Triangle, sheet.SelectedMark.Type);
            Assert.Empty(sheet.Data[(int)ButtonType.Square]);
            Assert.False(sheet.ChangeMarkType(first, (int)ButtonType.Triangle));
            // 範囲の外は端のボタンにする
            Assert.True(sheet.ChangeMarkType(first, 99));
            Assert.Equal(ButtonType.L, first.Type);
            Assert.False(sheet.ChangeMarkType(null, 0));

            sheet.Undo();
            Assert.Equal(ButtonType.Circle, first.Type);
            Assert.Same(first, sheet.Data[(int)ButtonType.Circle][1]);
        }

        [Fact]
        public void HoldMarks_CopyFuseAndSplit()
        {
            var sheet = Sheet();
            var hold = sheet.AddExMark(1, 2, 0, 0, 0, (int)ButtonType.Circle, 7);
            hold["p"] = "1";

            Assert.True(sheet.CopyMarkInSame(5));
            var copy = Assert.IsType<ExMark>(sheet.Data[(int)ButtonType.Circle][5]);
            Assert.Equal((6f, "1", 101u), (copy.EndTime, copy["p"], copy.ID));
            // 長押しの間には写せない
            Assert.True(sheet.CopyMarkInSame(1.5f));
            Assert.Equal(2, sheet.Data[(int)ButtonType.Circle].Count);
            Assert.True(sheet.CopyMark((int)ButtonType.Cross));
            Assert.IsType<ExMark>(sheet.SelectedMark);

            // 長押しを 2 つのマークに分ける（後ろは ID なし）
            Assert.True(sheet.DeFusionExMark());
            var split = sheet.Data[(int)ButtonType.Cross];
            Assert.Equal([1f, 2f], split.Keys);
            Assert.All(split.Values, m => Assert.IsNotType<ExMark>(m));
            Assert.Equal((102u, 0u), (split.Values[0].ID, split.Values[1].ID));
            Assert.Equal("1", split.Values[0]["p"]);
            sheet.FocusedMark = [(int)ButtonType.Cross, 0];
            Assert.False(sheet.DeFusionExMark());

            // 範囲で選んだ同じボタンの 2 つのマークを、長押しにまとめる
            Select(sheet, 0, ButtonType.Cross, 3, ButtonType.Cross);
            Assert.True(sheet.FusionMarks());
            var fused = Assert.IsType<ExMark>(Assert.Single(sheet.Data[(int)ButtonType.Cross].Values));
            Assert.Equal((1f, 2f, "1"), (fused.Time, fused.EndTime, fused["p"]));
            Assert.False(sheet.FusionMarks());
            sheet.Undo();
            Assert.Equal(2, sheet.Data[(int)ButtonType.Cross].Count);
            sheet.Undo();
            Assert.IsType<ExMark>(Assert.Single(sheet.Data[(int)ButtonType.Cross].Values));

            sheet.FocusedMark = [-1, -1];
            Assert.False(sheet.DeFusionExMark());
            sheet.RecStart = new CustomPoint(-1, -1);
            Assert.False(sheet.FusionMarks());
        }

        [Theory]
        [InlineData(PPDSheet.Direction.Up, 10, 400, 215)]
        [InlineData(PPDSheet.Direction.Up, 500, 400, 0)]
        [InlineData(PPDSheet.Direction.Left, 10, 390, 225)]
        [InlineData(PPDSheet.Direction.Left, 500, 0, 225)]
        [InlineData(PPDSheet.Direction.Down, 10, 400, 235)]
        [InlineData(PPDSheet.Direction.Down, 500, 400, 450)]
        [InlineData(PPDSheet.Direction.Right, 10, 410, 225)]
        [InlineData(PPDSheet.Direction.Right, 500, 800, 225)]
        public void MoveMark_StopsAtTheEdge(PPDSheet.Direction direction, int distance, float x, float y)
        {
            var sheet = Sheet();
            var mark = sheet.AddMark(1, (int)ButtonType.Circle);
            var other = sheet.AddMark(1, (int)ButtonType.Cross, false);

            Assert.True(sheet.MoveMark(distance, direction));
            Assert.Equal(new Vector2(x, y), mark.Position);

            // 範囲で選んだマークも同じ
            Select(sheet, 0, ButtonType.Circle, 2, ButtonType.Cross);
            Assert.True(sheet.MoveMarks(distance, direction));
            Assert.Equal(new Vector2(x, y), other.Position);
        }

        [Fact]
        public void MoveMark_RepeatedMovesUndoTogether()
        {
            var sheet = Sheet();
            var mark = sheet.AddMark(1, (int)ButtonType.Circle);

            sheet.MoveMark(10, PPDSheet.Direction.Right);
            sheet.MoveMark(10, PPDSheet.Direction.Right);
            Assert.Equal(new Vector2(420, 225), mark.Position);
            sheet.Undo();
            Assert.Equal(new Vector2(400, 225), mark.Position);

            sheet.FocusedMark = [-1, -1];
            Assert.False(sheet.MoveMark(10, PPDSheet.Direction.Up));
            sheet.RecStart = new CustomPoint(-1, -1);
            Assert.False(sheet.MoveMarks(10, PPDSheet.Direction.Up));
        }

        [Fact]
        public void AreaSelection_OrdersByTimeAcrossRows()
        {
            var sheet = Sheet();
            var a = sheet.AddMark(1, (int)ButtonType.Cross, false);
            var b = sheet.AddMark(2, (int)ButtonType.Square, false);
            var c = sheet.AddMark(3, (int)ButtonType.Cross, false);
            sheet.AddMark(4, (int)ButtonType.Cross, false);
            sheet.AddMark(2, (int)ButtonType.Triangle, false);

            Assert.Empty(sheet.GetAreaData());
            // 後ろから前へ選んでも同じ
            Select(sheet, 3.5f, ButtonType.Cross, 0.5f, ButtonType.Square);
            Assert.True(sheet.AreaSelectionEnabled);

            Assert.Equal([a, b, c], sheet.GetAreaData());
            Assert.Equal([a], sheet.GetAreaData(true));
            Assert.Equal(3, sheet.AreaSelectionCount);
            Assert.True(sheet.GetSortedData(true, true, out var reversed));
            Assert.Equal([c, b, a], reversed);

            // 表示している行の順で選ぶ
            sheet.GetVisibleRows = () => [(int)ButtonType.Triangle, (int)ButtonType.Square];
            Select(sheet, 0, 0, 5, 0);
            Assert.Equal(2, Assert.Single(sheet.GetAreaData()).Time);

            Select(sheet, 0, ButtonType.Square, 5, ButtonType.Cross);
            sheet.GetVisibleRows = () => [.. Enumerable.Range(0, 10)];
            Assert.True(sheet.DeleteSelectedMarks());
            Assert.Empty(sheet.Data[(int)ButtonType.Cross]);
            Assert.Single(sheet.Data[(int)ButtonType.Triangle]);
            Select(sheet, 10, ButtonType.Square, 11, ButtonType.Cross);
            Assert.False(sheet.DeleteSelectedMarks());
            sheet.RecStart = new CustomPoint(-1, -1);
            Assert.False(sheet.GetSortedData(false, true, out _));
        }

        [Fact]
        public void HasAreaSelection_NeedsAStartAndAWidth()
        {
            var sheet = Sheet();
            // 初めは選んでいない（AreaSelectionEnabled は、始まりと終わりの時間が違うだけで true になる）
            Assert.True(sheet.AreaSelectionEnabled);
            Assert.False(sheet.HasAreaSelection);
            Select(sheet, 1, ButtonType.Square, 2, ButtonType.Cross);
            Assert.True(sheet.HasAreaSelection);
            // 押しただけで、時間の幅がない
            Select(sheet, 1, ButtonType.Square, 1, ButtonType.Cross);
            Assert.False(sheet.HasAreaSelection);
            // マークを置いたり選んだりすると、始まりだけを消す
            Select(sheet, 1, ButtonType.Square, 2, ButtonType.Cross);
            sheet.AddMark(3, (int)ButtonType.Circle);
            Assert.True(sheet.SelectMark(3, (int)ButtonType.Circle, 0.1f));
            Assert.True(sheet.AreaSelectionEnabled);
            Assert.False(sheet.HasAreaSelection);
        }

        [Fact]
        public void Interpolate_PositionAndAngle()
        {
            var sheet = Sheet();
            sheet.AddMark(0, 100, 100, 1, (int)ButtonType.Circle, 0, false);
            var middle = sheet.AddMark(1, 400, 400, 0, (int)ButtonType.Circle, 0, false);
            sheet.AddMark(4, 500, 300, 2, (int)ButtonType.Circle, 0, false);
            Select(sheet, 0, ButtonType.Circle, 4, ButtonType.Circle);

            sheet.InterpolatePosition();
            Assert.Equal(new Vector2(200, 150), middle.Position);
            sheet.InterpolateAngle(false);
            Assert.Equal(1.25f, middle.Rotation, 4);
            // 時計回りは、終わりの角度を 1 周戻して補う
            sheet.InterpolateAngle(true);
            Assert.Equal(1 + (2 - MathF.PI * 2 - 1) / 4 + MathF.PI * 2, middle.Rotation, 4);
            sheet.Undo();
            sheet.Undo();
            Assert.Equal(0, middle.Rotation);

            // 2 つ未満、同じ時間のときは何もしない
            Select(sheet, 0, ButtonType.Circle, 0.5f, ButtonType.Circle);
            sheet.InterpolatePosition();
            sheet.InterpolateAngle(false);
            var other = sheet.AddMark(0, 700, 10, 0, (int)ButtonType.Cross, 0, false);
            Select(sheet, 0, ButtonType.Circle, 0.5f, ButtonType.Cross);
            sheet.InterpolatePosition();
            sheet.InterpolateAngle(false);
            Assert.Equal(new Vector2(700, 10), other.Position);
        }

        [Fact]
        public void SetData_FromSelectionAndInArea()
        {
            var sheet = Sheet();
            var marks = Enumerable.Range(0, 4).Select(i => sheet.AddMark(i, (int)ButtonType.Circle, false)).ToArray();
            Vector2[] positions = [new(10, 10), new(20, 20), new(30, 30)];
            float[] angles = [0.1f, 0.2f, 0.3f];

            Assert.False(sheet.SetData(positions, angles, false, 0, true));
            sheet.FocusedMark = [(int)ButtonType.Circle, 2];
            // 選んだマークから後ろへ（足りなければそこまで）
            Assert.True(sheet.GetSortedData(false, false, out var forward));
            Assert.Equal(marks[2..], forward);
            Assert.True(sheet.SetData(positions, angles, false, 0, true));
            Assert.Equal((new Vector2(10, 10), 0.1f), (marks[2].Position, marks[2].Rotation));
            Assert.Equal(new Vector2(20, 20), marks[3].Position);
            sheet.Undo();
            Assert.Equal(new Vector2(400, 225), marks[3].Position);
            // 前へ
            Assert.True(sheet.GetSortedData(true, false, out var backward));
            Assert.Equal([marks[2], marks[1], marks[0]], backward);
            Assert.True(sheet.SetData(positions, angles, true, 0, false));
            Assert.Equal((new Vector2(30, 30), 0f), (marks[0].Position, marks[0].Rotation));
            sheet.Undo();

            // 範囲の中
            Select(sheet, 0.5f, ButtonType.Circle, 3.5f, ButtonType.Circle);
            Assert.True(sheet.SetData(positions, angles, true, 1, true));
            Assert.Equal((new Vector2(10, 10), 0.1f), (marks[3].Position, marks[3].Rotation));
            Assert.Equal(new Vector2(30, 30), marks[1].Position);
            sheet.Undo();
            Assert.Equal(new Vector2(400, 225), marks[1].Position);
            Select(sheet, 10, ButtonType.Circle, 11, ButtonType.Circle);
            Assert.False(sheet.SetData(positions, angles, false, 1, true));
            Assert.True(sheet.SetData(positions, angles, false, 2, true));
        }

        [Fact]
        public void ApplyTrans_MovesAreaMarks()
        {
            var sheet = Sheet();
            var mark = sheet.AddMark(1, (int)ButtonType.Circle, false);
            Select(sheet, 0, ButtonType.Circle, 2, ButtonType.Circle);

            // 400x225 の座標を 2 倍にして画面に収める。向きから角度を決める
            sheet.ApplyTrans([new Vector2(150, 100)], [new Vector2(-1, 0)], true);
            Assert.Equal(new Vector2(100, 100), mark.Position);
            Assert.Equal(0, mark.Rotation, 4);
            // 同じマークへの続けての変更は 1 回で戻る
            sheet.ApplyTrans([new Vector2(1000, 0)], [new Vector2(0, -1)], true);
            Assert.Equal(new Vector2(800, 0), mark.Position);
            Assert.Equal(MathF.PI * 3 / 2, mark.Rotation, 4);
            sheet.Undo();
            Assert.Equal((new Vector2(400, 225), 0f), (mark.Position, mark.Rotation));

            sheet.ApplyTrans([new Vector2(150, 100)], [new Vector2(0, 1)], false);
            Assert.Equal(0, mark.Rotation);
            Select(sheet, 10, ButtonType.Circle, 11, ButtonType.Circle);
            sheet.ApplyTrans([Vector2.Zero], [Vector2.Zero], true);
        }

        [Fact]
        public void MouseDrag_MovesAndRotatesSelectedMark()
        {
            var sheet = Sheet();
            var mark = sheet.AddMark(1, (int)ButtonType.Circle);
            sheet.ClearHistory();

            // 位置（画面の外は端に）。続けて動かすと 1 回で戻る
            sheet.MoveMark(new Vortice.Mathematics.Int2(100, 200), 0, false, false, false);
            sheet.MoveMark(new Vortice.Mathematics.Int2(900, -10), 0, false, false, false);
            Assert.Equal(new Vector2(800, 0), mark.Position);
            sheet.Undo();
            Assert.Equal(new Vector2(400, 225), mark.Position);
            Assert.False(sheet.CanUndo);

            // 角度はマークから指した点への向き（上が π/2、下が 3π/2）
            sheet.MoveMark(new Vortice.Mathematics.Int2(400, 125), 1, false, false, false);
            Assert.Equal(MathF.PI / 2, mark.Rotation, 3);
            sheet.MoveMark(new Vortice.Mathematics.Int2(400, 325), 1, false, false, false);
            Assert.Equal(MathF.PI * 3 / 2, mark.Rotation, 3);
            sheet.Undo();
            Assert.Equal(0, mark.Rotation);
        }

        [Fact]
        public void MouseDrag_SnapsAngleWithModifierKeys()
        {
            var sheet = Sheet();
            var mark = sheet.AddMark(1, (int)ButtonType.Circle);
            var saved = (int[])PPDStaticSetting.Angles.Clone();
            try
            {
                // Shift で 45 度ずつ
                PPDStaticSetting.Angles[1] = 45;
                sheet.MoveMark(new Vortice.Mathematics.Int2(500, 215), 1, true, false, false);
                Assert.Equal(0, mark.Rotation, 3);
                sheet.MoveMark(new Vortice.Mathematics.Int2(490, 140), 1, true, false, false);
                Assert.Equal(MathF.PI / 4, mark.Rotation, 3);
                // ほかの組み合わせの設定も使う
                for (var i = 2; i < 8; i++)
                {
                    PPDStaticSetting.Angles[i] = 90;
                }
                foreach (var (shift, ctrl, alt) in new[] { (false, true, false), (false, false, true), (true, true, false), (true, false, true), (false, true, true), (true, true, true) })
                {
                    sheet.MoveMark(new Vortice.Mathematics.Int2(480, 160), 1, shift, ctrl, alt);
                    Assert.Equal(0, mark.Rotation % (MathF.PI / 2), 3);
                }
            }
            finally
            {
                Array.Copy(saved, PPDStaticSetting.Angles, saved.Length);
            }
        }

        [Fact]
        public void MouseDrag_RotatesAllMarksInArea()
        {
            var sheet = Sheet();
            var marks = new[] { sheet.AddMark(1, (int)ButtonType.Circle, false), sheet.AddMark(2, 100, 100, 1, (int)ButtonType.Cross, 0, false) };
            sheet.ClearHistory();
            sheet.FocusedMark = [-1, -1];
            Select(sheet, 0, ButtonType.Circle, 3, ButtonType.Cross);

            // 最初のマークから見た向きを、すべてのマークに
            sheet.MoveMark(new Vortice.Mathematics.Int2(400, 125), 1, false, false, false);
            sheet.MoveMark(new Vortice.Mathematics.Int2(500, 225), 1, false, false, false);

            Assert.All(marks, m => Assert.Equal(0, m.Rotation, 3));
            sheet.Undo();
            Assert.Equal((0f, 1f), (marks[0].Rotation, marks[1].Rotation));
            Assert.False(sheet.CanUndo);
        }

        [Fact]
        public void MoveAllLines_ShiftsEveryRow()
        {
            var sheet = Sheet();
            sheet.AddMark(1, (int)ButtonType.Circle, false);
            sheet.AddExMark(2, 3, (int)ButtonType.Cross, false);
            sheet.ClearHistory();

            // すべての行をまとめて動かす
            sheet.MoveLine(int.MaxValue, 0.5f);

            Assert.Equal([1.5f], Times(sheet, ButtonType.Circle));
            Assert.Equal(3.5f, ((ExMark)sheet.Data[(int)ButtonType.Cross][2.5f]).EndTime);
            sheet.Undo();
            Assert.Equal([1f], Times(sheet, ButtonType.Circle));
            Assert.Equal(3f, ((ExMark)sheet.Data[(int)ButtonType.Cross][2]).EndTime);
        }

        [Fact]
        public void SetData_InAreaWithoutAngle()
        {
            var sheet = Sheet();
            var marks = Enumerable.Range(0, 3).Select(i => sheet.AddMark(i, 400, 225, 0.5f, (int)ButtonType.Circle, 0, false)).ToArray();
            Select(sheet, -0.5f, ButtonType.Circle, 2.5f, ButtonType.Circle);

            // 前から、位置だけ（並べる数のほうが多ければ、マークの数まで）
            Assert.True(sheet.SetData([new(1, 1), new(2, 2), new(3, 3), new(4, 4)], [9, 9, 9, 9], false, 1, false));

            Assert.Equal([new Vector2(1, 1), new Vector2(2, 2), new Vector2(3, 3)], marks.Select(m => m.Position));
            Assert.All(marks, m => Assert.Equal(0.5f, m.Rotation));
            sheet.Undo();
            Assert.All(marks, m => Assert.Equal(new Vector2(400, 225), m.Position));

            // 選んだマークから前へ、位置だけ
            sheet.FocusedMark = [(int)ButtonType.Circle, 2];
            Assert.True(sheet.SetData([new(5, 5), new(6, 6)], [0, 0], true, 0, false));
            Assert.Equal([new Vector2(400, 225), new Vector2(6, 6), new Vector2(5, 5)], marks.Select(m => m.Position));
            sheet.Undo();
            Assert.Equal(new Vector2(400, 225), marks[1].Position);
        }

        [Theory]
        [InlineData(false, true)]
        [InlineData(true, true)]
        [InlineData(false, false)]
        [InlineData(true, false)]
        public void SetData_MorePositionsThanMarks_StopsAtTheEnd(bool reverse, bool withAngle)
        {
            var sheet = Sheet();
            var marks = Enumerable.Range(0, 3).Select(i => sheet.AddMark(i, 400, 225, 0.5f, (int)ButtonType.Circle, 0, false)).ToArray();
            Vector2[] positions = [new(1, 1), new(2, 2), new(3, 3), new(4, 4), new(5, 5)];
            float[] angles = [1, 2, 3, 4, 5];

            // 真ん中のマークから（前か後ろの 2 つだけ変わる）
            sheet.FocusedMark = [(int)ButtonType.Circle, 1];
            Assert.True(sheet.SetData(positions, angles, reverse, 0, withAngle));
            var changed = reverse ? new[] { marks[1], marks[0] } : [marks[1], marks[2]];
            Assert.Equal([new Vector2(1, 1), new Vector2(2, 2)], changed.Select(m => m.Position));
            Assert.Equal(withAngle ? [1f, 2f] : [0.5f, 0.5f], changed.Select(m => m.Rotation));
            Assert.Equal(new Vector2(400, 225), (reverse ? marks[2] : marks[0]).Position);
            sheet.Undo();
            Assert.All(marks, m => Assert.Equal((new Vector2(400, 225), 0.5f), (m.Position, m.Rotation)));

            // 範囲選択の中（3 つ全部が変わる）
            Select(sheet, -0.5f, ButtonType.Circle, 2.5f, ButtonType.Circle);
            Assert.True(sheet.SetData(positions, angles, reverse, 1, withAngle));
            var ordered = reverse ? [.. marks.Reverse()] : marks;
            Assert.Equal([new Vector2(1, 1), new Vector2(2, 2), new Vector2(3, 3)], ordered.Select(m => m.Position));
            Assert.Equal(withAngle ? [1f, 2f, 3f] : [0.5f, 0.5f, 0.5f], ordered.Select(m => m.Rotation));
            sheet.Undo();
            Assert.All(marks, m => Assert.Equal((new Vector2(400, 225), 0.5f), (m.Position, m.Rotation)));
        }

        [Fact]
        public void MoveMarkInSame_DoesNotMoveOntoTakenTimeAndMovesHoldEnd()
        {
            var sheet = Sheet();
            var first = sheet.AddMark(1, (int)ButtonType.Circle, false);
            sheet.AddMark(2, (int)ButtonType.Circle, false);
            var hold = (ExMark)sheet.AddExMark(3, 4, (int)ButtonType.Circle, false);
            var changed = 0;
            sheet.CommandChanged += (s, e) => changed++;

            // 同じ時間にマークがあれば動かさない（以前は 0.0001 秒前にずらして置いた）
            Assert.False(sheet.MoveMarkInSame(first, 2));
            Assert.Equal(1f, first.Time);
            // 今と同じ時間なら、何もしない（以前は自分とぶつかって、ずれた）
            Assert.True(sheet.MoveMarkInSame(first, 1));
            Assert.Equal(1f, first.Time);
            Assert.Equal(0, changed);

            // 長押しは終わりも一緒に動く
            Assert.True(sheet.MoveMarkInSame(hold, 5));
            Assert.Equal((5f, 6f), (hold.Time, hold.EndTime));
            Assert.True(sheet.MoveMarkInSame(first, 1.5f));

            sheet.Undo();
            Assert.Equal(1f, first.Time);
            sheet.Undo();
            Assert.Equal((3f, 4f), (hold.Time, hold.EndTime));
            Assert.Equal([1f, 2f, 3f], Times(sheet, ButtonType.Circle));
        }

        [Fact]
        public void ForceToNearBar_KeepsMarksThatWouldCollide()
        {
            var sheet = Sheet();
            var a = sheet.AddMark(0.9f, (int)ButtonType.Circle, false);
            var b = sheet.AddMark(1.2f, (int)ButtonType.Circle, false);
            var c = sheet.AddMark(2, (int)ButtonType.Circle, false);
            var d = sheet.AddMark(3.1f, (int)ButtonType.Circle, false);
            var e = sheet.AddMark(4, (int)ButtonType.Circle, false);
            var f = sheet.AddMark(5, (int)ButtonType.Circle, false);

            var moved = sheet.ForceToNearBar(new Dictionary<Mark, float[]>
            {
                // a と b が同じ 1 秒に寄るときは、近い a だけを動かす（以前は片方が譜面から消えた）
                [a] = [1],
                [b] = [1],
                // 動かさないマーク（c）の時間には動かさない
                [d] = [2],
                // 入れ替え（動かす先が、まだ動かしていないマークの時間）
                [e] = [5],
                [f] = [4],
            });

            Assert.Equal(3, moved);
            Assert.Equal([1f, 1.2f, 2f, 3.1f, 4f, 5f], Times(sheet, ButtonType.Circle));
            Assert.Equal((1f, 1.2f, 2f, 3.1f, 5f, 4f), (a.Time, b.Time, c.Time, d.Time, e.Time, f.Time));
            Assert.Same(e, sheet.Data[(int)ButtonType.Circle][5]);
            Assert.Same(f, sheet.Data[(int)ButtonType.Circle][4]);

            sheet.Undo();
            Assert.Equal((0.9f, 1.2f, 4f, 5f), (a.Time, b.Time, e.Time, f.Time));
            Assert.Same(e, sheet.Data[(int)ButtonType.Circle][4]);
            Assert.Equal(6, sheet.Data[(int)ButtonType.Circle].Count);
            sheet.Redo();
            Assert.Same(a, sheet.Data[(int)ButtonType.Circle][1]);
            Assert.Same(f, sheet.Data[(int)ButtonType.Circle][4]);

            // 動かせるマークがないときは、元に戻す操作を増やさない
            Assert.Equal(0, sheet.ForceToNearBar(new Dictionary<Mark, float[]> { [b] = [2] }));
            sheet.Undo();
            Assert.Equal(0.9f, a.Time);
        }

        [Fact]
        public void FlowScriptTimeChanges_MoveAllMarksEvenWhenTargetsAreTakenUntilTheEnd()
        {
            var sheet = Sheet();
            sheet.AddMark(1, (int)ButtonType.Circle, false);
            sheet.AddMark(2, (int)ButtonType.Circle, false);
            sheet.AddExMark(3, 3.5f, (int)ButtonType.Circle, false);
            sheet.AddMark(5, (int)ButtonType.Circle, false);
            sheet.AddMark(10, (int)ButtonType.Circle, false);
            var layer = new global::PPDEditor.FlowScript.Layer(sheet, new IDProvider(lastID), true);

            // 前から順に 1 秒後ろにずらす（動かす先には、まだ動かしていないマークがある）
            foreach (var mark in layer.Marks.Where(m => m.Time < 4).ToArray())
            {
                layer.ChangeMarkPropertyManager.ChangeMarkTime(mark, mark.Time + 1);
            }
            // 最後まで空かない時間（動かさない 10 秒のマーク）には動かさない
            layer.ChangeMarkPropertyManager.ChangeMarkTime(layer.Marks[3], 10);
            layer.Execute();

            Assert.Equal([2f, 3f, 4f, 5f, 10f], Times(sheet, ButtonType.Circle));
            Assert.Equal(4.5f, ((ExMark)sheet.Data[(int)ButtonType.Circle][4]).EndTime);
            // 1 回で元に戻る
            sheet.Undo();
            Assert.Equal([1f, 2f, 3f, 5f, 10f], Times(sheet, ButtonType.Circle));
            Assert.Equal(3.5f, ((ExMark)sheet.Data[(int)ButtonType.Circle][3]).EndTime);
        }

        [Fact]
        public void LinesAndData_MoveSwapDelete()
        {
            var sheet = Sheet();
            sheet.AddMark(1, (int)ButtonType.Circle, false);
            sheet.AddExMark(2, 3, (int)ButtonType.Circle, false);
            sheet.AddMark(1, (int)ButtonType.Cross, false);

            // 続けて行を動かすと 1 回で戻る
            sheet.MoveLine((int)ButtonType.Circle, 0.5f);
            sheet.MoveLine((int)ButtonType.Circle, 0.5f);
            Assert.Equal([2f, 3f], Times(sheet, ButtonType.Circle));
            Assert.Equal(4f, ((ExMark)sheet.Data[(int)ButtonType.Circle][3]).EndTime);
            sheet.MoveLine((int)ButtonType.Cross, 1);
            Assert.Equal([2f], Times(sheet, ButtonType.Cross));
            sheet.Undo();
            sheet.Undo();
            Assert.Equal([1f, 2f], Times(sheet, ButtonType.Circle));

            sheet.Swap(ButtonType.Circle, ButtonType.Cross);
            sheet.Swap(ButtonType.Circle, ButtonType.Circle);
            Assert.Equal([1f], Times(sheet, ButtonType.Circle));
            Assert.Equal(ButtonType.Circle, sheet.Data[(int)ButtonType.Circle][1].Type);
            Assert.Equal(ButtonType.Cross, sheet.Data[(int)ButtonType.Cross][2].Type);
            sheet.Undo();
            Assert.Equal([1f, 2f], Times(sheet, ButtonType.Circle));

            // 近い小節線に合わせる
            var hold = (ExMark)sheet.Data[(int)ButtonType.Circle][2];
            sheet.ForceToNearBar(new Dictionary<Mark, float[]> { [hold] = [2.5f, 3.5f] });
            Assert.Equal((2.5f, 3.5f), (hold.Time, hold.EndTime));
            Assert.Same(hold, sheet.Data[(int)ButtonType.Circle][2.5f]);
            sheet.Undo();
            Assert.Equal((2f, 3f), (hold.Time, hold.EndTime));

            sheet.DeleteData((int)ButtonType.Circle);
            Assert.Empty(sheet.Data[(int)ButtonType.Circle]);
            Assert.Single(sheet.Data[(int)ButtonType.Cross]);
            sheet.DeleteData(-1);
            Assert.Empty(sheet.GetSortedData());
            sheet.Undo();
            sheet.Undo();
            Assert.Equal(3, sheet.GetSortedData().Length);
        }

        [Fact]
        public void DeleteMarks_ClearsSelection()
        {
            var sheet = Sheet();
            var first = sheet.AddMark(1, (int)ButtonType.Circle, false);
            var second = sheet.AddMark(2, (int)ButtonType.Circle);

            sheet.DeleteMark(first);
            Assert.Equal([2f], Times(sheet, ButtonType.Circle));
            sheet.FocusedMark = [(int)ButtonType.Circle, 0];
            sheet.DeleteMark(second);
            Assert.Equal([-1, -1], sheet.FocusedMark);
            sheet.Undo();
            sheet.Undo();
            sheet.RemoveMark(first);
            sheet.RemoveMark(first);
            Assert.Equal([2f], Times(sheet, ButtonType.Circle));

            sheet.FocusedMark = [(int)ButtonType.Circle, 0];
            Assert.True(sheet.DeleteSelectedMark());
            Assert.Empty(sheet.Data[(int)ButtonType.Circle]);
        }

        [Fact]
        public void IDsAndParameters()
        {
            var sheet = Sheet();
            var mark = sheet.AddMark(1, (int)ButtonType.Circle);
            var other = sheet.AddMark(2, (int)ButtonType.Circle, false);

            // パラメーターを付けると ID も付く
            sheet.ChangeParameter("key", "value");
            Assert.Equal((101u, "value"), (mark.ID, mark["key"]));
            sheet.ChangeParameter(mark, null, null);
            Assert.Equal("", mark[""]);
            Assert.Equal(101u, mark.ID);
            Assert.Equal(0u, sheet.GetCorrectID(other));
            Assert.Equal(102u, sheet.GetCorrectID(mark));
            Assert.Equal(0u, sheet.GetCorrectID(new MarkData(0, 0, 0, 0, ButtonType.Circle, 0)));
            Assert.Equal(103u, sheet.GetCorrectID(new MarkData(0, 0, 0, 0, ButtonType.Circle, 5)));

            sheet.RemoveParameter("");
            Assert.DoesNotContain(mark.Parameters, p => p.Key == "");
            // ID を外すときにパラメーターがあれば聞く（断れば何もしない）
            sheet.UnassignID(() => false);
            Assert.Equal(101u, mark.ID);
            sheet.UnassignID(() => true);
            Assert.Equal(0u, mark.ID);
            Assert.Empty(mark.Parameters);
            sheet.Undo();
            Assert.Equal((101u, "value"), (mark.ID, mark["key"]));

            sheet.AssignID();
            Assert.Equal(104u, mark.ID);
            sheet.UnassignID(mark);
            Assert.Equal((0u, 0), (mark.ID, mark.Parameters.Length));

            // 範囲で選んだマークにまとめて
            sheet.FocusedMark = [-1, -1];
            Select(sheet, 0, ButtonType.Circle, 3, ButtonType.Circle);
            sheet.ChangeParameter("all", "1");
            Assert.All([mark, other], m => Assert.Equal("1", m["all"]));
            sheet.RemoveParameter("all");
            Assert.All([mark, other], m => Assert.Null(m["all"]));
            sheet.UnassignID(() => true);
            Assert.All([mark, other], m => Assert.Equal(0u, m.ID));
            sheet.AssignID();
            Assert.All([mark, other], m => Assert.NotEqual(0u, m.ID));
            sheet.AssignID(mark);
            Assert.Equal(lastID, mark.ID);
        }

        [Fact]
        public void ChangeParameter_UndoRestoresPreviousValue()
        {
            var sheet = Sheet();
            var mark = sheet.AddMark(1, (int)ButtonType.Circle);
            sheet.ChangeParameter(mark, "key", "old");
            sheet.ChangeParameter(mark, "key", "new");
            Assert.Equal("new", mark["key"]);

            // 以前は、元に戻しても新しい値のままだった
            sheet.Undo();
            Assert.Equal("old", mark["key"]);
            sheet.Redo();
            Assert.Equal("new", mark["key"]);
            sheet.Undo();
            sheet.Undo();
            Assert.Null(mark["key"]);
        }

        [Fact]
        public void Group_NestedOperationsAndRollback()
        {
            var sheet = Sheet();
            var changed = 0;
            sheet.CommandChanged += (s, e) => changed++;
            var first = sheet.AddMark(1, 100, 100, 0, (int)ButtonType.Circle, 0, selectMark: false);
            var second = sheet.AddMark(2, 300, 100, 0, (int)ButtonType.Circle, 0, selectMark: false);
            changed = 0;

            // 中でグループを使う操作（範囲の補間、ID の割り当て）を、外側のグループの中で行う
            sheet.StartGroupCommand("MCP: test");
            sheet.AddMark(1.5f, (int)ButtonType.Circle, selectMark: false);
            Select(sheet, 0, ButtonType.Circle, 3, ButtonType.Circle);
            sheet.InterpolatePosition();
            sheet.AssignID();
            Assert.True(sheet.IsGrouping);
            Assert.Equal(0, changed);
            var group = sheet.EndGroupCommandAndGet();
            Assert.NotNull(group);
            Assert.False(sheet.IsGrouping);
            Assert.Equal(1, changed);
            Assert.Equal(3, sheet.UndoCount);
            Assert.Equal(new Vector2(200, 100), sheet.Data[(int)ButtonType.Circle][1.5f].Position);

            // 1 回で、グループの中のすべてが戻る
            sheet.Undo();
            Assert.Equal([1f, 2f], Times(sheet, ButtonType.Circle));
            Assert.Equal((0u, 0u), (first.ID, second.ID));

            // 取り消したグループは、履歴に残らない
            sheet.StartGroupCommand("MCP: rollback");
            sheet.MoveMark(first, new Vector2(10, 20));
            sheet.MoveMark(first, new Vector2(30, 40));
            sheet.DeleteMark(second);
            sheet.RollbackGroupCommand();
            Assert.False(sheet.IsGrouping);
            Assert.Equal(new Vector2(100, 100), first.Position);
            Assert.Equal([1f, 2f], Times(sheet, ButtonType.Circle));
            Assert.Equal(2, sheet.UndoCount);
            Assert.True(sheet.CanRedo);
        }

        [Fact]
        public void Group_MergedMovesStayInsideTheGroup()
        {
            var sheet = Sheet();
            var mark = sheet.AddMark(1, 100, 100, 0, (int)ButtonType.Circle, 0);
            // グループの前の移動（矢印キーの移動は、同じマークなら 1 つにまとめる）
            Assert.True(sheet.MoveMark(5, PPDSheet.Direction.Right));
            Assert.Equal(2, sheet.UndoCount);

            sheet.StartGroupCommand();
            Assert.True(sheet.MoveMark(5, PPDSheet.Direction.Right));
            Assert.True(sheet.MoveMark(5, PPDSheet.Direction.Right));
            sheet.EndGroupCommand();
            Assert.Equal(new Vector2(115, 100), mark.Position);
            Assert.Equal(3, sheet.UndoCount);

            // グループの前の移動を書き換えていないので、1 回ずつ戻る
            sheet.Undo();
            Assert.Equal(new Vector2(105, 100), mark.Position);
            sheet.Undo();
            Assert.Equal(new Vector2(100, 100), mark.Position);
        }

        sealed class EventHost : global::PPDEditor.ViewModels.Docks.IEventManagerHost
        {
            public float CurrentTime => 0;
            public float DefaultBpm => 120;
            public PPDEditorCommon.EventData EditEvent(PPDEditorCommon.EventData eventData) => eventData;
            public void ShowMessage(string text) { }
            public bool Confirm(string text, string caption, bool yesNo) => false;
            public void ShowSelectedRow() { }
            public void RefreshTimeline() { }
            public void ChangeMovieVolume(int volume) { }
        }

        [Fact]
        public void UpdateAndDrawMarks_FollowTime()
        {
            var events = new global::PPDEditor.ViewModels.Docks.EventManagerViewModel(new EventHost());
            var sheet = Sheet();
            sheet.GetEvents = () => events;
            sheet.AddMark(1, 100, 100, 0, (int)ButtonType.Circle, 0, null, false);
            sheet.AddExMark(2, 3, (int)ButtonType.Cross, selectMark: false);
            using var dummy = new DummyDrawComponent(graphics.Device);
            dummy.Drawing += sheet.DrawMark;
            static bool Red(uint[] pixels, int x, int y) => GraphicsDevice.Rgb(GraphicsDevice.Pixel(pixels, x, y)) == (255, 0, 0);

            // マークの時間の少し前から出る
            Assert.Equal(new bool[10], sheet.UpdateMark(0.5f, 1));
            Assert.True(Red(graphics.Render(dummy), 100, 100));

            // マークの時間になったら、そのボタンの音を鳴らす（そのあとは消える）
            var played = sheet.UpdateMark(1, 1);
            Assert.True(played[(int)ButtonType.Circle]);
            Assert.False(played[(int)ButtonType.Cross]);
            Assert.False(Red(graphics.Render(dummy), 100, 100));
            Assert.True(sheet.UpdateMark(1.9f, 1).All(p => !p));
            Assert.True(sheet.UpdateMark(2, 1)[(int)ButtonType.Cross]);
            Assert.True(sheet.UpdateMark(3.5f, 1).All(p => !p));

            // 消えたマークも、範囲選択の中なら印だけ描く
            Select(sheet, 0.5f, ButtonType.Circle, 1.5f, ButtonType.Circle);
            Assert.True(Red(graphics.Render(dummy), 100, 100));
        }

        [Fact]
        public void UpdateAndDrawMarks_NearMarksOnly_SameAsAllMarks()
        {
            // 時間の近いマークだけを更新して描いても、毎フレームすべてのマークを見たとき（以前の処理）と、音と表示が同じになる
            var events = new global::PPDEditor.ViewModels.Docks.EventManagerViewModel(new EventHost());
            var first = new PPDEditorCommon.EventData();
            for (int channel = 1; channel <= 10; channel++)
            {
                // 長押しを離したときの音も鳴らす
                first.SetReleaseSound(channel, true);
            }
            events.AddChange(0, first);
            events.AddChange(6, new PPDEditorCommon.EventData { DisplayState = DisplayState.Sudden });
            events.AddChange(9, new PPDEditorCommon.EventData { DisplayState = DisplayState.Hidden });
            events.AddChange(11, new PPDEditorCommon.EventData());
            // 12 秒から 13 秒まで、マークが止まる
            events.AddChange(12, new PPDEditorCommon.EventData { MoveState = MoveState.Stop });
            events.AddChange(13, new PPDEditorCommon.EventData());
            events.AddChange(15, new PPDEditorCommon.EventData { NoteType = NoteType.AC });
            events.AddChange(18, new PPDEditorCommon.EventData { NoteType = NoteType.ACFT, SlideScale = 2 });
            var reversed = new PPDEditorCommon.EventData();
            Array.Reverse(reversed.InitializeOrder);
            events.AddChange(22, reversed);
            events.OnSeeked(0);

            PPDSheet Create()
            {
                var sheet = Sheet();
                sheet.GetEvents = () => events;
                var random = new Random(1);
                for (int i = 0; i < 120; i++)
                {
                    var time = 0.25f + i * 0.21f;
                    var type = random.Next(10);
                    float x = 20 + i * 37 % 760, y = 20 + i * 53 % 410;
                    if (i % 7 == 3)
                    {
                        sheet.AddExMark(time, time + (i % 3 == 0 ? 4.5f : 0.4f), x, y, 0, type, 0, false);
                    }
                    else
                    {
                        sheet.AddMark(time, x, y, 0, type, 0, false);
                    }
                    if (i % 5 == 0)
                    {
                        // 同じ時間のマーク
                        sheet.AddMark(time, y, x, 0, (type + 3) % 10, 0, false);
                    }
                }
                // 最後の長押し（途中で、ヒドゥンに変える）
                Assert.NotNull(sheet.AddExMark(30, 32, 700, 400, 0, (int)ButtonType.Square, 0, false));
                // 途中に飛び込む長押し
                Assert.NotNull(sheet.AddExMark(38, 40, 100, 400, 0, (int)ButtonType.Cross, 0, false));
                return sheet;
            }
            var near = Create();
            var all = Create();
            all.AlwaysFullUpdate = true;
            using var nearDrawer = new DummyDrawComponent(graphics.Device);
            nearDrawer.Drawing += near.DrawMark;
            using var allDrawer = new DummyDrawComponent(graphics.Device);
            allDrawer.Drawing += all.DrawMark;
            Mark[] nearMarks = [], allMarks = [];
            void GetMarks()
            {
                nearMarks = near.GetSortedData();
                allMarks = all.GetSortedData();
                Assert.Equal(allMarks.Length, nearMarks.Length);
            }
            GetMarks();
            var frame = 0;
            var sounds = 0;
            var maxUpdatedGroups = 0;
            bool[] lastSounds = [];
            void AssertSameDrawing(float time) => Assert.True(graphics.Render(allDrawer).SequenceEqual(graphics.Render(nearDrawer)), $"time {time}");
            void Step(float time, float speedScale = 1, float triggerLead = Mark.DefaultTriggerLead)
            {
                var expected = all.UpdateMark(time, speedScale, triggerLead);
                var actual = near.UpdateMark(time, speedScale, triggerLead);
                if (!expected.SequenceEqual(actual))
                {
                    Assert.Fail($"time {time}: sounds {string.Join(",", expected)} != {string.Join(",", actual)}");
                }
                sounds += expected.Count(p => p);
                lastSounds = expected;
                for (int i = 0; i < allMarks.Length; i++)
                {
                    if (allMarks[i].Hidden != nearMarks[i].Hidden || allMarks[i].IsActive != nearMarks[i].IsActive)
                    {
                        Assert.Fail($"time {time}: mark {i} ({allMarks[i].Time}, {allMarks[i].Type})");
                    }
                }
                if (frame++ % 300 == 0)
                {
                    AssertSameDrawing(time);
                }
            }
            void Play(float from, float to, float step, float speedScale = 1, float triggerLead = Mark.DefaultTriggerLead)
            {
                for (int i = 0; from + i * step < to; i++)
                {
                    Step(from + i * step, speedScale, triggerLead);
                    maxUpdatedGroups = Math.Max(maxUpdatedGroups, near.UpdatedGroupCount);
                }
            }

            // 144 Hz の画面で再生（音は早めすぎずに鳴らす）。最初はすべてのマークを見る
            Step(0, triggerLead: 0.0035f);
            Play(1 / 144f, 14, 1 / 144f, triggerLead: 0.0035f);
            // そのあとは、時間の近いマークだけを見ている（すべての時間の数は 120 くらい）
            Assert.InRange(maxUpdatedGroups, 1, 40);
            Assert.True(all.UpdatedGroupCount > 100);
            // 再生中にイベントを足す
            events.AddChange(16, new PPDEditorCommon.EventData { DisplayState = DisplayState.Hidden });
            Play(14, 20, 1 / 60f);
            // 速さを変える
            Play(20, 21, 1 / 60f, speedScale: 1.5f);
            // 前に戻る
            Play(3, 8, 1 / 60f);
            // 先に飛んで（長押しの途中）、ばらばらの間隔で進む
            Play(19.9f, 23, 0.037f);
            // 止めている（同じ時間）
            Play(23, 23.01f, 0.002f);
            for (int i = 0; i < 3; i++)
            {
                Step(23);
            }
            // 再生中にマークを足す
            near.AddMark(23.5f, 400, 225, 0, (int)ButtonType.Up, 0, false);
            all.AddMark(23.5f, 400, 225, 0, (int)ButtonType.Up, 0, false);
            GetMarks();
            Play(23, 31.9f, 1 / 144f, triggerLead: 0.0035f);
            Assert.True(sounds > 100, $"sounds {sounds}");

            // 始まりの音を鳴らした長押しを、終わりの前にヒドゥンにする。見えなくなっても、離したときの音は鳴らす
            events.AddChange(29.95f, new PPDEditorCommon.EventData { DisplayState = DisplayState.Hidden });
            Step(31.9f, triggerLead: 0.0035f);
            var hold = nearMarks.Single(m => m.Time == 30);
            Assert.True(hold.Hidden && hold.IsActive);
            var released = false;
            for (int i = 1; 31.9f + i / 144f < 33; i++)
            {
                Step(31.9f + i / 144f, triggerLead: 0.0035f);
                released |= lastSounds[(int)ButtonType.Square];
            }
            Assert.True(released);

            // 見え始めるより前から、長押しの途中に飛ぶ（長押しは見える）
            Play(39, 39.5f, 1 / 60f);
            Assert.False(nearMarks.Single(m => m.Time == 38).Hidden);
            AssertSameDrawing(39.5f);

            // 範囲選択の中の、通り過ぎたマークも同じように描く
            Select(near, 1, ButtonType.Square, 6, ButtonType.L);
            Select(all, 1, ButtonType.Square, 6, ButtonType.L);
            AssertSameDrawing(40);
            Assert.Contains(graphics.Render(nearDrawer), p => GraphicsDevice.Rgb(p) == (255, 0, 0));
        }
    }
}
