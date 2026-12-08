using PPDEditor.Mcp;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Xunit;

namespace UnitTests.PPDEditor
{
    /// <summary>
    /// レイヤーのファイル（layers_export、layers_import）の読み書きと検証のテストです。
    /// </summary>
    public sealed class McpLayerFileTests
    {
        static readonly ChartMark[] sample =
        [
            new(MarkType.Circle, 0.42f, null, 400, 225, 0, 0, null),
            new(MarkType.Cross, 1.2f, 2.0333333f, 123.456f, 78.9f, 1.2345678f, 17, [new("speed", "1.5"), new("名前", "値 \"引用\"")]),
            new(MarkType.Square, 1.2f, null, 0, 450, (float)(Math.PI * 1.5), 0, null),
            new(MarkType.L, 47.123456f, null, 800, 0, 6.2831f, 4294967295, null),
        ];

        static LayerFileDocument RoundTrip(LayerFileDocument document, out string text)
        {
            using var stream = new MemoryStream();
            LayerFile.Write(stream, document);
            var bytes = stream.ToArray();
            text = Encoding.UTF8.GetString(bytes);
            Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
            Assert.DoesNotContain("\r", text);
            stream.Position = 0;
            return LayerFile.Read(stream);
        }

        static LayerFileDocument Parse(string json)
        {
            return LayerFile.Read(new MemoryStream(Encoding.UTF8.GetBytes(json)));
        }

        static void AssertSame(ChartMark[] expected, ChartMark[] actual)
        {
            Assert.Equal(expected.Length, actual.Length);
            for (int i = 0; i < expected.Length; i++)
            {
                Assert.Equal(expected[i].Type, actual[i].Type);
                // 値がそのまま戻る（float のまま比べる）
                Assert.Equal(expected[i].Time, actual[i].Time);
                Assert.Equal(expected[i].EndTime, actual[i].EndTime);
                Assert.Equal(expected[i].X, actual[i].X);
                Assert.Equal(expected[i].Y, actual[i].Y);
                Assert.Equal(expected[i].Rotation, actual[i].Rotation);
                Assert.Equal(expected[i].Id, actual[i].Id);
                Assert.Equal(expected[i].Parameters ?? [], actual[i].Parameters ?? []);
            }
        }

        [Fact]
        public void WriteAndRead_Seconds_GivesBackTheSameMarks()
        {
            var settings = new LayerFileSettings { Name = "レイヤー", Bpm = 147.3, FirstBeat = 0.3, BeatsPerBar = 4, Grid = GridDivision.Sixteenth, DisplayWidth = 240, Color = "#FF0000" };
            var document = LayerFile.Create(settings, TimeMode.Seconds, null, sample);
            var read = RoundTrip(document, out var text);

            AssertSame(sample, LayerFile.ToChartMarks(read, null));
            Assert.Equal("レイヤー", read.Layer.Name);
            Assert.Equal(GridDivision.Sixteenth, read.Layer.Grid);
            Assert.Null(read.Scope);
            // 短い数字で、マークは 1 行に 1 つ
            var lines = text.Split('\n');
            Assert.Equal("{", lines[0]);
            Assert.Equal("  \"format\": \"ppdeditor-layer\",", lines[1]);
            Assert.Contains("\"grid\":\"16th\"", text);
            Assert.Contains("    {\"type\":\"Circle\",\"time\":0.42,\"x\":400,\"y\":225,\"angle\":0},", lines);
            Assert.Contains("\"time\":1.2,\"endTime\":2.0333333,", text);
            Assert.Contains("\"angle\":270", text);
            Assert.Contains("\"名前\":\"値 \\\"引用\\\"\"", text);
            Assert.Equal(sample.Length, lines.Count(l => l.StartsWith("    {\"type\"", StringComparison.Ordinal)));
        }

