using Microsoft.Extensions.AI;
using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace PPDEditor.Mcp
{
    /// <summary>
    /// MCP の引数と結果の JSON の形です（名前は camelCase、列挙は文字列、null の値は書かない）。
    /// </summary>
    internal static class McpJson
    {
        public static JsonSerializerOptions Options { get; } = CreateOptions();

        /// <summary>
        /// 引数を読むときの設定です。スキーマより広く受け取る（対象を "selection" などの文字列で書くなど）。
        /// </summary>
        public static JsonSerializerOptions ArgumentOptions { get; } = CreateArgumentOptions();

        static readonly AIJsonSchemaCreateOptions schemaOptions = new()
        {
            TransformSchemaNode = TransformSchemaNode,
        };

        private static JsonSerializerOptions CreateOptions()
        {
            var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
            {
                DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
                TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
                // 結果はモデルが読むテキストなので、日本語などを \uXXXX にしない（トークンが何倍にもなる）。HTML に埋め込むことはない
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            };
            options.Converters.Add(new JsonStringEnumConverter());
            options.MakeReadOnly();
            return options;
        }

        private static JsonSerializerOptions CreateArgumentOptions()
        {
            var options = new JsonSerializerOptions(Options)
            {
                // 名前の書き間違いを知らせる
                UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            };
            options.Converters.Add(new TargetSpecConverter());
            options.MakeReadOnly();
            return options;
        }

        /// <summary>
        /// 型から JSON Schema を作ります。
        /// </summary>
        public static JsonElement CreateSchema(Type type)
        {
            return AIJsonUtilities.CreateJsonSchema(type, serializerOptions: Options, inferenceOptions: schemaOptions);
        }

        public static JsonElement ToElement(object value)
        {
            return JsonSerializer.SerializeToElement(value, value?.GetType() ?? typeof(object), Options);
        }

        public static string Serialize(object value)
        {
            return JsonSerializer.Serialize(value, value?.GetType() ?? typeof(object), Options);
        }

        // 参照型の値は省略できる（null を送る必要はない）ので、型の "null" を除いて読みやすくする。
        // LayerRef は番号か id の文字列を受け取る（コンバーターがあるので、型は自分で書く）
        private static JsonNode TransformSchemaNode(AIJsonSchemaCreateContext context, JsonNode node)
        {
            var type = context.TypeInfo?.Type;
            if (type == typeof(LayerRef))
            {
                var layer = new JsonObject
                {
                    ["type"] = new JsonArray("integer", "string"),
                };
                if (node is JsonObject original && original["description"] is JsonNode description)
                {
                    layer["description"] = description.DeepClone();
                }
                return layer;
            }
            if (node is not JsonObject obj)
            {
                return node;
            }
            if (obj["type"] is JsonArray types && types.Count == 2 && types.Any(t => t?.GetValue<string>() == "null"))
            {
                var other = types.First(t => t?.GetValue<string>() != "null").GetValue<string>();
                obj["type"] = other;
            }
            if (obj["enum"] is JsonArray values && values.Any(v => v == null))
            {
                for (int i = values.Count - 1; i >= 0; i--)
                {
                    if (values[i] == null)
                    {
                        values.RemoveAt(i);
                    }
                }
            }
            return obj;
        }
    }
}
