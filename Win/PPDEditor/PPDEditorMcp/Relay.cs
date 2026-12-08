using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace PPDEditorMcp
{
    /// <summary>
    /// クライアント（標準入出力）とエディター（パイプ）の間で、1 行ずつの JSON-RPC のメッセージを流します。
    /// </summary>
    /// <remarks>
    /// 中身は変えずにそのまま流す。読むのは id と method だけで、次のために使う。
    /// <list type="bullet">
    /// <item>エディターにつながらないときに、リクエストへ JSON-RPC のエラー（-32000）を返す。</item>
    /// <item>接続が切れたときに、答えをもらっていないリクエストへエラーを返す。</item>
    /// <item>つなぎ直したときに、最初の initialize と notifications/initialized を送り直す（古いプロトコルのクライアントのため。答えは捨てる）。</item>
    /// </list>
    /// </remarks>
    internal sealed class Relay(Stream input, Stream output, Func<CancellationToken, Task<Stream>> connect, string preamble) : IDisposable
    {
        public const int NotConnectedCode = -32000;
        public const string NotRunningMessage = "PPDEditor is not running, or its MCP server is turned off. Start PPDEditor and check Others > MCP server, or start the relay with --launch.";
        public const string ClosedMessage = "The connection to PPDEditor was closed before it answered (the editor was closed, or the connection was denied).";
        static readonly TimeSpan ReplayTimeout = TimeSpan.FromSeconds(70);

        readonly SemaphoreSlim outputGate = new(1, 1);
        readonly Lock gate = new();
        readonly HashSet<string> pending = [];
        Connection current;
        byte[] initializeLine;
        string initializeId;
        byte[] initializedLine;

        sealed class Connection(Stream pipe)
        {
            public Stream Pipe { get; } = pipe;

            public LineReader Reader { get; } = new(pipe);
        }

        /// <summary>
        /// 標準入力が終わるまで流します。
        /// </summary>
        public async Task RunAsync(CancellationToken cancellationToken)
        {
            var reader = new LineReader(input);
            while (true)
            {
                var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                if (line == null)
                {
                    break;
                }
                if (IsBlank(line))
                {
                    continue;
                }
                var (id, method) = JsonRpc.Inspect(line);
                if (method == "initialize" && id != null)
                {
                    initializeLine = line;
                    initializeId = id;
                }
                else if (method == "notifications/initialized")
                {
                    initializedLine = line;
                }
                var isRequest = id != null && method != null;
                var error = await SendAsync(line, method, isRequest ? id : null, cancellationToken).ConfigureAwait(false);
                if (error != null && isRequest)
                {
                    await WriteOutputAsync(JsonRpc.Error(id, NotConnectedCode, error), cancellationToken).ConfigureAwait(false);
                }
            }
            Disconnect(null);
        }

        // 送ります。送れなかったときは、クライアントに返すエラーのメッセージ（答えを返し済みのときと、送れたときは null）
        private async Task<string> SendAsync(byte[] line, string method, string requestId, CancellationToken cancellationToken)
        {
            // 前からの接続が切れていたら（エディターを再起動したなど）、1 回だけつなぎ直す
            for (int attempt = 0; attempt < 2; attempt++)
            {
                var (connection, fresh) = await EnsureConnectedAsync(method, cancellationToken).ConfigureAwait(false);
                if (connection == null)
                {
                    return NotRunningMessage;
                }
                if (requestId != null)
                {
                    lock (gate)
                    {
                        pending.Add(requestId);
                    }
                }
                try
                {
                    await WriteLineAsync(connection.Pipe, line, cancellationToken).ConfigureAwait(false);
                    return null;
                }
                catch (Exception e) when (e is IOException or ObjectDisposedException)
                {
                    var owned = true;
                    if (requestId != null)
                    {
                        lock (gate)
                        {
                            owned = pending.Remove(requestId);
                        }
                    }
                    await FailAsync(Disconnect(connection)).ConfigureAwait(false);
                    if (!owned)
                    {
                        // 先に切断に気づいて、エラーを返し済み
                        return null;
                    }
                    if (fresh)
                    {
                        // つないだばかりの接続を閉じられた（エディターが接続を断ったなど）ので、つなぎ直さない
                        return ClosedMessage;
                    }
                }
            }
            return ClosedMessage;
        }

        // 接続を返します（つながらないときは null）。fresh は、今つないだか
        private async Task<(Connection Connection, bool Fresh)> EnsureConnectedAsync(string method, CancellationToken cancellationToken)
        {
            lock (gate)
            {
                if (current != null)
                {
                    return (current, false);
                }
            }
            Stream pipe;
            try
            {
                pipe = await connect(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or TimeoutException)
            {
                Log($"connect failed: {e.GetType().Name}");
                return (null, false);
            }
            if (pipe == null)
            {
                return (null, false);
            }
            var connection = new Connection(pipe);
            try
            {
                await WriteLineAsync(pipe, Encoding.UTF8.GetBytes(preamble), cancellationToken).ConfigureAwait(false);
                // 接続し直したときは、前に済ませた initialize を送り直す（今送るものが initialize なら要らない）
                if (initializeLine != null && method != "initialize")
                {
                    await WriteLineAsync(pipe, initializeLine, cancellationToken).ConfigureAwait(false);
                    if (!await SkipResponseAsync(connection.Reader, initializeId, cancellationToken).ConfigureAwait(false))
                    {
                        pipe.Dispose();
                        return (null, false);
                    }
                    if (initializedLine != null && method != "notifications/initialized")
                    {
                        await WriteLineAsync(pipe, initializedLine, cancellationToken).ConfigureAwait(false);
                    }
                }
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException)
            {
                pipe.Dispose();
                return (null, false);
            }
            lock (gate)
            {
                current = connection;
            }
            _ = PumpAsync(connection, cancellationToken);
            return (connection, true);
        }

        // 送り直した initialize の答えを読み捨てる（接続の確認を待つことがあるので、長めに待つ）
        private static async Task<bool> SkipResponseAsync(LineReader reader, string id, CancellationToken cancellationToken)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(ReplayTimeout);
            try
            {
                while (true)
                {
                    var line = await reader.ReadLineAsync(timeout.Token).ConfigureAwait(false);
                    if (line == null)
                    {
                        return false;
                    }
                    var (responseId, method) = JsonRpc.Inspect(line);
                    if (method == null && responseId == id)
                    {
                        return true;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                return false;
            }
        }

        // エディターからのメッセージを標準出力に流す
        private async Task PumpAsync(Connection connection, CancellationToken cancellationToken)
        {
            try
            {
                while (true)
                {
                    var line = await connection.Reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                    if (line == null)
                    {
                        break;
                    }
                    var (id, method) = JsonRpc.Inspect(line);
                    if (id != null && method == null)
                    {
                        lock (gate)
                        {
                            pending.Remove(id);
                        }
                    }
                    await WriteOutputAsync(line, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException)
            {
            }
            await FailAsync(Disconnect(connection)).ConfigureAwait(false);
        }

        // 答えをもらえなくなったリクエストに、エラーを返す
        private async Task FailAsync(string[] ids)
        {
            foreach (var id in ids)
            {
                try
                {
                    await WriteOutputAsync(JsonRpc.Error(id, NotConnectedCode, ClosedMessage), CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception e) when (e is IOException or ObjectDisposedException)
                {
                }
            }
        }

        // 接続を閉じて、答えをもらっていないリクエストを返す（connection が null のときは今の接続）
        private string[] Disconnect(Connection connection)
        {
            Connection closing;
            string[] unanswered;
            lock (gate)
            {
                if (current == null || (connection != null && current != connection))
                {
                    return [];
                }
                closing = current;
                current = null;
                unanswered = [.. pending];
                pending.Clear();
            }
            closing.Pipe.Dispose();
            Log("disconnected");
            return unanswered;
        }

        private async Task WriteOutputAsync(byte[] line, CancellationToken cancellationToken)
        {
            await outputGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await WriteLineAsync(output, line, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                outputGate.Release();
            }
        }

        private static async Task WriteLineAsync(Stream stream, byte[] line, CancellationToken cancellationToken)
        {
            await stream.WriteAsync(line, cancellationToken).ConfigureAwait(false);
            await stream.WriteAsync("\n"u8.ToArray(), cancellationToken).ConfigureAwait(false);
            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        private static bool IsBlank(byte[] line)
        {
            foreach (var b in line)
            {
                if (b != ' ' && b != '\t' && b != '\r')
                {
                    return false;
                }
            }
            return true;
        }

        private static void Log(string text)
        {
            try
            {
                Console.Error.WriteLine($"[PPDEditorMcp] {text}");
            }
            catch (IOException)
            {
            }
        }

        public void Dispose()
        {
            Disconnect(null);
            outputGate.Dispose();
        }
    }

    /// <summary>
    /// JSON-RPC のメッセージの、中継が使う部分です。
    /// </summary>
    internal static class JsonRpc
    {
        /// <summary>
        /// id（JSON のまま。数なら 1、文字列なら "a"）と method を読みます。ないときと読めないときは null。
        /// </summary>
        public static (string Id, string Method) Inspect(byte[] line)
        {
            try
            {
                using var document = JsonDocument.Parse(line);
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    return (null, null);
                }
                string id = null;
                if (root.TryGetProperty("id", out var idElement) && idElement.ValueKind is JsonValueKind.Number or JsonValueKind.String)
                {
                    id = idElement.GetRawText();
                }
                var method = root.TryGetProperty("method", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : null;
                return (id, method);
            }
            catch (JsonException)
            {
                return (null, null);
            }
        }

        /// <summary>
        /// エラーの応答を作ります。
        /// </summary>
        /// <param name="id">JSON のままの id。</param>
        public static byte[] Error(string id, int code, string message)
        {
            var error = JsonSerializer.Serialize(new { code, message });
            return Encoding.UTF8.GetBytes($$"""{"jsonrpc":"2.0","id":{{id}},"error":{{error}}}""");
        }

        /// <summary>
        /// エディターに最初に送る前置きです。
        /// </summary>
        public static string Preamble(IReadOnlyList<string> toolsets)
        {
            return JsonSerializer.Serialize(new { ppdeditorRelay = new { version = 1, toolsets } });
        }
    }

    /// <summary>
    /// ストリームを 1 行（\n まで）ずつ読みます。行の終わりの \r\n と \n は含めない。
    /// </summary>
    internal sealed class LineReader(Stream stream)
    {
        readonly byte[] buffer = new byte[64 * 1024];
        int start;
        int end;

        /// <summary>
        /// 1 行を読みます。終わりに来たら null（最後の行に \n がなくても返す）。
        /// </summary>
        public async Task<byte[]> ReadLineAsync(CancellationToken cancellationToken)
        {
            MemoryStream partial = null;
            while (true)
            {
                var index = Array.IndexOf(buffer, (byte)'\n', start, end - start);
                if (index >= 0)
                {
                    var line = Take(partial, index - start);
                    start = index + 1;
                    return TrimCarriageReturn(line);
                }
                partial ??= new MemoryStream();
                partial.Write(buffer, start, end - start);
                start = end = 0;
                var read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    return partial.Length > 0 ? TrimCarriageReturn(partial.ToArray()) : null;
                }
                end = read;
            }
        }

        private byte[] Take(MemoryStream partial, int count)
        {
            if (partial == null || partial.Length == 0)
            {
                return buffer.AsSpan(start, count).ToArray();
            }
            partial.Write(buffer, start, count);
            return partial.ToArray();
        }

        private static byte[] TrimCarriageReturn(byte[] line)
        {
            return line.Length > 0 && line[^1] == '\r' ? line[..^1] : line;
        }
    }
}