        [Fact]
        public void WriteAndRead_Beats_GivesBackTheSameMarksAndWholeBeats()
        {
            const float bpm = 147.3f;
            const float bpmOffset = 23.456f;
            var firstBeat = LayerFile.FirstBeatOf(bpm, bpmOffset);
            // 読み直した firstBeat から、同じ BPM のずれになる
            Assert.Equal(bpmOffset, (float)global::PPDEditor.Automation.TimingService.ToBpmOffset(firstBeat, bpm));
            var grid = BeatGrid.OfEditor(bpm, firstBeat);
            Assert.Equal(global::PPDEditor.Automation.TimingService.GetOffsetSeconds(bpm, bpmOffset), grid.FirstBeat);
            ChartMark[] marks =
            [
                new(MarkType.Circle, (float)grid.ToSeconds(16), (float)grid.ToSeconds(18.5), 400, 225, 0, 0, null),
                new(MarkType.Up, (float)grid.ToSeconds(16.25), null, 100, 100, 0.5f, 0, null),
                new(MarkType.Up, 12.345678f, null, 100, 100, 0.5f, 0, null),
            ];
            var settings = new LayerFileSettings { Bpm = LayerFile.Shortest(bpm, v => (float)v == bpm), FirstBeat = firstBeat };
            var scope = new LayerFileScope { From = 0, To = 64, Types = [MarkType.Circle, MarkType.Up] };
            var read = RoundTrip(LayerFile.Create(settings, TimeMode.Beats, scope, marks), out var text);

            Assert.Equal(TimeMode.Beats, read.TimeMode);
            Assert.Contains("\"bpm\":147.3,", text);
            Assert.Contains("\"time\":16,\"endTime\":18.5,", text);
            Assert.Contains("\"time\":16.25,", text);
            Assert.Contains("\"scope\": {\"from\":0,\"to\":64,\"types\":[\"Circle\",\"Up\"]}", text);
            AssertSame(marks, LayerFile.ToChartMarks(read, BeatGrid.OfEditor(read.Layer.Bpm.Value, read.Layer.FirstBeat.Value)));
            var (from, to, types) = LayerFile.ScopeSeconds(read, grid);
            Assert.Equal(firstBeat, from.Value, 9);
            Assert.Equal(grid.ToSeconds(64), to.Value, 9);
            Assert.Equal([MarkType.Circle, MarkType.Up], types);
        }

        [Fact]
        public void Read_Defaults_AreTheSameAsMarksAdd()
        {
            var document = Parse("""{"format":"ppdeditor-layer","version":1,"marks":[{"type":"Triangle","time":3}]}""");
            var mark = Assert.Single(LayerFile.ToChartMarks(document, null));
            Assert.Equal(TimeMode.Seconds, document.TimeMode);
            Assert.Equal(new ChartMark(MarkType.Triangle, 3, null, 400, 225, 0, 0, null), mark);
        }

        [Theory]
        // JSON でない、名前の書き間違い、ない値
        [InlineData("""{"format":"ppdeditor-layer","version":1,"marks":[""", "McpLayerFileInvalid")]
        [InlineData("""{"format":"ppdeditor-layer","version":1,"marks":[{"type":"Circle","time":1,"endTim":2}]}""", "McpLayerFileInvalid")]
        [InlineData("""{"format":"ppdeditor-layer","version":1}""", "McpLayerFileInvalid")]
        [InlineData("""{"format":"ppdeditor-layer","version":1,"marks":[{"type":"Star","time":1}]}""", "McpLayerFileInvalid")]
        [InlineData("""{"format":"ppdeditor-layer","version":1,"marks":[{"type":"Circle"}]}""", "McpMarkFieldsRequired")]
        // 別の形
        [InlineData("""{"format":"ppdeditor-layer","version":2,"marks":[]}""", "McpLayerFileVersion")]
        [InlineData("""{"format":"other","version":1,"marks":[]}""", "McpLayerFileVersion")]
        // 値
        [InlineData("""{"format":"ppdeditor-layer","version":1,"marks":[{"type":"Circle","time":2,"endTime":2}]}""", "McpInvalidEndTime")]
        [InlineData("""{"format":"ppdeditor-layer","version":1,"layer":{"bpm":0},"marks":[]}""", "McpInvalidBpm")]
        [InlineData("""{"format":"ppdeditor-layer","version":1,"scope":{"from":5,"to":1},"marks":[]}""", "McpInvalidRange")]
        [InlineData("""{"format":"ppdeditor-layer","version":1,"scope":{"types":[]},"marks":[]}""", "McpLayerFileInvalid")]
        [InlineData("""{"format":"ppdeditor-layer","version":1,"marks":[{"type":"Circle","time":1,"parameters":{"":"x"}}]}""", "McpLayerFileInvalid")]
        // 自動配置の印はエディターだけが付ける
        [InlineData("""{"format":"ppdeditor-layer","version":1,"marks":[{"type":"Circle","time":1,"parameters":{"__ap__":"v17"}}]}""", "McpReservedParameter")]
        // 範囲の外
        [InlineData("""{"format":"ppdeditor-layer","version":1,"scope":{"from":1,"to":2},"marks":[{"type":"Circle","time":2.5}]}""", "McpLayerFileOutsideScope")]
        [InlineData("""{"format":"ppdeditor-layer","version":1,"scope":{"types":["Cross"]},"marks":[{"type":"Circle","time":1}]}""", "McpLayerFileOutsideScope")]
        public void Read_InvalidFile_IsInvalidArgument(string json, string key)
        {
            var error = Assert.Throws<McpToolException>(() => Parse(json));
            Assert.Equal(ErrorCodes.InvalidArgument, error.Code);
            var template = McpToolException.Text(key);
            var prefix = template[..template.IndexOfAny(['{', '('])];
            Assert.StartsWith(prefix, error.Message);
        }

