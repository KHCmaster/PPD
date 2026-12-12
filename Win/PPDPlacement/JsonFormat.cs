using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;

namespace PPDPlacement
{
    /// <summary>生成の入力と出力の JSON の読み書き</summary>
    public static class JsonFormat
    {
        /// <summary>{"bpm", "difficulty", "notes": [{"time", "kind", "hold", "end_time", "x", "y", "angle"}], "slide_scale"} を読む</summary>
        public static GenerateRequest ReadRequest(string json)
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var req = new GenerateRequest
            {
                Bpm = root.GetProperty("bpm").GetDouble(),
                Difficulty = root.TryGetProperty("difficulty", out var diff) && diff.ValueKind == JsonValueKind.Number ? diff.GetDouble() : 20.0,
                Notes = ReadNotes(root.GetProperty("notes")),
            };
            if (root.TryGetProperty("slide_scale", out var ss)) req.SlideScale = ReadSlideScale(ss);
            return req;
        }

        public static List<NoteInput> ReadNotes(JsonElement notes)
        {
            var list = new List<NoteInput>();
            foreach (var n in notes.EnumerateArray())
            {
                list.Add(new NoteInput
                {
                    Time = n.GetProperty("time").GetDouble(),
                    Kind = Int(n, "kind"),
                    Hold = Bool(n, "hold"),
                    EndTime = Double(n, "end_time"),
                    X = Double(n, "x"),
                    Y = Double(n, "y"),
                    Angle = Double(n, "angle"),
                });
            }
            return list;
        }

        /// <summary>数（一定の倍率）か [[時刻, 倍率], ...]。null なら 1</summary>
        public static SlideScale ReadSlideScale(JsonElement e)
        {
            switch (e.ValueKind)
            {
                case JsonValueKind.Null:
                case JsonValueKind.Undefined:
                    return null;
                case JsonValueKind.Number:
                    return new SlideScale(e.GetDouble());
                case JsonValueKind.Array:
                    {
                        var events = new List<(double, double)>();
                        foreach (var p in e.EnumerateArray()) events.Add((p[0].GetDouble(), p[1].GetDouble()));
                        return new SlideScale(events);
                    }
                default:
                    throw new InvalidDataException("slide_scale must be a number or [[time, scale], ...]");
            }
        }

        static double? Double(JsonElement n, string name) =>
            n.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

        static int? Int(JsonElement n, string name) =>
            n.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? (int)v.GetDouble() : null;

        static bool? Bool(JsonElement n, string name)
        {
            if (!n.TryGetProperty(name, out var v)) return null;
            return v.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => null,
            };
        }

        /// <summary>{"notes": [...]} を書く</summary>
        public static string WriteNotes(IEnumerable<NoteOutput> notes)
        {
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
            {
                w.WriteStartObject();
                w.WriteStartArray("notes");
                foreach (var n in notes)
                {
                    w.WriteStartObject();
                    w.WriteNumber("time", n.Time);
                    w.WriteNumber("kind", n.Kind);
                    w.WriteBoolean("hold", n.Hold);
                    w.WriteNumber("end_time", n.EndTime);
                    w.WriteNumber("x", n.X);
                    w.WriteNumber("y", n.Y);
                    w.WriteNumber("angle", n.Angle);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteEndObject();
            }
            return Encoding.UTF8.GetString(ms.ToArray());
        }

        /// <summary>出力のノーツの JSON の配列（[{"time", "kind", ...}]）を読む</summary>
        public static List<NoteOutput> ReadOutputNotes(string json)
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object) root = root.GetProperty("notes");
            var list = new List<NoteOutput>();
            foreach (var n in root.EnumerateArray())
            {
                list.Add(new NoteOutput
                {
                    Time = n.GetProperty("time").GetDouble(),
                    Kind = (int)n.GetProperty("kind").GetDouble(),
                    Hold = n.GetProperty("hold").GetBoolean(),
                    EndTime = n.GetProperty("end_time").GetDouble(),
                    X = n.GetProperty("x").GetDouble(),
                    Y = n.GetProperty("y").GetDouble(),
                    Angle = n.GetProperty("angle").GetDouble(),
                });
            }
            return list;
        }
    }
}
