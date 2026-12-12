using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using PPDEditor.Mcp;
using PPDEditor.Mcp.Tools;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Xunit;

namespace UnitTests.PPDEditor
{
    /// <summary>
    /// MCP のテストで使う、エディターの状態の代わりです。
    /// </summary>
    sealed class FakeEditorState : IEditorState
    {
        public string BusyReason { get; set; }

        public bool Modal { get; set; }

        public bool IsProjectLoaded { get; set; }

        public string GetBusyReason()
        {
            return BusyReason;
        }

        public bool HasModalWindow()
        {
            return Modal;
        }
    }

    /// <summary>
    /// 別のスレッドで動かす Dispatcher です（画面は出さない）。
    /// </summary>
    sealed class DispatcherThread : IDisposable
    {
        readonly Thread thread;

        public DispatcherThread()
        {
            using var ready = new ManualResetEventSlim();
            thread = new Thread(() =>
            {
                Dispatcher = Dispatcher.CurrentDispatcher;
                ready.Set();
                Dispatcher.Run();
            })
            {
                IsBackground = true,
            };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            ready.Wait();
        }

        public Dispatcher Dispatcher { get; private set; }

        public void Dispose()
        {
            Dispatcher.InvokeShutdown();
            thread.Join(5000);
        }
    }

    /// <summary>
    /// マークやレイヤーの指定の解決と、引数の JSON のテストです。
    /// </summary>
    public class McpRefsTests
    {
        static readonly float[] keys = [1f, 2f, 2.0005f, 3f];

        [Fact]
        public void FindTime_ExactMatch_ReturnsIndex()
        {
            Assert.Equal(3, Refs.FindTime(keys, 3, 0.01, out var candidates));
            Assert.Empty(candidates);
        }

        [Fact]
        public void FindTime_WithinTolerance_ReturnsNearest()
        {
            Assert.Equal(0, Refs.FindTime(keys, 1.004, 0.005, out _));
        }

        [Fact]
        public void FindTime_TwoWithinTolerance_IsAmbiguous()
        {
            Assert.Equal(Refs.AmbiguousIndex, Refs.FindTime(keys, 2.0002, 0.001, out var candidates));
            Assert.Equal([2f, 2.0005f], candidates);
        }

        [Fact]
        public void FindTime_OutsideTolerance_IsNotFound()
        {
            Assert.Equal(Refs.NotFoundIndex, Refs.FindTime(keys, 1.5, 0.01, out _));
            Assert.Equal(Refs.NotFoundIndex, Refs.FindTime([], 1, 0.01, out _));
        }

        [Theory]
        [InlineData("0", 0, null)]
        [InlineData("\"2\"", 2, null)]
        [InlineData("\"L3\"", null, "L3")]
        public void LayerRef_ReadsIndexOrId(string json, int? index, string id)
        {
            var layer = JsonSerializer.Deserialize<LayerRef>(json, McpJson.ArgumentOptions);
            Assert.Equal(index, layer.Index);
            Assert.Equal(id, layer.Id);
        }

        [Fact]
        public void LayerRef_Invalid_Throws()
        {
            Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<LayerRef>("true", McpJson.ArgumentOptions));
        }

