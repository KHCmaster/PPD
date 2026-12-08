using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace PPDEditor.Mcp
{
    /// <summary>
    /// ツールの性質です（MCP の注釈と、実行のしかた）。
    /// </summary>
    [Flags]
    internal enum ToolFlags
    {
        None = 0,
        /// <summary>読み取りだけ（readOnlyHint）。ダイアログが開いていても答える。</summary>
        ReadOnly = 1,
        /// <summary>削除、上書き、変更の破棄、ファイルの書き込み、外部プロセスの起動をする（destructiveHint）。</summary>
        Destructive = 2,
        /// <summary>同じ引数で何度呼んでも同じ結果になる（idempotentHint）。</summary>
        Idempotent = 4,
        /// <summary>エディターの外とやり取りする（openWorldHint）。</summary>
        OpenWorld = 8,
        /// <summary>プロジェクトが開かれていなくても使える。</summary>
        NoProject = 16,
    }

    /// <summary>
    /// toolset（公開するツールのまとまり）の名前です。
    /// </summary>
    internal static class Toolsets
    {
        public const string Core = "core";
        public const string Chart = "chart";
        public const string Project = "project";
        public const string Scripting = "scripting";
        public const string App = "app";
        public const string Jobs = "jobs";

        public static readonly string[] All = [Core, Chart, Project, Scripting, App, Jobs];
    }

    /// <summary>
    /// 1 つのツールの定義です。
    /// </summary>
    internal sealed class ToolDefinition
    {
        Tool protocolTool;

        public required string Name { get; init; }

        public required string Toolset { get; init; }

        public required string Title { get; init; }

        public required string Description { get; init; }

        public required ToolFlags Flags { get; init; }

        public required Type ArgsType { get; init; }

        public required Type ResultType { get; init; }

        /// <summary>
        /// 長い処理（ジョブにできる）を含むかです。含む toolset を選ぶと jobs も公開する。
        /// </summary>
        public bool LongRunning { get; init; }

        /// <summary>
        /// 引数を受け取って結果を返します（UI のスレッドへの受け渡しは中で行う）。
        /// </summary>
        public required Func<ToolCall, object, Task<object>> Handler { get; init; }

        public bool ReadOnly
        {
            get { return Flags.HasFlag(ToolFlags.ReadOnly); }
        }

        /// <summary>
        /// tools/list で返す定義です。
        /// </summary>
        public Tool ProtocolTool
        {
            get
            {
                protocolTool ??= new Tool
                {
                    Name = Name,
                    Title = Title,
                    Description = Description,
                    InputSchema = McpJson.CreateSchema(ArgsType),
                    OutputSchema = McpJson.CreateSchema(ResultType),
                    Annotations = new ToolAnnotations
                    {
                        Title = Title,
                        ReadOnlyHint = Flags.HasFlag(ToolFlags.ReadOnly),
                        DestructiveHint = Flags.HasFlag(ToolFlags.ReadOnly) ? null : Flags.HasFlag(ToolFlags.Destructive),
                        IdempotentHint = Flags.HasFlag(ToolFlags.ReadOnly) ? null : Flags.HasFlag(ToolFlags.Idempotent),
                        OpenWorldHint = Flags.HasFlag(ToolFlags.OpenWorld),
                    },
                };
                return protocolTool;
            }
        }
    }

    /// <summary>
    /// すべてのツールです。起動時に一度だけ作り、接続ごとに toolset で絞って公開します。
    /// </summary>
    internal sealed class ToolRegistry
    {
        readonly List<ToolDefinition> tools = [];
        readonly Dictionary<string, ToolDefinition> byName = [];

        public IReadOnlyList<ToolDefinition> Tools
        {
            get { return tools; }
        }

        public ToolDefinition Find(string name)
        {
            return name != null && byName.TryGetValue(name, out var tool) ? tool : null;
        }

        /// <summary>
        /// UI のスレッドでまとめて実行するツールを追加します。
        /// </summary>
        /// <param name="run">UI のスレッドで呼ぶ処理。変更するツールは、ビジーの判定と元に戻す単位（McpOperation）の中で呼ぶ。</param>
        public void Add<TArgs, TResult>(string name, string toolset, string title, ToolFlags flags, string description, Func<ToolCall, TArgs, TResult> run)
            where TArgs : class, new()
        {
            Register(name, toolset, title, flags, description, typeof(TArgs), typeof(TResult), false,
                (call, args) => call.Services.Dispatcher.RunToolAsync(call, () => run(call, (TArgs)args)));
        }

        /// <summary>
        /// UI のスレッドへの受け渡しを自分で行うツール（待つもの、長い処理）を追加します。
        /// </summary>
        public void AddAsync<TArgs, TResult>(string name, string toolset, string title, ToolFlags flags, string description, Func<ToolCall, TArgs, Task<TResult>> run, bool longRunning = false)
            where TArgs : class, new()
        {
            Register(name, toolset, title, flags, description, typeof(TArgs), typeof(TResult), longRunning,
                async (call, args) => await run(call, (TArgs)args).ConfigureAwait(false));
        }

        private void Register(string name, string toolset, string title, ToolFlags flags, string description, Type argsType, Type resultType, bool longRunning, Func<ToolCall, object, Task<object>> run)
        {
            // ファイルのパスは、UI のスレッドに渡す前に調べる（ユーザーに確かめる間、UI のスレッドを止めないように）
            async Task<object> handler(ToolCall call, object args)
            {
                await McpFileAccess.CheckAsync(call, args).ConfigureAwait(false);
                return await run(call, args).ConfigureAwait(false);
            }

            var tool = new ToolDefinition
            {
                Name = name,
                Toolset = toolset,
                Title = title,
                Flags = flags,
                Description = description,
                ArgsType = argsType,
                ResultType = resultType,
                LongRunning = longRunning,
                Handler = handler,
            };
            byName.Add(name, tool);
            tools.Add(tool);
        }

        /// <summary>
        /// 引数の JSON を型に変換します。
        /// </summary>
        public static object ParseArguments(ToolDefinition tool, IDictionary<string, JsonElement> arguments)
        {
            if (arguments == null || arguments.Count == 0)
            {
                return Activator.CreateInstance(tool.ArgsType);
            }
            var obj = new System.Text.Json.Nodes.JsonObject();
            foreach (var pair in arguments)
            {
                obj[pair.Key] = System.Text.Json.Nodes.JsonNode.Parse(pair.Value.GetRawText());
            }
            try
            {
                return obj.Deserialize(tool.ArgsType, McpJson.ArgumentOptions) ?? Activator.CreateInstance(tool.ArgsType);
            }
            catch (JsonException e)
            {
                throw McpToolException.InvalidArgument(string.Format(McpToolException.Text("McpInvalidArguments"), e.Message), new { path = e.Path });
            }
        }

        /// <summary>
        /// toolset で絞ったツールを返します（登録した順）。長い処理を含む toolset を選んだときは jobs も入れる。
        /// </summary>
        public ToolDefinition[] Filter(IReadOnlyCollection<string> toolsets)
        {
            if (toolsets == null || toolsets.Count == 0)
            {
                return [.. tools];
            }
            var selected = new HashSet<string>(toolsets, StringComparer.OrdinalIgnoreCase);
            if (tools.Any(t => t.LongRunning && selected.Contains(t.Toolset)))
            {
                selected.Add(Toolsets.Jobs);
            }
            return [.. tools.Where(t => selected.Contains(t.Toolset))];
        }
    }
}