        /// <summary>
        /// 自動配置の印は autoPlaced に書き、パラメーターには書きません。読み込むときは autoPlaced を使いません。
        /// </summary>
        [Fact]
        public void WriteAndRead_AutoPlaced_IsWrittenButNotRead()
        {
            ChartMark[] marks =
            [
                new(MarkType.Circle, 1, null, 400, 225, 0, 5, [new("speed", "2")], "v17"),
                new(MarkType.Cross, 2, null, 400, 225, 0, 0, null),
            ];
            var read = RoundTrip(LayerFile.Create(new LayerFileSettings(), TimeMode.Seconds, null, marks), out var text);

            Assert.Contains("\"parameters\":{\"speed\":\"2\"},\"autoPlaced\":\"v17\"}", text);
            Assert.Equal("v17", read.Marks[0].AutoPlaced);
            Assert.Null(read.Marks[1].AutoPlaced);
            var chartMarks = LayerFile.ToChartMarks(read, null);
            Assert.All(chartMarks, m => Assert.Null(m.AutoPlaced));
            Assert.Equal(new KeyValuePair<string, string>[] { new("speed", "2") }, chartMarks[0].Parameters);
        }

        [Fact]
        public void Read_BrokenJson_TellsTheLine()
        {
            var error = Assert.Throws<McpToolException>(() => Parse("{\n\"format\": \"ppdeditor-layer\",\n\"version\": 1,\n\"marks\": [\n{\"type\": \"Circle\", \"time\": 1,}\n]}"));
            var details = JsonSerializer.SerializeToElement(error.Details);
            Assert.Equal(5, details.GetProperty("line").GetInt64());
        }

        [Theory]
        // 同じ時間、ホールドの中、ホールドの終わりちょうど
        [InlineData(1.0, null, 1.0, null)]
        [InlineData(1.0, 2.0, 1.5, null)]
        [InlineData(1.0, 2.0, 2.0, null)]
        [InlineData(1.5, null, 1.0, 2.0)]
        public void ToChartMarks_Overlap_IsInvalidArgument(double time1, double? end1, double time2, double? end2)
        {
            var document = new LayerFileDocument
            {
                Format = LayerFile.FormatName,
                Version = 1,
                Marks = [new LayerFileMark { Type = MarkType.Circle, Time = time1, EndTime = end1 }, new LayerFileMark { Type = MarkType.Circle, Time = time2, EndTime = end2 }],
            };
            LayerFile.Validate(document);
            var error = Assert.Throws<McpToolException>(() => LayerFile.ToChartMarks(document, null));
            Assert.StartsWith(McpToolException.Text("McpLayerFileOverlap")[..6], error.Message);
        }

        [Fact]
        public void ToChartMarks_OtherTypeOrAfterHold_IsAllowed()
        {
            var document = Parse("""{"format":"ppdeditor-layer","version":1,"marks":[{"type":"Circle","time":1,"endTime":2},{"type":"Cross","time":1.5},{"type":"Circle","time":2.001}]}""");
            Assert.Equal(3, LayerFile.ToChartMarks(document, null).Length);
        }