        [Fact]
        public void TargetSpec_ReadsStringShortcuts()
        {
            Assert.True(JsonSerializer.Deserialize<TargetSpec>("\"selection\"", McpJson.ArgumentOptions).Selection);
            Assert.True(JsonSerializer.Deserialize<TargetSpec>("\"layer\"", McpJson.ArgumentOptions).All);
            var range = JsonSerializer.Deserialize<TargetSpec>("""{"range":{"from":1,"to":2,"types":["Square"]}}""", McpJson.ArgumentOptions);
            Assert.Equal(2, range.Range.To);
            Assert.Equal(MarkType.Square, Assert.Single(range.Range.Types));
            Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<TargetSpec>("\"everything\"", McpJson.ArgumentOptions));
        }

        [Fact]
        public void ParseArguments_UnknownProperty_IsInvalidArgument()
        {
            var tool = McpTools.CreateRegistry().Find("marks_list");
            using var document = JsonDocument.Parse("""{"layr":0}""");
            var arguments = document.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone());
            var error = Assert.Throws<McpToolException>(() => ToolRegistry.ParseArguments(tool, arguments));
            Assert.Equal(ErrorCodes.InvalidArgument, error.Code);
        }

        [Fact]
        public void ParseArguments_NoArguments_CreatesDefault()
        {
            var tool = McpTools.CreateRegistry().Find("editor_get_state");
            Assert.NotNull(ToolRegistry.ParseArguments(tool, null));
        }
    }

    /// <summary>
    /// ツールの一覧と toolset のテストです。
    /// </summary>
    public class McpToolRegistryTests
    {
        static readonly ToolRegistry registry = McpTools.CreateRegistry();

        [Fact]
        public void Tools_HaveUniqueNamesDescriptionsAndObjectSchemas()
        {
            var tools = registry.Tools;
            Assert.True(tools.Count >= 80, $"tools: {tools.Count}");
            Assert.Equal(tools.Count, tools.Select(t => t.Name).Distinct().Count());
            foreach (var tool in tools)
            {
                Assert.Matches("^[a-z]+(_[a-z]+)+$", tool.Name);
                Assert.False(string.IsNullOrWhiteSpace(tool.Description), tool.Name);
                Assert.Contains(tool.Toolset, Toolsets.All);
                var protocol = tool.ProtocolTool;
                Assert.Equal("object", protocol.InputSchema.GetProperty("type").GetString());
                Assert.Equal(tool.ReadOnly, protocol.Annotations?.ReadOnlyHint == true);
            }
        }

        [Fact]
        public void Tools_DescriptionsAreEnglish()
        {
            // モデルが読む説明は英語にする（エラーのメッセージだけを UI の言語にする）
            Assert.All(registry.Tools, t => Assert.DoesNotMatch("[぀-ヿ一-鿿]", t.Description));
        }

        [Fact]
        public void Filter_Empty_ReturnsAll()
        {
            Assert.Equal(registry.Tools.Count, registry.Filter([]).Length);
        }

        [Fact]
        public void Filter_Core_ReturnsOnlyCore()
        {
            var core = registry.Filter([Toolsets.Core]);
            Assert.NotEmpty(core);
            Assert.All(core, t => Assert.Equal(Toolsets.Core, t.Toolset));
        }

        [Fact]
        public void Filter_LongRunningToolset_AddsJobs()
        {
            var chart = registry.Filter([Toolsets.Chart]);
            Assert.Contains(chart, t => t.LongRunning);
            Assert.Contains(chart, t => t.Toolset == Toolsets.Jobs);
        }

        [Fact]
        public void Tools_DoNotChangeMcpSettings()
        {
            // MCP の設定（有効にするか、接続の確認、ログ）は、MCP から変えられないようにする
            var settings = registry.Find("settings_set");
            Assert.NotNull(settings);
            var schema = settings.ProtocolTool.InputSchema.GetRawText();
            Assert.DoesNotContain("mcp", schema, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// 中継の前置き、requestState の署名、ジョブのテストです。
    /// </summary>
    public class McpHostTests
    {
        [Fact]
        public void ParsePreamble_ReadsToolsets()
        {
            var session = McpHost.ParsePreamble("""{"ppdeditorRelay":{"version":1,"toolsets":["core","chart"]}}"""u8.ToArray(), "client");
            Assert.Equal(["core", "chart"], session.Toolsets);
            Assert.Equal("client", session.ClientDescription);
        }

        [Fact]
        public void ParsePreamble_OtherMessage_ReturnsNull()
        {
            Assert.Null(McpHost.ParsePreamble("""{"jsonrpc":"2.0","id":1,"method":"initialize"}"""u8.ToArray(), ""));
            Assert.Null(McpHost.ParsePreamble("not json"u8.ToArray(), ""));
        }

        [Fact]
        public async Task ReadPreamble_WithoutPreamble_KeepsFirstLine()
        {
            var bytes = "{\"jsonrpc\":\"2.0\",\"id\":1}\n{\"next\":1}\n"u8.ToArray();
            var (session, input) = await McpHost.ReadPreambleAsync(new MemoryStream(bytes), "d", CancellationToken.None);
            Assert.Empty(session.Toolsets);
            using var reader = new StreamReader(input, Encoding.UTF8);
            Assert.Equal(Encoding.UTF8.GetString(bytes), await reader.ReadToEndAsync());
        }

        [Fact]
        public async Task ReadPreamble_WithPreamble_SkipsIt()
        {
            var bytes = "{\"ppdeditorRelay\":{\"version\":1,\"toolsets\":[\"core\"]}}\n{\"next\":1}\n"u8.ToArray();
            var (session, input) = await McpHost.ReadPreambleAsync(new MemoryStream(bytes), "d", CancellationToken.None);
            Assert.Equal(["core"], session.Toolsets);
            using var reader = new StreamReader(input, Encoding.UTF8);
            Assert.Equal("{\"next\":1}\n", await reader.ReadToEndAsync());
        }

        [Fact]
        public async Task ReadPreamble_EmptyStream_ReturnsNull()
        {
            var (_, input) = await McpHost.ReadPreambleAsync(new MemoryStream(), "d", CancellationToken.None);
            Assert.Null(input);
        }

        [Fact]
        public void RequestState_VerifiesOnlyTheSameToolArgsAndKey()
        {
            var key = new byte[32];
            key[0] = 1;
            var args = new { path = "a.ppdproj" };
            var state = UnsavedGuard.CreateState(key, "project_open", args);
            Assert.True(UnsavedGuard.VerifyState(key, "project_open", new { path = "a.ppdproj" }, state));
            Assert.False(UnsavedGuard.VerifyState(key, "project_open", new { path = "b.ppdproj" }, state));
            Assert.False(UnsavedGuard.VerifyState(key, "project_new", args, state));
            Assert.False(UnsavedGuard.VerifyState(new byte[32], "project_open", args, state));
            Assert.False(UnsavedGuard.VerifyState(key, "project_open", args, "garbage"));
            Assert.False(UnsavedGuard.VerifyState(key, "project_open", args, null));
        }

        [Fact]
        public async Task Jobs_CompleteFailAndCancel()
        {
            var jobs = new JobManager();
            var done = jobs.Start("a", job => Task.FromResult<object>(42));
            var failed = jobs.Start("b", job => throw McpToolException.InvalidArgument("bad"));
            var gate = new TaskCompletionSource();
            var canceled = jobs.Start("c", async job =>
            {
                job.Report(1, 2, "half");
                gate.SetResult();
                await Task.Delay(Timeout.Infinite, job.CancellationToken);
                return null;
            });
            await gate.Task;
            jobs.CancelAll();
            Assert.True(SpinWait.SpinUntil(() => canceled.Status != JobStatus.Running, 5000));

            Assert.Equal(JobStatus.Succeeded, done.Status);
            Assert.Equal(42, done.Result);
            Assert.Equal(JobStatus.Failed, failed.Status);
            Assert.Equal(ErrorCodes.InvalidArgument, failed.Error.Code);
            Assert.Equal(JobStatus.Canceled, canceled.Status);
            Assert.Equal(1, canceled.Progress);
            Assert.Same(done, jobs.Find(done.Id));
            Assert.Equal(3, jobs.Jobs.Length);
        }
    }

    /// <summary>
    /// ツールの処理を UI のスレッドで 1 つずつ実行する部分（EditorDispatcher）のテストです。
    /// </summary>
    public sealed class McpDispatcherTests : IDisposable
    {
        readonly DispatcherThread thread = new();
        readonly FakeEditorState state = new();
        readonly EditorDispatcher dispatcher;

        public McpDispatcherTests()
        {
            dispatcher = new EditorDispatcher(thread.Dispatcher, state);
        }

        public void Dispose()
        {
            dispatcher.Dispose();
            thread.Dispose();
        }

        [Fact]
        public async Task Run_ExecutesOnUIThread()
        {
            var result = await dispatcher.RunAsync("t", true, () => thread.Dispatcher.CheckAccess(), CancellationToken.None);
            Assert.True(result);
        }

        [Fact]
        public async Task Run_Busy_RejectsOnlyMutating()
        {
            state.BusyReason = BusyReasons.Dragging;
            var error = await Assert.ThrowsAsync<McpToolException>(() => dispatcher.RunAsync("t", true, () => 1, CancellationToken.None));
            Assert.Equal(ErrorCodes.EditorBusy, error.Code);
            Assert.Equal(1, await dispatcher.RunAsync("t", false, () => 1, CancellationToken.None));
        }

        [Fact]
        public async Task Run_Exception_BecomesInternal()
        {
            var error = await Assert.ThrowsAsync<McpToolException>(() => dispatcher.RunAsync<int>("t", true, () => throw new InvalidOperationException("x"), CancellationToken.None));
            Assert.Equal(ErrorCodes.Internal, error.Code);
        }

        [Fact]
        public async Task Run_QueueTimeout_IsBusy()
        {
            dispatcher.QueueTimeout = TimeSpan.FromMilliseconds(100);
            using var release = new ManualResetEventSlim();
            var first = dispatcher.RunAsync("long", true, () => release.Wait(5000), CancellationToken.None);
            SpinWait.SpinUntil(() => dispatcher.RunningTool == "long", 5000);
            var error = await Assert.ThrowsAsync<McpToolException>(() => dispatcher.RunAsync("t", true, () => 1, CancellationToken.None));
            Assert.Equal(ErrorCodes.EditorBusy, error.Code);
            release.Set();
            Assert.True(await first);
        }

        [Fact]
        public async Task Run_DialogOpened_AnswersUnexpectedDialog()
        {
            dispatcher.DialogCheckInterval = TimeSpan.FromMilliseconds(20);
            var error = await Assert.ThrowsAsync<McpToolException>(() => dispatcher.RunAsync("t", true, () =>
            {
                // 処理の中でダイアログが開いた（メッセージを回して、タイマーを動かす）
                state.Modal = true;
                var frame = new DispatcherFrame();
                var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(300), DispatcherPriority.Normal, (s, e) => frame.Continue = false, Dispatcher.CurrentDispatcher);
                Dispatcher.PushFrame(frame);
                timer.Stop();
                state.Modal = false;
                return 1;
            }, CancellationToken.None));
            Assert.Equal(ErrorCodes.UnexpectedDialog, error.Code);
            // ダイアログが開いている間は、待たずに editor_busy を返す
            var busy = await Assert.ThrowsAsync<McpToolException>(() => dispatcher.RunAsync("t", true, () => 2, CancellationToken.None));
            Assert.Equal(ErrorCodes.EditorBusy, busy.Code);
            // ダイアログが閉じたら、次の処理ができる
            var deadline = DateTime.Now.AddSeconds(5);
            while (true)
            {
                try
                {
                    Assert.Equal(2, await dispatcher.RunAsync("t", true, () => 2, CancellationToken.None));
                    break;
                }
                catch (McpToolException e) when (e.Code == ErrorCodes.EditorBusy && DateTime.Now < deadline)
                {
                    await Task.Delay(50);
                }
            }
        }
    }

    /// <summary>
    /// MCP のサーバーとクライアントをメモリーの中でつないで、プロトコルを確かめます。
    /// </summary>
    public sealed class McpServerTests : IDisposable
    {
        readonly DispatcherThread thread = new();
        readonly FakeEditorState state = new();
        readonly McpServices services;

        public McpServerTests()
        {
            services = new McpServices
            {
                Dispatcher = new EditorDispatcher(thread.Dispatcher, state),
                Tools = McpTools.CreateRegistry(),
                History = new McpHistory(),
                Jobs = new JobManager(),
            };
        }

        public void Dispose()
        {
            services.Dispatcher.Dispose();
            thread.Dispose();
        }

        sealed class Connection : IAsyncDisposable
        {
            public McpClient Client { get; init; }

            public McpServer Server { get; init; }

            public CancellationTokenSource Cancellation { get; init; }

            public Task Running { get; init; }

            public Stream[] Streams { get; init; }

            public async ValueTask DisposeAsync()
            {
                await Client.DisposeAsync();
                Cancellation.Cancel();
                try
                {
                    await Running;
                }
                catch (OperationCanceledException)
                {
                }
                await Server.DisposeAsync();
                foreach (var stream in Streams)
                {
                    stream.Dispose();
                }
                Cancellation.Dispose();
            }
        }

        private async Task<Connection> ConnectAsync(string protocolVersion, params string[] toolsets)
        {
            var toServer = new AnonymousPipeServerStream(PipeDirection.Out);
            var serverInput = new AnonymousPipeClientStream(PipeDirection.In, toServer.ClientSafePipeHandle);
            var toClient = new AnonymousPipeServerStream(PipeDirection.Out);
            var clientInput = new AnonymousPipeClientStream(PipeDirection.In, toClient.ClientSafePipeHandle);
            var options = McpServerFactory.CreateOptions(services, new McpSessionInfo { Toolsets = toolsets });
            var server = McpServer.Create(new StreamServerTransport(serverInput, toClient, "PPDEditor", NullLoggerFactory.Instance), options, NullLoggerFactory.Instance, null);
            var cancellation = new CancellationTokenSource();
            var running = server.RunAsync(cancellation.Token);
            var client = await McpClient.CreateAsync(new StreamClientTransport(toServer, clientInput, NullLoggerFactory.Instance),
                new McpClientOptions { ProtocolVersion = protocolVersion, ClientInfo = new Implementation { Name = "test", Version = "1.0" } },
                NullLoggerFactory.Instance, CancellationToken.None);
            return new Connection
            {
                Client = client,
                Server = server,
                Cancellation = cancellation,
                Running = running,
                Streams = [toServer, serverInput, toClient, clientInput],
            };
        }

        [Theory]
        [InlineData(null, "2026-07-28")]
        [InlineData("2025-06-18", "2025-06-18")]
        public async Task ListTools_BothProtocolVersions(string requested, string negotiated)
        {
            await using var connection = await ConnectAsync(requested);
            Assert.Equal(negotiated, connection.Client.NegotiatedProtocolVersion);
            Assert.Equal("PPDEditor", connection.Client.ServerInfo.Name);
            var tools = await connection.Client.ListToolsAsync(cancellationToken: CancellationToken.None);
            Assert.Equal(services.Tools.Tools.Select(t => t.Name).OrderBy(n => n, StringComparer.Ordinal), tools.Select(t => t.Name).OrderBy(n => n, StringComparer.Ordinal));
        }

        [Fact]
        public async Task ListTools_FilteredByToolsets()
        {
            await using var connection = await ConnectAsync(null, Toolsets.Core);
            var tools = await connection.Client.ListToolsAsync(cancellationToken: CancellationToken.None);
            Assert.Equal(services.Tools.Filter([Toolsets.Core]).Length, tools.Count);
        }

        [Fact]
        public async Task CallTool_NoProject_ReturnsToolError()
        {
            await using var connection = await ConnectAsync(null);
            var result = await connection.Client.CallToolAsync("marks_list", new Dictionary<string, object>(), cancellationToken: CancellationToken.None);
            Assert.True(result.IsError);
            Assert.Equal(ErrorCodes.NoProject, McpServerFactory.ReadError(result).Code);
        }

        [Fact]
        public async Task CallTool_Busy_ReturnsEditorBusy()
        {
            state.IsProjectLoaded = true;
            state.BusyReason = BusyReasons.CommandRunning;
            await using var connection = await ConnectAsync("2025-06-18");
            var result = await connection.Client.CallToolAsync("layers_add", new Dictionary<string, object>(), cancellationToken: CancellationToken.None);
            Assert.True(result.IsError);
            Assert.Equal(ErrorCodes.EditorBusy, McpServerFactory.ReadError(result).Code);
        }

        [Fact]
        public async Task CallTool_InvalidArguments_ReturnsInvalidArgument()
        {
            await using var connection = await ConnectAsync(null);
            var result = await connection.Client.CallToolAsync("marks_list", new Dictionary<string, object> { ["unknown"] = 1 }, cancellationToken: CancellationToken.None);
            Assert.True(result.IsError);
            Assert.Equal(ErrorCodes.InvalidArgument, McpServerFactory.ReadError(result).Code);
        }

        [Fact]
        public async Task CallTool_UnknownTool_IsProtocolError()
        {
            await using var connection = await ConnectAsync(null);
            await Assert.ThrowsAsync<McpProtocolException>(() => connection.Client.CallToolAsync("no_such_tool", new Dictionary<string, object>(), cancellationToken: CancellationToken.None).AsTask());
        }

        [Fact]
        public void ToResult_PutsJsonInTextAndStructuredContent()
        {
            var result = McpServerFactory.ToResult(new EditResult { OperationId = "op-1" });
            var text = Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;
            Assert.Equal(text, result.StructuredContent.Value.GetRawText());
            Assert.Contains("\"operationId\":\"op-1\"", text);
            Assert.DoesNotContain("messages", text);
        }
    }
}
