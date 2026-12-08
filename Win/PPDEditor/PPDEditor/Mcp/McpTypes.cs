using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PPDEditor.Mcp
{
    /// <summary>
    /// マークの種類です（ButtonType の 0 から 9 と同じ順）。
    /// </summary>
    internal enum MarkType
    {
        Square,
        Cross,
        Circle,
        Triangle,
        Left,
        Down,
        Right,
        Up,
        R,
        L,
    }

    /// <summary>
    /// 時間の単位です。
    /// </summary>
    internal enum TimeMode
    {
        [JsonStringEnumMemberName("seconds")]
        Seconds,
        [JsonStringEnumMemberName("beats")]
        Beats,
    }

    /// <summary>
    /// タイムラインのグリッドの細かさ（表示レベル）です。DisplayLineMode と同じ順。
    /// </summary>
    internal enum GridDivision
    {
        [JsonStringEnumMemberName("4th")]
        Fourth,
        [JsonStringEnumMemberName("8th")]
        Eighth,
        [JsonStringEnumMemberName("16th")]
        Sixteenth,
        [JsonStringEnumMemberName("32nd")]
        ThirtySecond,
        [JsonStringEnumMemberName("64th")]
        SixtyFourth,
        [JsonStringEnumMemberName("12th")]
        Twelfth,
        [JsonStringEnumMemberName("24th")]
        TwentyFourth,
        [JsonStringEnumMemberName("48th")]
        FortyEighth,
    }

    /// <summary>
    /// 難易度です（AvailableDifficulty の 1 ビットずつと同じ順）。
    /// </summary>
    internal enum Difficulty
    {
        Base,
        Easy,
        Normal,
        Hard,
        Extreme,
    }

    /// <summary>
    /// ドックのウィンドウの名前です（DockKind と同じ順）。
    /// </summary>
    internal enum DockName
    {
        [JsonStringEnumMemberName("game")]
        Game,
        [JsonStringEnumMemberName("timeline")]
        Timeline,
        [JsonStringEnumMemberName("property")]
        Property,
        [JsonStringEnumMemberName("posangle")]
        PosAngle,
        [JsonStringEnumMemberName("lyrics")]
        Lyrics,
        [JsonStringEnumMemberName("sounds")]
        Sounds,
        [JsonStringEnumMemberName("ini")]
        Ini,
        [JsonStringEnumMemberName("bpm_measure")]
        BpmMeasure,
        [JsonStringEnumMemberName("layers")]
        Layers,
        [JsonStringEnumMemberName("events")]
        Events,
        [JsonStringEnumMemberName("geometry")]
        Geometry,
        [JsonStringEnumMemberName("memo")]
        Memo,
        [JsonStringEnumMemberName("resources")]
        Resources,
        [JsonStringEnumMemberName("scripts")]
        Scripts,
        [JsonStringEnumMemberName("stats")]
        Stats,
        [JsonStringEnumMemberName("autoplace")]
        AutoPlace,
        [JsonStringEnumMemberName("help")]
        Help,
    }

    /// <summary>
    /// 置く場所にマークがあるときの扱いです。
    /// </summary>
    internal enum ConflictMode
    {
        [JsonStringEnumMemberName("error")]
        Error,
        [JsonStringEnumMemberName("replace")]
        Replace,
        [JsonStringEnumMemberName("skip")]
        Skip,
    }

    /// <summary>
    /// 保存していない変更があるときの扱いです。
    /// </summary>
    internal enum UnsavedMode
    {
        [JsonStringEnumMemberName("error")]
        Error,
        [JsonStringEnumMemberName("save")]
        Save,
        [JsonStringEnumMemberName("discard")]
        Discard,
    }

    /// <summary>
    /// レイヤーの指定です。レイヤーのドックで上から数えた番号（0 から）か、「L3」のような id。
    /// </summary>
    [JsonConverter(typeof(LayerRefConverter))]
    internal sealed class LayerRef
    {
        public int? Index { get; init; }

        public string Id { get; init; }

        public override string ToString()
        {
            return Id ?? Index?.ToString(CultureInfo.InvariantCulture) ?? "";
        }
    }

    /// <summary>
    /// レイヤーの指定を、数（番号）か文字列（id）で読み書きします。
    /// </summary>
    internal sealed class LayerRefConverter : JsonConverter<LayerRef>
    {
        public override LayerRef Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            switch (reader.TokenType)
            {
                case JsonTokenType.Number:
                    if (reader.TryGetInt32(out var index))
                    {
                        return new LayerRef { Index = index };
                    }
                    break;
                case JsonTokenType.String:
                    var text = reader.GetString()?.Trim() ?? "";
                    if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out index))
                    {
                        return new LayerRef { Index = index };
                    }
                    if (text.Length > 0)
                    {
                        return new LayerRef { Id = text };
                    }
                    break;
            }
            throw new JsonException("A layer must be an index (0 = top) or an id such as \"L3\".");
        }

        public override void Write(Utf8JsonWriter writer, LayerRef value, JsonSerializerOptions options)
        {
            if (value.Id != null)
            {
                writer.WriteStringValue(value.Id);
            }
            else
            {
                writer.WriteNumberValue(value.Index ?? 0);
            }
        }
    }

    /// <summary>
    /// マークの指定です（レイヤー、種類、時間か、レイヤーと ID）。
    /// </summary>
    internal sealed class MarkRef
    {
        [Description("Layer of the mark: index (0 = top) or id like \"L3\". Omit to use the tool's layer.")]
        public LayerRef Layer { get; set; }

        [Description("Mark type.")]
        public MarkType? Type { get; set; }

        [Description("Time in seconds, as returned by marks_list. Matched exactly, otherwise within timeTolerance.")]
        public double? Time { get; set; }

        [Description("Mark ID (non-zero). Can be used instead of type and time.")]
        public uint? Id { get; set; }
    }

    /// <summary>
    /// 結果で返すマークの指定です。
    /// </summary>
    internal sealed class MarkKey
    {
        [Description("Layer id.")]
        public string Layer { get; init; }

        public MarkType Type { get; init; }

        [Description("Time in seconds.")]
        public float Time { get; init; }
    }

    /// <summary>
    /// 対象のマークの指定です。
    /// </summary>
    [Description("Which marks to target. Give exactly one of marks, range, selection or all. The strings \"selection\" and \"layer\" are also accepted.")]
    internal sealed class TargetSpec
    {
        [Description("Specific marks.")]
        public MarkRef[] Marks { get; set; }

        [Description("Marks of the layer in a time range.")]
        public RangeSpec Range { get; set; }

        [Description("The user's current selection on the layer (the selected mark, or the marks in the area selection).")]
        public bool? Selection { get; set; }

        [Description("All marks of the layer.")]
        public bool? All { get; set; }
    }

    /// <summary>
    /// 時間の範囲です。
    /// </summary>
    internal sealed class RangeSpec
    {
        [Description("Start time in seconds (inclusive).")]
        public double From { get; set; }

        [Description("End time in seconds (inclusive).")]
        public double To { get; set; } = double.MaxValue;

        [Description("Mark types to include. Omit for all types.")]
        public MarkType[] Types { get; set; }
    }

    /// <summary>
    /// 対象の指定を、文字列（"selection"、"layer"、"all"）でも受け取ります（引数を読むときだけ使う）。
    /// </summary>
    internal sealed class TargetSpecConverter : JsonConverter<TargetSpec>
    {
        public override TargetSpec Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String)
            {
                return (reader.GetString() ?? "").Trim().ToLowerInvariant() switch
                {
                    "selection" => new TargetSpec { Selection = true },
                    "layer" or "all" => new TargetSpec { All = true },
                    var other => throw new JsonException($"Unknown target \"{other}\". Use an object, \"selection\" or \"layer\"."),
                };
            }
            // このコンバーターを含まない設定で読む（同じコンバーターを呼び続けないように）
            return JsonSerializer.Deserialize<TargetSpec>(ref reader, McpJson.Options);
        }

        public override void Write(Utf8JsonWriter writer, TargetSpec value, JsonSerializerOptions options)
        {
            JsonSerializer.Serialize(writer, value, McpJson.Options);
        }
    }

    /// <summary>
    /// マークの JSON です。
    /// </summary>
    internal sealed class MarkDto
    {
        public MarkType Type { get; init; }

        [Description("Time in seconds.")]
        public float Time { get; init; }

        [Description("End time of a hold in seconds. Absent for a normal mark.")]
        public float? EndTime { get; init; }

        [Description("X on the game screen (0-800).")]
        public float X { get; init; }

        [Description("Y on the game screen (0-450).")]
        public float Y { get; init; }

        [Description("Angle in degrees, as shown in the Property dock.")]
        public double Angle { get; init; }

        [Description("Mark ID (0 = none).")]
        public uint Id { get; init; }

        [Description("Parameters (only when requested).")]
        public Dictionary<string, string> Parameters { get; init; }

        [Description("Model version, when the editor's auto placement placed the mark and its type, position, angle and hold have not been changed since. " +
            "Absent otherwise. Only the editor sets or clears it.")]
        public string AutoPlaced { get; init; }

        [Description("Beat number of time on the layer's grid (only with timeMode beats).")]
        public double? Beat { get; init; }

        [Description("Beat number of endTime (only with timeMode beats).")]
        public double? EndBeat { get; init; }
    }

    /// <summary>
    /// 結果で返すレイヤーの要約です。
    /// </summary>
    internal sealed class LayerSummary
    {
        [Description("Index from the top of the Layer dock (0 = top).")]
        public int Index { get; init; }

        [Description("Layer id. Stays the same while the editor runs.")]
        public string Id { get; init; }

        public string Name { get; init; }
    }

    /// <summary>
    /// エディターが出そうとしたメッセージを返すツールの結果です。
    /// </summary>
    internal class MessagesResult
    {
        [Description("Messages the editor would have shown in message boxes.")]
        public string[] Messages { get; set; }
    }

    /// <summary>
    /// 変更するツールの結果です。
    /// </summary>
    internal class EditResult : MessagesResult
    {
        [Description("Id of this operation for history_undo. Absent when nothing changed.")]
        public string OperationId { get; set; }

        [Description("How the change can be undone.")]
        public UndoInfo Undo { get; set; }
    }

    /// <summary>
    /// 元に戻し方です。
    /// </summary>
    internal sealed class UndoInfo
    {
        [Description("Ids of the layers that got one undo step each.")]
        public string[] Layers { get; set; }

        [Description("True if Ctrl+Z in the editor reverts the whole change. False when docks without undo changed; history_undo with operationId may still revert it.")]
        public bool Undoable { get; set; }
    }

    /// <summary>
    /// 引数のないツールの引数です。
    /// </summary>
    internal sealed class NoArgs
    {
    }

    /// <summary>
    /// レイヤーだけを受け取るツールの引数です。
    /// </summary>
    internal sealed class LayerArgs
    {
        [Description("Layer: index (0 = top) or id like \"L3\". Omit for the selected layer.")]
        public LayerRef Layer { get; set; }
    }
}
