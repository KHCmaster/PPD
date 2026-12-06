using PPDEditor;
using PPDEditor.Command.PPDSheet;
using PPDEditor.FlowScript;
using PPDEditor.Models;
using PPDFramework;
using PPDFramework.PPDStructure;
using PPDPlacement;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Xunit;
using EditorUtility = PPDEditor.Utility;

namespace UnitTests.Graphics
{
    /// <summary>
    /// 自動配置で置いたマークの印（AutoPlacementFlag、パラメーター __ap__）のテストです。
    /// 置くと付き、保存され、位置・角度・ボタン・長押しを変えると外れ（元に戻すと戻る）、パラメーターの画面には出ない。
    /// </summary>
    /// <remarks>
    /// マークは画像を持つので、本物のデバイスを使う（EditorMarkEnvironment）。
    /// </remarks>
    [Collection(GraphicsCollection.Name)]
    public sealed class AutoPlacementFlagTests(GraphicsDevice graphics) : IDisposable
    {
        const string Key = AutoPlacementFlag.Key;
        static readonly AutoPlacementSettings settings = new(120, 20, 1, 1, true, false, false, true, true, true);

        readonly EditorMarkEnvironment environment = new(graphics);
        uint lastID = 100;

        public void Dispose()
        {
            environment.Dispose();
        }

        PPDSheet Sheet() => new() { GetVisibleRows = () => [.. Enumerable.Range(0, 10)], NextID = () => ++lastID };

        static void Select(PPDSheet sheet, float start, ButtonType firstRow, float end, ButtonType lastRow)
        {
            sheet.RecStart = new CustomPoint(start, (int)firstRow);
            sheet.RecEnd = new CustomPoint(end, (int)lastRow);
        }

        // 自動配置で置いたのと同じ、印の付いたマーク
        static Mark Placed(PPDSheet sheet, float time, ButtonType type, float x = 400, float y = 225, float angle = 0)
        {
            return sheet.AddMark(time, x, y, angle, (int)type, sheet.NextID(), [new(Key, "v17")], false);
        }

        static ExMark PlacedHold(PPDSheet sheet, float time, float endTime, ButtonType type)
        {
            return (ExMark)sheet.AddExMark(time, endTime, 400, 225, 0, (int)type, sheet.NextID(), [new(Key, "v17")], false);
        }

        [Fact]
        public void AddNotes_FlagsThePlacedMarksAndTheFlagIsSaved()
        {
            var sheet = Sheet();
            (float, float?)[] timings = [(1, null), (2, 3)];
            var request = AutoPlacement.CreateRequest(timings, settings, []);
            NoteOutput[] notes =
            [
                new() { Time = 1, Kind = (int)ButtonType.Circle, EndTime = 1, X = 100, Y = 200 },
                new() { Time = 2, Kind = (int)ButtonType.Cross, Hold = true, EndTime = 3, X = 300, Y = 200 },
            ];

            var placed = AutoPlacement.AddNotes(sheet, notes, request, timings);

            // 値は配っているモデルの版。パラメーターは ID のあるマークにしか保存されないので、ID も付く
            Assert.Equal(2, placed.Count);
            Assert.All(placed, m => Assert.Equal(PlacementModelFile.Default.Version, m[Key]));
            Assert.Equal("v17", PlacementModelFile.Default.Version);
            Assert.All(placed, m => Assert.NotEqual(0u, m.ID));
            Assert.Equal(placed.Count, placed.Select(m => m.ID).Distinct().Count());

            // 譜面に保存して読み直しても残る
            using var stream = new MemoryStream();
            PPDWriter.Write(stream, sheet.GetSortedDataAsMarkData());
            stream.Position = 0;
            var read = PPDReader.Read(stream);
            Assert.Equal(2, read.Length);
            Assert.All(read, m => Assert.Contains(new KeyValuePair<string, string>(Key, "v17"), m.Parameters));

            // 版を指定したとき
            sheet.Undo();
            var other = AutoPlacement.AddNotes(sheet, notes, request, timings, version: "test");
            Assert.All(other, m => Assert.Equal("test", m[Key]));
        }

