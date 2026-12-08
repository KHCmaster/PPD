using PPDEditorMcp;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace UnitTests.PPDEditor
{
    /// <summary>
    /// MCP の中継（PPDEditorMcp）の引数、エディターの選び方、メッセージの流し方のテストです。
    /// </summary>
    public class McpRelayTests
    {
        static readonly TimeSpan timeout = TimeSpan.FromSeconds(10);

        [Fact]
        public void Options_ParsesAll()
        {
            var options = RelayOptions.Parse(["--pid", "12", "--project", "a.ppdproj", "--launch", "--toolsets", "core, chart,core"]);
            Assert.Equal(12, options.Pid);
            Assert.Equal("a.ppdproj", options.Project);
            Assert.True(options.Launch);
            Assert.Equal(["core", "chart"], options.Toolsets);
        }

        [Theory]
        [InlineData("--pid")]
        [InlineData("--pid", "x")]
        [InlineData("--pid", "0")]
        [InlineData("--unknown")]
        public void Options_Invalid_Throws(params string[] args)
        {
            Assert.Throws<ArgumentException>(() => RelayOptions.Parse(args));
        }

        [Fact]
        public void Instances_ParseAndSelect()
        {
            var a = EditorInstances.Parse("""{"pid":1,"pipe":"PPDEditor.Mcp.1","project":"C:\\p\\a.ppdproj","lastActive":"2026-01-01T00:00:00Z"}""");
            var b = EditorInstances.Parse("""{"pid":2,"pipe":"PPDEditor.Mcp.2","project":"","lastActive":"2026-01-02T00:00:00Z"}""");
            var dead = EditorInstances.Parse("""{"pid":3,"pipe":"PPDEditor.Mcp.3","project":"","lastActive":"2026-01-03T00:00:00Z"}""");
            Assert.Null(EditorInstances.Parse("""{"pipe":"x"}"""));
            Assert.Null(EditorInstances.Parse("broken"));
            EditorInstance[] all = [a, b, dead];
            bool Alive(int pid) => pid != 3;

            // 指定がなければ、動いているもののうち最後にアクティブになったもの
            Assert.Same(b, EditorInstances.Select(all, RelayOptions.Parse([]), Alive));
            Assert.Same(a, EditorInstances.Select(all, RelayOptions.Parse(["--pid", "1"]), Alive));
            Assert.Null(EditorInstances.Select(all, RelayOptions.Parse(["--pid", "3"]), Alive));
            Assert.Same(a, EditorInstances.Select(all, RelayOptions.Parse(["--project", "C:\\P\\A.ppdproj"]), Alive));
            Assert.Null(EditorInstances.Select(all, RelayOptions.Parse(["--project", "C:\\p\\other.ppdproj"]), Alive));
        }

        [Fact]
        public void JsonRpc_InspectAndError()
        {
            Assert.Equal(("1", "tools/list"), JsonRpc.Inspect("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}"""u8.ToArray()));
            Assert.Equal(("\"a\"", null), JsonRpc.Inspect("""{"jsonrpc":"2.0","id":"a","result":{}}"""u8.ToArray()));
            Assert.Equal((null, "notifications/initialized"), JsonRpc.Inspect("""{"jsonrpc":"2.0","method":"notifications/initialized"}"""u8.ToArray()));
            Assert.Equal((null, null), JsonRpc.Inspect("oops"u8.ToArray()));
            using var error = JsonDocument.Parse(JsonRpc.Error("\"a\"", -32000, "msg \"q\""));
            Assert.Equal("a", error.RootElement.GetProperty("id").GetString());
            Assert.Equal(-32000, error.RootElement.GetProperty("error").GetProperty("code").GetInt32());
            Assert.Equal("msg \"q\"", error.RootElement.GetProperty("error").GetProperty("message").GetString());
            Assert.Equal("""{"ppdeditorRelay":{"version":1,"toolsets":["core"]}}""", JsonRpc.Preamble(["core"]));
        }

        [Fact]
        public async Task LineReader_SplitsLinesAcrossReads()
        {
            var text = "a\r\n" + new string('b', 100_000) + "\nlast";
            var reader = new LineReader(new MemoryStream(Encoding.UTF8.GetBytes(text)));
            Assert.Equal("a", Encoding.UTF8.GetString(await reader.ReadLineAsync(CancellationToken.None)));
            Assert.Equal(100_000, (await reader.ReadLineAsync(CancellationToken.None)).Length);
            Assert.Equal("last", Encoding.UTF8.GetString(await reader.ReadLineAsync(CancellationToken.None)));
            Assert.Null(await reader.ReadLineAsync(CancellationToken.None));
        }

        [Fact]
        public async Task Relay_NoEditor_AnswersRequestsWithError()
        {
            var input = new MemoryStream(Encoding.UTF8.GetBytes("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\"}\n\n{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}\n{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/list\"}\n"));
            var output = new MemoryStream();
            using var relay = new Relay(input, output, _ => Task.FromResult<Stream>(null), "{}");
            await relay.RunAsync(CancellationToken.None);
            var lines = Encoding.UTF8.GetString(output.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal(2, lines.Length);
            foreach (var (line, id) in new[] { (lines[0], 1), (lines[1], 2) })
            {
                using var document = JsonDocument.Parse(line);
                Assert.Equal(id, document.RootElement.GetProperty("id").GetInt32());
                Assert.Equal(Relay.NotConnectedCode, document.RootElement.GetProperty("error").GetProperty("code").GetInt32());
            }
        }

        [Fact]
        public async Task Relay_ForwardsAndReplaysInitializeAfterReconnect()
        {
            var name = "PPDEditorMcpTest." + Guid.NewGuid().ToString("N");
            using var client = new ClientSide();
            var connects = 0;
            using var relay = new Relay(client.RelayInput, client.RelayOutput, async ct =>
            {
                connects++;
                var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.ConnectAsync(5000, ct);
                return pipe;
            }, JsonRpc.Preamble(["core"]));

            // 1 回目の接続: 前置き、initialize、initialized、リクエストが届き、答えはクライアントに返る
            var editor = new FakeEditor(name);
            var running = relay.RunAsync(CancellationToken.None);
            client.Send("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{}}""");
            await editor.AcceptAsync();
            Assert.Equal("""{"ppdeditorRelay":{"version":1,"toolsets":["core"]}}""", await editor.ReadAsync());
            Assert.Contains("\"initialize\"", await editor.ReadAsync());
            await editor.SendAsync("""{"jsonrpc":"2.0","id":1,"result":{"first":true}}""");
            Assert.Contains("\"first\":true", await client.ReadAsync());
            client.Send("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
            Assert.Contains("notifications/initialized", await editor.ReadAsync());
            client.Send("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");
            Assert.Contains("tools/list", await editor.ReadAsync());

            // エディターが答えずに閉じたら、答えのないリクエストにエラーを返す
            editor.Dispose();
            using (var closed = JsonDocument.Parse(await client.ReadAsync()))
            {
                Assert.Equal(2, closed.RootElement.GetProperty("id").GetInt32());
                Assert.Equal(Relay.ClosedMessage, closed.RootElement.GetProperty("error").GetProperty("message").GetString());
            }

            // 2 回目の接続: initialize と initialized を送り直し、その答えは捨てる
            editor = new FakeEditor(name);
            client.Send("""{"jsonrpc":"2.0","id":3,"method":"tools/list"}""");
            await editor.AcceptAsync();
            Assert.Contains("ppdeditorRelay", await editor.ReadAsync());
            Assert.Contains("\"initialize\"", await editor.ReadAsync());
            await editor.SendAsync("""{"jsonrpc":"2.0","id":1,"result":{"second":true}}""");
            Assert.Contains("notifications/initialized", await editor.ReadAsync());
            Assert.Contains("\"id\":3", await editor.ReadAsync());
            await editor.SendAsync("""{"jsonrpc":"2.0","id":3,"result":{"tools":[]}}""");
            var answer = await client.ReadAsync();
            Assert.Contains("\"id\":3", answer);
            Assert.Equal(2, connects);

            client.CloseInput();
            await running.WaitAsync(timeout);
            editor.Dispose();
        }

        [Fact]
        public async Task Relay_RejectedConnection_AnswersOnceWithoutReconnecting()
        {
            var name = "PPDEditorMcpTest." + Guid.NewGuid().ToString("N");
            using var client = new ClientSide();
            var connects = 0;
            using var relay = new Relay(client.RelayInput, client.RelayOutput, async ct =>
            {
                connects++;
                var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.ConnectAsync(5000, ct);
                return pipe;
            }, "{}");

            // エディターが接続を断る（読まずに閉じる）
            var editor = new FakeEditor(name);
            var running = relay.RunAsync(CancellationToken.None);
            client.Send("""{"jsonrpc":"2.0","id":5,"method":"initialize","params":{}}""");
            await editor.AcceptAsync();
            editor.Dispose();

            using (var answer = JsonDocument.Parse(await client.ReadAsync()))
            {
                Assert.Equal(5, answer.RootElement.GetProperty("id").GetInt32());
                Assert.Equal(Relay.NotConnectedCode, answer.RootElement.GetProperty("error").GetProperty("code").GetInt32());
            }
            client.CloseInput();
            await running.WaitAsync(timeout);
            Assert.Equal(1, connects);
        }

        /// <summary>
        /// 中継の標準入出力の、クライアントの側です。
        /// </summary>
        sealed class ClientSide : IDisposable
        {
            readonly AnonymousPipeServerStream toRelay = new(PipeDirection.Out);
            readonly AnonymousPipeServerStream fromRelay = new(PipeDirection.In);
            readonly LineReader reader;

            public ClientSide()
            {
                RelayInput = new AnonymousPipeClientStream(PipeDirection.In, toRelay.ClientSafePipeHandle);
                RelayOutput = new AnonymousPipeClientStream(PipeDirection.Out, fromRelay.ClientSafePipeHandle);
                reader = new LineReader(fromRelay);
            }

            public Stream RelayInput { get; }

            public Stream RelayOutput { get; }

            public void Send(string line)
            {
                var bytes = Encoding.UTF8.GetBytes(line + "\n");
                toRelay.Write(bytes);
                toRelay.Flush();
            }

            public async Task<string> ReadAsync()
            {
                return Encoding.UTF8.GetString(await reader.ReadLineAsync(CancellationToken.None).WaitAsync(timeout));
            }

            public void CloseInput()
            {
                toRelay.Dispose();
            }

            public void Dispose()
            {
                toRelay.Dispose();
                fromRelay.Dispose();
                RelayInput.Dispose();
                RelayOutput.Dispose();
            }
        }

        /// <summary>
        /// エディターの代わりの、パイプのサーバーです。
        /// </summary>
        sealed class FakeEditor(string name) : IDisposable
        {
            readonly NamedPipeServerStream pipe = new(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            LineReader reader;

            public async Task AcceptAsync()
            {
                await pipe.WaitForConnectionAsync().WaitAsync(timeout);
                reader = new LineReader(pipe);
            }

            public async Task<string> ReadAsync()
            {
                return Encoding.UTF8.GetString(await reader.ReadLineAsync(CancellationToken.None).WaitAsync(timeout));
            }

            public async Task SendAsync(string line)
            {
                await pipe.WriteAsync(Encoding.UTF8.GetBytes(line + "\n"));
                await pipe.FlushAsync();
            }

            public void Dispose()
            {
                pipe.Dispose();
            }
        }
    }
}