        [Fact]
        public void ToChartMarks_BeatsBeforeTheSong_IsInvalidArgument()
        {
            var document = Parse("""{"format":"ppdeditor-layer","version":1,"timeMode":"beats","layer":{"bpm":120,"firstBeat":0.5},"marks":[{"type":"Circle","time":-2}]}""");
            var error = Assert.Throws<McpToolException>(() => LayerFile.ToChartMarks(document, new BeatGrid(120, 0.5)));
            Assert.Equal(McpToolException.Text("McpNegativeTime"), error.Message);
        }

        [Fact]
        public void InScope_UsesTheTolerance()
        {
            Assert.True(LayerFile.InScope(MarkType.Circle, 0.99995, 1, 2, null, LayerFile.ScopeToleranceSeconds));
            Assert.False(LayerFile.InScope(MarkType.Circle, 0.9998, 1, 2, null, LayerFile.ScopeToleranceSeconds));
            Assert.True(LayerFile.InScope(MarkType.Circle, 5, null, null, null, 0));
            Assert.False(LayerFile.InScope(MarkType.Circle, 5, null, null, [MarkType.Cross], 0));
        }

        /// <summary>
        /// スキーマ（Mcp/Schemas/LayerFile.schema.json）が、読み書きする型と合っていることを確かめます。
        /// </summary>
        [Fact]
        public void Schema_MatchesTheTypes()
        {
            using var schema = JsonDocument.Parse(LayerFile.Schema);
            var root = schema.RootElement;
            var definitions = root.GetProperty("$defs");
            AssertProperties(typeof(LayerFileDocument), root);
            AssertProperties(typeof(LayerFileSettings), definitions.GetProperty("layer"));
            AssertProperties(typeof(LayerFileScope), definitions.GetProperty("scope"));
            AssertProperties(typeof(LayerFileMark), definitions.GetProperty("mark"));
            Assert.Equal(LayerFile.FormatName, root.GetProperty("properties").GetProperty("format").GetProperty("const").GetString());
            Assert.Equal(LayerFile.CurrentVersion, root.GetProperty("properties").GetProperty("version").GetProperty("const").GetInt32());
            Assert.Equal(LayerFile.MaxMarks, root.GetProperty("properties").GetProperty("marks").GetProperty("maxItems").GetInt32());
            Assert.Equal(Enum.GetNames<MarkType>(), Strings(definitions.GetProperty("markType").GetProperty("enum")));
            Assert.Equal(EnumNames<GridDivision>(), Strings(definitions.GetProperty("layer").GetProperty("properties").GetProperty("grid").GetProperty("enum")));
            Assert.Equal(EnumNames<TimeMode>(), Strings(root.GetProperty("properties").GetProperty("timeMode").GetProperty("enum")));
            Assert.Equal(["type", "time"], Strings(definitions.GetProperty("mark").GetProperty("required")));
        }

        static void AssertProperties(Type type, JsonElement schema)
        {
            var expected = type.GetProperties().Select(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name)).Order().ToArray();
            var actual = schema.GetProperty("properties").EnumerateObject().Select(p => p.Name).Order().ToArray();
            Assert.Equal(expected, actual);
            Assert.False(schema.GetProperty("additionalProperties").GetBoolean());
            var required = type.GetProperties().Where(p => p.GetCustomAttribute<JsonRequiredAttribute>() != null).Select(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name)).Order();
            var schemaRequired = schema.TryGetProperty("required", out var list) ? Strings(list).Order() : Enumerable.Empty<string>();
            if (type != typeof(LayerFileMark))
            {
                Assert.Equal(required, schemaRequired);
            }
        }

        static string[] Strings(JsonElement array)
        {
            return [.. array.EnumerateArray().Select(e => e.GetString())];
        }

        static string[] EnumNames<T>() where T : struct, Enum
        {
            return [.. typeof(T).GetFields(BindingFlags.Public | BindingFlags.Static).Select(f => f.GetCustomAttribute<JsonStringEnumMemberNameAttribute>()?.Name ?? f.Name)];
        }
    }
}