        [Fact]
        public void MovingRotatingAndChangingTheButton_RemoveTheFlag()
        {
            var sheet = Sheet();
            var mark = Placed(sheet, 1, ButtonType.Circle);
            var other = Placed(sheet, 2, ButtonType.Circle);
            sheet.ClearHistory();

            Assert.True(sheet.MoveMark(mark, new Vector2(100, 100)));
            Assert.Null(mark[Key]);
            Assert.Equal("v17", other[Key]);
            // 元に戻すと印も戻り、やり直すとまた外れる
            sheet.Undo();
            Assert.Equal("v17", mark[Key]);
            sheet.Redo();
            Assert.Null(mark[Key]);
            sheet.Undo();

            Assert.True(sheet.RotateMark(mark, 1));
            Assert.Null(mark[Key]);
            sheet.Undo();
            Assert.Equal("v17", mark[Key]);

            Assert.True(sheet.ChangeMarkType(mark, (int)ButtonType.Cross));
            Assert.Null(mark[Key]);
            sheet.Undo();
            Assert.Equal("v17", mark[Key]);

            // キーボードで動かす
            sheet.FocusedMark = [(int)ButtonType.Circle, 0];
            Assert.True(sheet.MoveMark(10, PPDSheet.Direction.Right));
            Assert.Null(mark[Key]);
            sheet.Undo();
            Assert.Equal("v17", mark[Key]);
            Assert.Equal("v17", other[Key]);
        }

        [Fact]
        public void MouseDrag_KeepsTheFlagOnlyWhenTheMarkIsBackWhereItWas()
        {
            var sheet = Sheet();
            var mark = Placed(sheet, 1, ButtonType.Circle);
            sheet.ClearHistory();
            sheet.FocusedMark = [(int)ButtonType.Circle, 0];

            // ドラッグの間は同じコマンドを続けて実行する
            sheet.MoveMark(new Vortice.Mathematics.Int2(100, 200), 0, false, false, false);
            Assert.Null(mark[Key]);
            sheet.MoveMark(new Vortice.Mathematics.Int2(400, 225), 0, false, false, false);
            Assert.Equal("v17", mark[Key]);
            sheet.MoveMark(new Vortice.Mathematics.Int2(300, 225), 0, false, false, false);
            Assert.Null(mark[Key]);
            sheet.Undo();
            Assert.Equal((new Vector2(400, 225), "v17"), (mark.Position, mark[Key]));

            sheet.MoveMark(new Vortice.Mathematics.Int2(400, 125), 1, false, false, false);
            Assert.Null(mark[Key]);
            sheet.Undo();
            Assert.Equal("v17", mark[Key]);
        }

        [Fact]
        public void OperationsOnTheArea_RemoveTheFlag()
        {
            var sheet = Sheet();
            Mark[] marks = [Placed(sheet, 1, ButtonType.Circle), Placed(sheet, 2, ButtonType.Circle), Placed(sheet, 3, ButtonType.Cross)];
            sheet.ClearHistory();
            sheet.FocusedMark = [-1, -1];
            Select(sheet, 0, ButtonType.Circle, 2.5f, ButtonType.Circle);

            void AssertOnlyFirstTwoChanged()
            {
                Assert.Null(marks[0][Key]);
                Assert.Null(marks[1][Key]);
                Assert.Equal("v17", marks[2][Key]);
                sheet.Undo();
                Assert.All(marks, m => Assert.Equal("v17", m[Key]));
            }

            // 範囲の角度をまとめて変える
            sheet.MoveMark(new Vortice.Mathematics.Int2(400, 125), 1, false, false, false);
            AssertOnlyFirstTwoChanged();
            // 図形に合わせる
            sheet.ApplyTrans([new Vector2(150, 100), new Vector2(160, 100)], [new Vector2(-1, 0), new Vector2(-1, 0)], true);
            AssertOnlyFirstTwoChanged();
            // 保存した位置と角度を当てはめる
            Assert.True(sheet.SetData([new(10, 10), new(20, 20)], [0.1f, 0.2f], false, 1, true));
            AssertOnlyFirstTwoChanged();
            sheet.RecStart = new CustomPoint(-1, -1);
            sheet.FocusedMark = [(int)ButtonType.Circle, 0];
            Assert.True(sheet.SetData([new(10, 10), new(20, 20)], [0.1f, 0.2f], false, 0, false));
            AssertOnlyFirstTwoChanged();

            // 行を入れ替えると、両方の行のマークのボタンが変わる
            sheet.Swap(ButtonType.Circle, ButtonType.Cross);
            Assert.All(marks, m => Assert.Null(m[Key]));
            sheet.Undo();
            Assert.All(marks, m => Assert.Equal("v17", m[Key]));
        }

