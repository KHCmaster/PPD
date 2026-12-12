using PPDEditor;
using PPDEditor.Command.PPDSheet;
using PPDEditor.Mcp;
using PPDFramework;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace UnitTests.Graphics
{
    /// <summary>
    /// MCP での自動配置の印（AutoPlacementFlag、パラメーター __ap__）の扱いのテストです。
    /// 印はパラメーターには見せず autoPlaced で見せ、MCP からは書けず、置き直すマークではボタンか長押しかどうかが変わると外れる。
    /// </summary>
    /// <remarks>
    /// マークは画像を持つので、本物のデバイスを使う（EditorMarkEnvironment）。
    /// </remarks>
    [Collection(GraphicsCollection.Name)]
    public sealed class McpAutoPlacementFlagTests(GraphicsDevice graphics) : IDisposable
    {
        const string Key = AutoPlacementFlag.Key;

        readonly EditorMarkEnvironment environment = new(graphics);
        uint lastID = 100;

        public void Dispose()
        {
            environment.Dispose();
        }

        PPDSheet Sheet() => new() { GetVisibleRows = () => [.. Enumerable.Range(0, 10)], NextID = () => ++lastID };

        static Mark Placed(PPDSheet sheet, float time, ButtonType type)
        {
            return sheet.AddMark(time, 400, 225, 0, (int)type, sheet.NextID(), [new(Key, "v17"), new("speed", "2")], false);
        }

        static ExMark PlacedHold(PPDSheet sheet, float time, float endTime, ButtonType type)
        {
            return (ExMark)sheet.AddExMark(time, endTime, 400, 225, 0, (int)type, sheet.NextID(), [new(Key, "v17"), new("speed", "2")], false);
        }

        [Fact]
        public void ToDtoAndToRow_ShowTheFlagAsAutoPlacedNotAsAParameter()
        {
            var sheet = Sheet();
            var placed = Placed(sheet, 1, ButtonType.Circle);
            var manual = sheet.AddMark(2, 400, 225, 0, (int)ButtonType.Circle, sheet.NextID(), [new("speed", "2")], false);

            var dto = Refs.ToDto(placed, true);
            Assert.Equal("v17", dto.AutoPlaced);
            Assert.Equal(new Dictionary<string, string> { ["speed"] = "2" }, dto.Parameters);
            Assert.Null(Refs.ToDto(manual, true).AutoPlaced);
            Assert.Null(Refs.ToDto(placed, false).Parameters);

            var row = Refs.ToRow(placed, true);
            Assert.Equal(Refs.RowColumns.Length + 1, row.Length);
            Assert.Equal("v17", row[Array.IndexOf(Refs.RowColumns, "autoPlaced")]);
            Assert.Equal(new Dictionary<string, string> { ["speed"] = "2" }, row[^1]);
            Assert.Null(Refs.ToRow(manual, false)[Array.IndexOf(Refs.RowColumns, "autoPlaced")]);
        }

        [Fact]
        public void CheckParameterKey_OnlyTheFlagIsInvalidArgument()
        {
            var error = Assert.Throws<McpToolException>(() => Refs.CheckParameterKey(Key));
            Assert.Equal(ErrorCodes.InvalidArgument, error.Code);
            Assert.Equal(string.Format(McpToolException.Text("McpReservedParameter"), Key), error.Message);

            Refs.CheckParameterKey("speed");
        }

        [Fact]
        public void ParametersWhenReplaced_KeepsTheFlagOnlyWhenTheButtonAndHoldStayTheSame()
        {
            var sheet = Sheet();
            var mark = Placed(sheet, 1, ButtonType.Circle);
            var hold = PlacedHold(sheet, 2, 3, ButtonType.Cross);

            // 時間か長さだけを変えるとき（置き直しても同じボタンの同じ形）は残す
            Assert.Contains(new KeyValuePair<string, string>(Key, "v17"), Refs.ParametersWhenReplaced(mark, (int)ButtonType.Circle, false));
            Assert.Contains(new KeyValuePair<string, string>(Key, "v17"), Refs.ParametersWhenReplaced(hold, (int)ButtonType.Cross, true));

            // 長押しにする、長押しをやめる、ボタンを変えるときは外す。ほかのパラメーターは残す
            KeyValuePair<string, string>[] withoutFlag = [new("speed", "2")];
            Assert.Equal(withoutFlag, Refs.ParametersWhenReplaced(mark, (int)ButtonType.Circle, true));
            Assert.Equal(withoutFlag, Refs.ParametersWhenReplaced(hold, (int)ButtonType.Cross, false));
            Assert.Equal(withoutFlag, Refs.ParametersWhenReplaced(mark, (int)ButtonType.Square, false));
            Assert.Equal(withoutFlag, Refs.ParametersWhenReplaced(hold, (int)ButtonType.Square, true));
        }
    }
}
