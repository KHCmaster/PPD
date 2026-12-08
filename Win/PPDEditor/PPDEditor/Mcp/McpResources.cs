using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace PPDEditor.Mcp
{
    /// <summary>
    /// MCP のリソース（読み取りの補助）です。中身は、同じ内容のツールを呼んで作ります。
    /// </summary>
    internal static class McpResources
    {
        const string Scheme = "ppdeditor://";

        sealed record FixedResource(string Uri, string Name, string Description, string MimeType, string Tool, Func<Dictionary<string, JsonElement>> Arguments);

        static readonly FixedResource[] fixedResources =
        [
            new(Scheme + "state", "state", "Editor state (same as editor_get_state).", "application/json", "editor_get_state", () => []),
            new(Scheme + "project", "project", "Project information (same as project_get_info).", "application/json", "project_get_info", () => []),
            new(Scheme + "layers", "layers", "Layers (same as layers_list).", "application/json", "layers_list", () => []),
            new(Scheme + "events", "events", "Events (same as events_list).", "application/json", "events_list", () => []),
            new(Scheme + "lyrics", "lyrics", "Lyrics (same as lyrics_list).", "application/json", "lyrics_list", () => []),
            new(Scheme + "ini", "ini", "Song information in data.ini (same as ini_get).", "application/json", "ini_get", () => []),
            new(Scheme + "memo", "memo", "Project memo (same as memo_get).", "application/json", "memo_get", () => []),
            new(Scheme + "screenshot/game", "screenshot-game", "Screenshot of the game screen.", "image/png", "editor_screenshot",
                () => new Dictionary<string, JsonElement> { ["target"] = JsonSerializer.SerializeToElement("game") }),
        ];

        const string GuideUri = Scheme + "guide/chart";

        /// <summary>
        /// レイヤーのファイル（layers_export、layers_import）の JSON Schema です。
        /// </summary>
        public const string LayerFileSchemaUri = Scheme + "schemas/layer-file";

        /// <summary>
        /// 譜面の説明です。
        /// </summary>
        public const string ChartGuide =
            "# PPD chart guide\n\n" +
            "- The game screen is 800x450 pixels. (0, 0) is the top-left corner; x grows to the right and y downward.\n" +
            "- A mark has a type (Square, Cross, Circle, Triangle, Left, Down, Right, Up, R, L), a time in seconds, a position and an angle in degrees.\n" +
            "  The angle is the direction the mark flies in from; the Property dock shows the same value.\n" +
            "- A mark with endTime is a hold (ExMark). Another mark of the same type cannot be placed inside a hold.\n" +
            "- Only one mark of each type can be at the same time on a layer.\n" +
            "- Marks can have an ID and parameters (key-value strings). Scripts read them; setting a parameter assigns an ID.\n" +
            "- Layers are drawn on top of each other; the game uses the marks of all visible layers.\n" +
            "- Events (BPM, volume, display state, note type, slide scale, etc.) change the playing state from their time on.\n" +
            "- Lyrics (kasi) are shown from their time until the next lyric.\n" +
            "- data.ini holds the song information: thumbnail and play start/end times, difficulty levels, BPM, movie trimming.\n" +
            "- Beats are converted to seconds with the layer BPM and BPM offset: seconds = beats * 60 / BPM + offset seconds.\n";

        public static IList<Resource> List(IReadOnlyDictionary<string, ToolDefinition> tools)
        {
            var list = fixedResources.Where(r => tools.ContainsKey(r.Tool))
                .Select(r => new Resource { Uri = r.Uri, Name = r.Name, Description = r.Description, MimeType = r.MimeType })
                .ToList();
            list.Add(new Resource { Uri = GuideUri, Name = "chart-guide", Description = "How charts work: coordinates, mark types, holds, parameters, events.", MimeType = "text/markdown" });
            if (tools.ContainsKey("layers_export") || tools.ContainsKey("layers_import"))
            {
                list.Add(new Resource { Uri = LayerFileSchemaUri, Name = "layer-file-schema", Description = "JSON Schema of the layer files of layers_export and layers_import.", MimeType = "application/schema+json" });
            }
            return list;
        }

        public static IList<ResourceTemplate> Templates(IReadOnlyDictionary<string, ToolDefinition> tools)
        {
            var list = new List<ResourceTemplate>();
            if (tools.ContainsKey("marks_list"))
            {
                list.Add(new ResourceTemplate
                {
                    UriTemplate = Scheme + "layers/{layer}/marks{?from,to,format}",
                    Name = "layer-marks",
                    Description = "Marks of a layer (same as marks_list). layer is an index or an id like L3; format is objects or compact.",
                    MimeType = "application/json",
                });
            }
            if (tools.ContainsKey("scripts_read"))
            {
                list.Add(new ResourceTemplate
                {
                    UriTemplate = Scheme + "scripts/{+path}",
                    Name = "script",
                    Description = "Text of a script (.fsml) of the project (same as scripts_read).",
                    MimeType = "application/xml",
                });
            }
            return list;
        }

        public static async ValueTask<ReadResourceResult> ReadAsync(McpServices services, McpSessionInfo session, IReadOnlyDictionary<string, ToolDefinition> tools,
            McpServer server, string uri, CancellationToken cancellationToken)
        {
            if (uri == GuideUri)
            {
                return new ReadResourceResult { Contents = [new TextResourceContents { Uri = uri, MimeType = "text/markdown", Text = ChartGuide }] };
            }
            if (uri == LayerFileSchemaUri && (tools.ContainsKey("layers_export") || tools.ContainsKey("layers_import")))
            {
                return new ReadResourceResult { Contents = [new TextResourceContents { Uri = uri, MimeType = "application/schema+json", Text = LayerFile.Schema }] };
            }
            var (toolName, arguments, mimeType) = Resolve(uri);
            if (toolName == null || !tools.TryGetValue(toolName, out var tool))
            {
                throw new McpProtocolException($"Resource not found: '{uri}'", McpErrorCode.ResourceNotFound);
            }
            using var cancellation = services.TrackCall(cancellationToken);
            var call = new ToolCall
            {
                Tool = tool,
                Services = services,
                Session = session,
                Server = server,
                CancellationToken = cancellation.Token,
            };
            object result;
            try
            {
                result = await tool.Handler(call, ToolRegistry.ParseArguments(tool, arguments)).ConfigureAwait(false);
            }
            catch (McpToolException e)
            {
                throw new McpProtocolException(e.Message, McpErrorCode.InvalidParams);
            }
            if (result is IImageResult image && image.ImageData != null)
            {
                return new ReadResourceResult { Contents = [BlobResourceContents.FromBytes(image.ImageData, uri, image.ImageMimeType)] };
            }
            var element = McpJson.ToElement(result);
            if (toolName == "scripts_read" && element.TryGetProperty("text", out var text))
            {
                return new ReadResourceResult { Contents = [new TextResourceContents { Uri = uri, MimeType = mimeType, Text = text.GetString() }] };
            }
            return new ReadResourceResult { Contents = [new TextResourceContents { Uri = uri, MimeType = mimeType, Text = element.GetRawText() }] };
        }

        /// <summary>
        /// URI から、呼ぶツールと引数を決めます。
        /// </summary>
        public static (string Tool, Dictionary<string, JsonElement> Arguments, string MimeType) Resolve(string uri)
        {
            var fixedResource = fixedResources.FirstOrDefault(r => r.Uri == uri);
            if (fixedResource != null)
            {
                return (fixedResource.Tool, fixedResource.Arguments(), fixedResource.MimeType);
            }
            if (uri == null || !uri.StartsWith(Scheme, StringComparison.Ordinal))
            {
                return (null, null, null);
            }
            var rest = uri[Scheme.Length..];
            if (rest.StartsWith("scripts/", StringComparison.Ordinal))
            {
                var path = Uri.UnescapeDataString(rest["scripts/".Length..]);
                return ("scripts_read", new Dictionary<string, JsonElement> { ["path"] = JsonSerializer.SerializeToElement(path) }, "application/xml");
            }
            if (rest.StartsWith("layers/", StringComparison.Ordinal))
            {
                var query = "";
                var queryIndex = rest.IndexOf('?');
                if (queryIndex >= 0)
                {
                    query = rest[(queryIndex + 1)..];
                    rest = rest[..queryIndex];
                }
                var parts = rest.Split('/');
                if (parts.Length != 3 || parts[2] != "marks")
                {
                    return (null, null, null);
                }
                var arguments = new Dictionary<string, JsonElement>
                {
                    ["layer"] = JsonSerializer.SerializeToElement(Uri.UnescapeDataString(parts[1])),
                };
                foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
                {
                    var separator = pair.IndexOf('=');
                    if (separator <= 0)
                    {
                        continue;
                    }
                    var key = pair[..separator];
                    var value = Uri.UnescapeDataString(pair[(separator + 1)..]);
                    switch (key)
                    {
                        case "from":
                        case "to":
                            if (double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number))
                            {
                                arguments[key] = JsonSerializer.SerializeToElement(number);
                            }
                            break;
                        case "format":
                            arguments[key] = JsonSerializer.SerializeToElement(value);
                            break;
                    }
                }
                return ("marks_list", arguments, "application/json");
            }
            return (null, null, null);
        }
    }
}