        [Fact]
        public void ChangingOnlyTheTimingOrCopying_KeepsTheFlag()
        {
            var sheet = Sheet();
            var mark = Placed(sheet, 1, ButtonType.Circle);
            var hold = PlacedHold(sheet, 2, 3, ButtonType.Cross);

            sheet.MoveMarkInSame(mark, 1.5f);
            sheet.MoveLine((int)ButtonType.Cross, 0.5f);
            sheet.ForceToNearBar(new Dictionary<Mark, float[]> { [hold] = [3, 4] });
            Assert.Equal("v17", mark[Key]);
            Assert.Equal("v17", hold[Key]);

            // 同じボタンのまま写したものは自動配置のまま。ボタンを変えて写したものは違う
            sheet.FocusedMark = [(int)ButtonType.Circle, 0];
            Assert.True(sheet.CopyMarkInSame(5));
            var copy = sheet.Data[(int)ButtonType.Circle][5];
            Assert.Equal("v17", copy[Key]);
            Assert.NotEqual(0u, copy.ID);
            sheet.FocusedMark = [(int)ButtonType.Circle, 0];
            Assert.True(sheet.CopyMark((int)ButtonType.Square));
            Assert.Null(sheet.Data[(int)ButtonType.Square][1.5f][Key]);
            Assert.Equal("v17", mark[Key]);
        }

        [Fact]
        public void FusingAndSplittingHolds_RemoveTheFlag()
        {
            var sheet = Sheet();
            var first = Placed(sheet, 1, ButtonType.Circle);
            var second = Placed(sheet, 2, ButtonType.Circle);
            first["p"] = "1";
            sheet.ClearHistory();

            Select(sheet, 0, ButtonType.Circle, 3, ButtonType.Circle);
            Assert.True(sheet.FusionMarks());
            var fused = Assert.IsType<ExMark>(Assert.Single(sheet.Data[(int)ButtonType.Circle].Values));
            // ほかのパラメーターは残す
            Assert.Null(fused[Key]);
            Assert.Equal("1", fused["p"]);
            sheet.Undo();
            Assert.All([first, second], m => Assert.Equal("v17", m[Key]));

            var hold = PlacedHold(sheet, 5, 6, ButtonType.Cross);
            sheet.RecStart = new CustomPoint(-1, -1);
            sheet.FocusedMark = [(int)ButtonType.Cross, 0];
            Assert.True(sheet.DeFusionExMark());
            Assert.All(sheet.Data[(int)ButtonType.Cross].Values, m => Assert.Null(m[Key]));
            sheet.Undo();
            Assert.Equal("v17", hold[Key]);
        }

        [Fact]
        public void TheFlag_IsHiddenFromTheParameterEditorAndScripts()
        {
            using var folder = new TempFolder(setCurrentDirectory: true);
            AppFiles.CopyTo("PPDEditor", folder);
            var sheet = Sheet();
            var mark = Placed(sheet, 1, ButtonType.Circle);
            var plain = Placed(sheet, 2, ButtonType.Circle);
            mark["p"] = "1";
            sheet.ClearHistory();

            var common = EditorUtility.GetCommonParameters([mark], out var keys);
            Assert.Equal(["p"], common.Keys);
            Assert.Equal(["p"], keys);
            Assert.Empty(EditorUtility.GetCommonParameters([plain]));
            var info = new EditorMarkInfo(mark, null);
            Assert.Equal(new object[] { "p" }, info.Parameters.Keys);

            // 印だけのマークの ID を外すときは聞かない（ID がないと印は保存できないので、印も外す）
            sheet.FocusedMark = [(int)ButtonType.Circle, 1];
            var asked = false;
            sheet.UnassignID(() => asked = true);
            Assert.False(asked);
            Assert.Equal(0u, plain.ID);
            Assert.Null(plain[Key]);
            sheet.Undo();
            Assert.Equal("v17", plain[Key]);
            Assert.NotEqual(0u, plain.ID);
            // ほかのパラメーターがあれば聞く
            sheet.FocusedMark = [(int)ButtonType.Circle, 0];
            sheet.UnassignID(() => asked = true);
            Assert.True(asked);
            Assert.Empty(mark.Parameters);
        }
    }
}
