using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PPDEditor.Mcp
{
    /// <summary>
    /// レイヤーのファイル（layers_export と layers_import）の中身です。形は Mcp/Schemas/LayerFile.schema.json です。
    /// </summary>
    internal sealed class LayerFileDocument
    {
        [JsonRequired]
        public string Format { get; set; }

        [JsonRequired]
        public int Version { get; set; }

        public TimeMode TimeMode { get; set; }

        public LayerFileSettings Layer { get; set; }

        public LayerFileScope Scope { get; set; }

        [JsonRequired]
        public LayerFileMark[] Marks { get; set; }
    }

    /// <summary>
    /// レイヤーの設定です（書いていないものは変えない）。
    /// </summary>
    internal sealed class LayerFileSettings
    {
        public string Name { get; set; }

        public double? Bpm { get; set; }

        public double? FirstBeat { get; set; }

        public int? BeatsPerBar { get; set; }

        public GridDivision? Grid { get; set; }

        public int? DisplayWidth { get; set; }

        public string Color { get; set; }
    }

    /// <summary>
    /// ファイルが持つマークの範囲です（始まりの時間と種類）。置き換えるときは、レイヤーのこの範囲のマークを消してから置く。
    /// </summary>
    internal sealed class LayerFileScope
    {
        public double? From { get; set; }

        public double? To { get; set; }

        public MarkType[] Types { get; set; }
    }

    /// <summary>
    /// ファイルのマークです。
    /// </summary>
    internal sealed class LayerFileMark
    {
        public MarkType? Type { get; set; }

        public double? Time { get; set; }

        public double? EndTime { get; set; }

        public double? X { get; set; }

        public double? Y { get; set; }

        public double? Angle { get; set; }

        public uint? Id { get; set; }

        public Dictionary<string, string> Parameters { get; set; }

        /// <summary>
        /// 自動配置で置いたままのマークのモデルの版です（書き出すときだけ。読み込むときは使わない）。
        /// </summary>
        public string AutoPlaced { get; set; }
    }

    /// <summary>
    /// エディターのマーク（時間は秒、角度はラジアン）です。
    /// </summary>
    /// <param name="Parameters">パラメーター（自動配置の印は含まない）。</param>
    /// <param name="AutoPlaced">自動配置の印の値（書き出すときだけ）。</param>
    internal readonly record struct ChartMark(MarkType Type, float Time, float? EndTime, float X, float Y, float Rotation, uint Id, KeyValuePair<string, string>[] Parameters,
        string AutoPlaced = null);

    /// <summary>
    /// 拍と秒の変換に使うグリッドです（拍 0 が firstBeat 秒）。
    /// </summary>
    internal readonly record struct BeatGrid(double Bpm, double FirstBeat)
    {
        public double ToSeconds(double beats)
        {
            return beats * 60 / Bpm + FirstBeat;
        }

        public double ToBeats(double seconds)
        {
            return (seconds - FirstBeat) * Bpm / 60;
        }

        /// <summary>
        /// BPM と firstBeat をレイヤーに設定したときの、エディターのグリッドです（BPM と BPM のずれは float で持つので、その値で計算する）。
        /// </summary>
        public static BeatGrid OfEditor(double bpm, double firstBeat)
        {
            var editorBpm = (float)bpm;
            var bpmOffset = (float)Automation.TimingService.ToBpmOffset(firstBeat, editorBpm);
            return new BeatGrid(editorBpm, Automation.TimingService.GetOffsetSeconds(editorBpm, bpmOffset));
        }
    }

    /// <summary>
    /// レイヤーのファイルを読み書きします。
    /// </summary>
    /// <remarks>
    /// 書くときは、読み直すとエディターの値（float）がそのまま戻る、いちばん短い数字にする（時間、角度、firstBeat）。
    /// マークは 1 行に 1 つ書くので、行ごとに読んだり比べたりしやすい。
    /// </remarks>
    internal static class LayerFile
    {
        public const string FormatName = "ppdeditor-layer";
        public const int CurrentVersion = 1;
        public const int MaxMarks = 100_000;
        public const long MaxBytes = 64L * 1024 * 1024;

        /// <summary>
        /// 範囲の境目で、同じとみなす差（秒）です。
        /// </summary>
        public const double ScopeToleranceSeconds = 1e-4;

        const string SchemaResource = "PPDEditor.Mcp.Schemas.LayerFile.schema.json";

        public static JsonSerializerOptions Options { get; } = CreateOptions();

        static string schema;

        private static JsonSerializerOptions CreateOptions()
        {
            var options = new JsonSerializerOptions(McpJson.Options)
            {
                // 名前の書き間違い（endtime など）を黙って無視しない
                UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            };
            options.MakeReadOnly();
            return options;
        }

        /// <summary>
        /// ファイルの形（JSON Schema）です。
        /// </summary>
        public static string Schema
        {
            get
            {
                if (schema == null)
                {
                    using var stream = typeof(LayerFile).Assembly.GetManifestResourceStream(SchemaResource)
                        ?? throw new InvalidOperationException("The layer file schema is not embedded.");
                    using var reader = new StreamReader(stream, Encoding.UTF8);
                    schema = reader.ReadToEnd();
                }
                return schema;
            }
        }

        #region 書く

        /// <summary>
        /// エディターのマークから、ファイルの中身を作ります。
        /// </summary>
        /// <param name="settings">レイヤーの設定。拍で書くときは bpm と firstBeat がいる。</param>
        /// <param name="scope">範囲（<paramref name="timeMode"/> の単位）。null ならレイヤー全体。</param>
        /// <param name="marks">マーク（時間の順）。</param>
        public static LayerFileDocument Create(LayerFileSettings settings, TimeMode timeMode, LayerFileScope scope, IEnumerable<ChartMark> marks)
        {
            BeatGrid? grid = null;
            if (timeMode == TimeMode.Beats)
            {
                if (settings?.Bpm is not double bpm || settings.FirstBeat is not double firstBeat)
                {
                    throw new ArgumentException("bpm and firstBeat are needed to write beats.", nameof(settings));
                }
                grid = BeatGrid.OfEditor(bpm, firstBeat);
            }
            return new LayerFileDocument
            {
                Format = FormatName,
                Version = CurrentVersion,
                TimeMode = timeMode,
                Layer = settings,
                Scope = scope,
                Marks = [.. marks.Select(mark => ToFileMark(mark, grid))],
            };
        }

        private static LayerFileMark ToFileMark(ChartMark mark, BeatGrid? grid)
        {
            return new LayerFileMark
            {
                Type = mark.Type,
                Time = TimeText(mark.Time, grid),
                EndTime = mark.EndTime is float endTime ? TimeText(endTime, grid) : null,
                X = Shortest(mark.X, value => (float)value == mark.X),
                Y = Shortest(mark.Y, value => (float)value == mark.Y),
                Angle = Shortest(mark.Rotation * 180.0 / Math.PI, value => Refs.ToRadians(value) == mark.Rotation),
                Id = mark.Id == 0 ? null : mark.Id,
                Parameters = mark.Parameters == null || mark.Parameters.Length == 0 ? null : mark.Parameters.ToDictionary(p => p.Key, p => p.Value),
                AutoPlaced = mark.AutoPlaced,
            };
        }

        // 読み直すと同じ float の時間（秒）になる、短い秒か拍
        private static double TimeText(float seconds, BeatGrid? grid)
        {
            if (grid is BeatGrid g)
            {
                return Shortest(g.ToBeats(seconds), value => (float)g.ToSeconds(value) == seconds);
            }
            return Shortest(seconds, value => (float)value == seconds);
        }

        /// <summary>
        /// レイヤーの BPM のずれから、読み直すと同じ BPM のずれになる、短い firstBeat（秒）を返します。
        /// </summary>
        public static double FirstBeatOf(float bpm, float bpmOffset)
        {
            var seconds = Automation.TimingService.GetOffsetSeconds(bpm, bpmOffset);
            return Shortest(seconds, value => (float)Automation.TimingService.ToBpmOffset(value, bpm) == bpmOffset);
        }

        /// <summary>
        /// 小数点以下を少しずつ増やして、<paramref name="reproduces"/> を満たすいちばん短い数を返します（なければそのまま）。
        /// </summary>
        public static double Shortest(double value, Func<double, bool> reproduces)
        {
            for (int digits = 0; digits <= 15; digits++)
            {
                var rounded = Math.Round(value, digits);
                if (reproduces(rounded))
                {
                    return rounded;
                }
            }
            return value;
        }

        /// <summary>
        /// ファイルに書きます（UTF-8、BOM なし、改行は LF、マークは 1 行に 1 つ）。
        /// </summary>
        public static void Write(Stream stream, LayerFileDocument document)
        {
            using var writer = new StreamWriter(stream, new UTF8Encoding(false), 65536, leaveOpen: true) { NewLine = "\n" };
            writer.Write("{\n");
            writer.Write("  \"format\": " + JsonSerializer.Serialize(document.Format, Options) + ",\n");
            writer.Write("  \"version\": " + document.Version.ToString(CultureInfo.InvariantCulture) + ",\n");
            writer.Write("  \"timeMode\": " + JsonSerializer.Serialize(document.TimeMode, Options) + ",\n");
            if (document.Layer != null)
            {
                writer.Write("  \"layer\": " + JsonSerializer.Serialize(document.Layer, Options) + ",\n");
            }
            if (document.Scope != null)
            {
                writer.Write("  \"scope\": " + JsonSerializer.Serialize(document.Scope, Options) + ",\n");
            }
            writer.Write("  \"marks\": [");
            for (int i = 0; i < document.Marks.Length; i++)
            {
                writer.Write(i == 0 ? "\n    " : ",\n    ");
                writer.Write(JsonSerializer.Serialize(document.Marks[i], Options));
            }
            writer.Write(document.Marks.Length == 0 ? "]\n}\n" : "\n  ]\n}\n");
        }

        #endregion

        #region 読む

        /// <summary>
        /// ファイルを読みます（形の検証もする）。
        /// </summary>
        public static LayerFileDocument Read(Stream stream)
        {
            LayerFileDocument document;
            try
            {
                document = JsonSerializer.Deserialize<LayerFileDocument>(stream, Options);
            }
            catch (JsonException e)
            {
                var line = e.LineNumber is long number ? number + 1 : (long?)null;
                throw McpToolException.InvalidArgument(string.Format(Text("McpLayerFileInvalid"), line?.ToString(CultureInfo.InvariantCulture) ?? "-", e.Path ?? "$", FirstLine(e.Message)),
                    new { line, jsonPath = e.Path });
            }
            if (document == null)
            {
                throw McpToolException.InvalidArgument(string.Format(Text("McpLayerFileInvalid"), 1, "$", "null"));
            }
            Validate(document);
            return document;
        }

        private static string FirstLine(string message)
        {
            var index = message.IndexOf(" Path: ", StringComparison.Ordinal);
            return index > 0 ? message[..index] : message;
        }

        /// <summary>
        /// 形を確かめます（単位の変換がいらないもの）。
        /// </summary>
        public static void Validate(LayerFileDocument document)
        {
            if (document.Format != FormatName || document.Version != CurrentVersion)
            {
                throw McpToolException.InvalidArgument(string.Format(Text("McpLayerFileVersion"), document.Format, document.Version, FormatName, CurrentVersion),
                    new { format = document.Format, version = document.Version });
            }
            if (document.Marks.Length > MaxMarks)
            {
                throw McpToolException.InvalidArgument(string.Format(Text("McpTooManyMarks"), document.Marks.Length, MaxMarks));
            }
            var settings = document.Layer;
            if (settings != null)
            {
                CheckFinite(settings.Bpm, "layer.bpm");
                CheckFinite(settings.FirstBeat, "layer.firstBeat");
                if (settings.Bpm is double bpm && !(bpm > 0 && bpm < 10000))
                {
                    throw McpToolException.InvalidArgument(string.Format(Text("McpInvalidBpm"), bpm));
                }
            }
            var scope = document.Scope;
            if (scope != null)
            {
                CheckFinite(scope.From, "scope.from");
                CheckFinite(scope.To, "scope.to");
                if (scope.From is double from && scope.To is double to && from > to)
                {
                    throw McpToolException.InvalidArgument(string.Format(Text("McpInvalidRange"), from, to));
                }
                if (scope.Types != null && (scope.Types.Length == 0 || scope.Types.Distinct().Count() != scope.Types.Length))
                {
                    throw McpToolException.InvalidArgument(string.Format(Text("McpLayerFileInvalid"), "-", "$.scope.types", "types must be distinct and not empty"));
                }
            }
            for (int i = 0; i < document.Marks.Length; i++)
            {
                var mark = document.Marks[i];
                if (mark?.Type == null || mark.Time == null)
                {
                    throw McpToolException.InvalidArgument(string.Format(Text("McpMarkFieldsRequired"), i), new { index = i });
                }
                CheckFinite(mark.Time, $"marks[{i}].time");
                CheckFinite(mark.EndTime, $"marks[{i}].endTime");
                CheckFinite(mark.X, $"marks[{i}].x");
                CheckFinite(mark.Y, $"marks[{i}].y");
                CheckFinite(mark.Angle, $"marks[{i}].angle");
                if (mark.EndTime is double endTime && !(endTime > mark.Time.Value))
                {
                    throw McpToolException.InvalidArgument(string.Format(Text("McpInvalidEndTime"), endTime, mark.Time.Value), new { index = i });
                }
                if (mark.Parameters != null && mark.Parameters.Any(p => string.IsNullOrEmpty(p.Key) || p.Value == null))
                {
                    throw McpToolException.InvalidArgument(string.Format(Text("McpLayerFileInvalid"), "-", $"$.marks[{i}].parameters", "keys must not be empty and values must be strings"),
                        new { index = i });
                }
                foreach (var key in mark.Parameters?.Keys ?? Enumerable.Empty<string>())
                {
                    Refs.CheckParameterKey(key);
                }
                if (scope != null && !InScope(mark.Type.Value, mark.Time.Value, scope.From, scope.To, scope.Types, ScopeTolerance(document)))
                {
                    throw McpToolException.InvalidArgument(string.Format(Text("McpLayerFileOutsideScope"), i, mark.Type, mark.Time.Value.ToString(CultureInfo.InvariantCulture)),
                        new { index = i, type = mark.Type, time = mark.Time });
                }
            }
        }

        private static void CheckFinite(double? value, string name)
        {
            if (value is double v && (double.IsNaN(v) || double.IsInfinity(v)))
            {
                throw McpToolException.InvalidArgument(string.Format(Text("McpLayerFileInvalid"), "-", "$." + name, "not a finite number"));
            }
        }

        // 範囲の境目の差（ファイルの単位）。拍では BPM がないとき 0.0001 拍
        private static double ScopeTolerance(LayerFileDocument document)
        {
            if (document.TimeMode == TimeMode.Beats)
            {
                return document.Layer?.Bpm is double bpm ? ScopeToleranceSeconds * bpm / 60 : ScopeToleranceSeconds;
            }
            return ScopeToleranceSeconds;
        }

        /// <summary>
        /// マーク（始まりの時間と種類）が範囲に入るかを返します。
        /// </summary>
        public static bool InScope(MarkType type, double time, double? from, double? to, MarkType[] types, double tolerance)
        {
            return (from == null || time >= from.Value - tolerance) && (to == null || time <= to.Value + tolerance) && (types == null || types.Contains(type));
        }

        /// <summary>
        /// ファイルのマークを、エディターのマーク（秒）にします。重なるマーク（同じ種類の同じ時間、ホールドの中）があればエラーです。
        /// </summary>
        /// <param name="grid">拍で書いたファイルのグリッド。秒のファイルでは使わない。</param>
        public static ChartMark[] ToChartMarks(LayerFileDocument document, BeatGrid? grid)
        {
            if (document.TimeMode == TimeMode.Beats && grid == null)
            {
                throw new ArgumentNullException(nameof(grid));
            }
            float Seconds(double value)
            {
                return (float)(document.TimeMode == TimeMode.Beats ? grid.Value.ToSeconds(value) : value);
            }
            var marks = new ChartMark[document.Marks.Length];
            for (int i = 0; i < marks.Length; i++)
            {
                var mark = document.Marks[i];
                var time = Seconds(mark.Time.Value);
                float? endTime = mark.EndTime is double end ? Seconds(end) : null;
                if (!(time >= 0) || float.IsInfinity(time))
                {
                    throw McpToolException.InvalidArgument(Text("McpNegativeTime"), new { index = i, time });
                }
                if (endTime != null && !(endTime.Value > time))
                {
                    throw McpToolException.InvalidArgument(string.Format(Text("McpInvalidEndTime"), endTime.Value, time), new { index = i, time, endTime });
                }
                marks[i] = new ChartMark(mark.Type.Value, time, endTime, (float)(mark.X ?? 400), (float)(mark.Y ?? 225), mark.Angle is double angle ? Refs.ToRadians(angle) : 0,
                    mark.Id ?? 0, mark.Parameters?.Select(p => new KeyValuePair<string, string>(p.Key, p.Value)).ToArray());
            }
            CheckOverlaps(marks);
            return marks;
        }

        // 同じ種類で、同じ時間か、ホールドの中にあるマーク
        private static void CheckOverlaps(ChartMark[] marks)
        {
            foreach (var group in Enumerable.Range(0, marks.Length).GroupBy(i => marks[i].Type))
            {
                var sorted = group.OrderBy(i => marks[i].Time).ToArray();
                for (int k = 1; k < sorted.Length; k++)
                {
                    var previous = marks[sorted[k - 1]];
                    var current = marks[sorted[k]];
                    if (current.Time == previous.Time || (previous.EndTime is float end && current.Time <= end))
                    {
                        var first = Math.Min(sorted[k - 1], sorted[k]);
                        var second = Math.Max(sorted[k - 1], sorted[k]);
                        throw McpToolException.InvalidArgument(string.Format(Text("McpLayerFileOverlap"), first, second, current.Type,
                            current.Time.ToString(CultureInfo.InvariantCulture)), new { indexes = new[] { first, second }, type = current.Type, time = current.Time });
                    }
                }
            }
        }

        /// <summary>
        /// 範囲を秒にします。
        /// </summary>
        public static (double? From, double? To, MarkType[] Types) ScopeSeconds(LayerFileDocument document, BeatGrid? grid)
        {
            var scope = document.Scope;
            if (scope == null)
            {
                return (null, null, null);
            }
            double? Seconds(double? value)
            {
                return value is double v && document.TimeMode == TimeMode.Beats ? grid.Value.ToSeconds(v) : value;
            }
            return (Seconds(scope.From), Seconds(scope.To), scope.Types);
        }

        #endregion

        private static string Text(string key)
        {
            return McpToolException.Text(key);
        }
    }
}
