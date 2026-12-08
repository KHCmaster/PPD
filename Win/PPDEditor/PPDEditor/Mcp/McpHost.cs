using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Server;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace PPDEditor.Mcp
{
    /// <summary>
    /// 接続の確認の内容です。
    /// </summary>
    /// <param name="ClientProcessId">パイプの相手（中継）のプロセスの ID。</param>
    /// <param name="Description">相手のプロセスと、その親のプロセスの名前。</param>
    internal sealed record McpConnectionRequest(int ClientProcessId, string Description);

    /// <summary>
    /// 名前付きパイプで MCP の接続を待ち、接続ごとにサーバーを動かします。
    /// </summary>
    /// <remarks>
    /// パイプは \\.\pipe\PPDEditor.Mcp.&lt;PID&gt;（今のユーザーだけ、同時に 4 つまで）。
    /// 接続の最初の行が中継の前置き（{"ppdeditorRelay":{...}}）なら読み、残りを MCP のストリームとして扱う。
    /// </remarks>
    internal sealed class McpHost : IDisposable
    {
        public const string PipePrefix = "PPDEditor.Mcp.";
        const int MaxConnections = 4;
        const int PipeBufferSize = 64 * 1024;
        static readonly TimeSpan ConfirmTimeout = TimeSpan.FromSeconds(60);

        readonly Dispatcher dispatcher;
        readonly Lock gate = new();
        readonly List<Connection> connections = [];
        CancellationTokenSource cancellation;
        Task acceptTask;
        string projectPath = "";
        DateTime lastActive = DateTime.Now;
        int connectionNumber;

        sealed class Connection
        {
            public required NamedPipeServerStream Pipe { get; init; }

            public string Description { get; set; } = "";

            public McpServer Server { get; set; }

            public int Number { get; init; }
        }

        public McpHost(Dispatcher dispatcher, McpServices services)
        {
            this.dispatcher = dispatcher;
            Services = services;
            Services.Dispatcher.RunningToolChanged += (sender, e) => OnStateChanged();
        }

        public McpServices Services { get; }

        public static string PipeName
        {
            get { return PipePrefix + Environment.ProcessId; }
        }

        /// <summary>
        /// 動いているかです。
        /// </summary>
        public bool IsRunning
        {
            get { return cancellation != null; }
        }

        /// <summary>
        /// 接続の数です。
        /// </summary>
        public int ConnectionCount
        {
            get
            {
                lock (gate)
                {
                    return connections.Count(c => c.Server != null);
                }
            }
        }

        /// <summary>
        /// 接続しているクライアントの説明です。
        /// </summary>
        public string[] ConnectionDescriptions
        {
            get
            {
                lock (gate)
                {
                    return [.. connections.Where(c => c.Server != null).Select(c => c.Description)];
                }
            }
        }

        /// <summary>
        /// 新しい接続を許すかを聞きます（UI のスレッドで呼ぶ）。null のときは確かめずに許す。
        /// </summary>
        public Func<McpConnectionRequest, CancellationToken, Task<bool>> ConfirmConnection { get; set; }

        /// <summary>
        /// 状態（動いているか、接続の数、実行中のツール）が変わったときに起こります（UI のスレッドで起こる）。
        /// </summary>
        public event EventHandler StateChanged;

        public void Start()
        {
            if (IsRunning)
            {
                return;
            }
            cancellation = new CancellationTokenSource();
            acceptTask = AcceptLoopAsync(cancellation.Token);
            WriteInstanceFile();
            McpLog.Write($"host start {PipeName}");
            OnStateChanged();
        }

        public void Stop()
        {
            if (!IsRunning)
            {
                return;
            }
            Services.CancelAllCalls();
            cancellation.Cancel();
            Connection[] current;
            lock (gate)
            {
                current = [.. connections];
                connections.Clear();
            }
            foreach (var connection in current)
            {
                try
                {
                    connection.Pipe.Dispose();
                }
                catch (IOException)
                {
                }
            }
            cancellation.Dispose();
            cancellation = null;
            acceptTask = null;
            DeleteInstanceFile();
            McpLog.Write("host stop");
            OnStateChanged();
        }

        public void Dispose()
        {
            Stop();
        }

        /// <summary>
        /// 開いているプロジェクトが変わったことを、インスタンスのファイルに書きます。
        /// </summary>
        public void SetProject(string path)
        {
            projectPath = path ?? "";
            if (IsRunning)
            {
                WriteInstanceFile();
            }
        }

        /// <summary>
        /// ウィンドウがアクティブになったことを、インスタンスのファイルに書きます（中継が、最後にアクティブになったエディターを選ぶ）。
        /// </summary>
        public void Activated()
        {
            lastActive = DateTime.Now;
            if (IsRunning)
            {
                WriteInstanceFile();
            }
        }

        private async Task AcceptLoopAsync(CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                NamedPipeServerStream pipe;
                try
                {
                    // バッファーを付けて、接続を確かめている間も、中継の書き込みが止まらないようにする
                    pipe = new NamedPipeServerStream(PipeName, PipeDirection.InOut, MaxConnections, PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, PipeBufferSize, PipeBufferSize);
                }
                catch (IOException)
                {
                    // すべてのインスタンスが使われているときは、空くのを待つ
                    await DelayAsync(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
                    continue;
                }
                try
                {
                    await pipe.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (Exception e) when (e is OperationCanceledException or IOException or ObjectDisposedException)
                {
                    pipe.Dispose();
                    if (cancellationToken.IsCancellationRequested)
                    {
                        break;
                    }
                    continue;
                }
                _ = HandleConnectionAsync(pipe, cancellationToken);
            }
        }

        private static async Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
        {
            try
            {
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        private async Task HandleConnectionAsync(NamedPipeServerStream pipe, CancellationToken cancellationToken)
        {
            var connection = new Connection { Pipe = pipe, Number = Interlocked.Increment(ref connectionNumber) };
            McpLog.Write($"connection {connection.Number} accepted");
            lock (gate)
            {
                connections.Add(connection);
            }
            try
            {
                var clientProcessId = GetClientProcessId(pipe);
                connection.Description = ProcessDescriptions.Describe(clientProcessId);
                var (session, input) = await ReadPreambleAsync(pipe, connection.Description, cancellationToken).ConfigureAwait(false);
                if (input == null)
                {
                    return;
                }
                if (!await ConfirmAsync(new McpConnectionRequest(clientProcessId, connection.Description), cancellationToken).ConfigureAwait(false))
                {
                    McpLog.Write($"connection {connection.Number} rejected");
                    return;
                }
                var options = McpServerFactory.CreateOptions(Services, session);
                var transport = new StreamServerTransport(input, pipe, "PPDEditor", NullLoggerFactory.Instance);
                await using var server = McpServer.Create(transport, options, NullLoggerFactory.Instance, null);
                connection.Server = server;
                McpLog.Write($"connection {connection.Number} open");
                OnStateChanged();
                await server.RunAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (e is OperationCanceledException or IOException or ObjectDisposedException)
            {
                // 切断と停止
                McpLog.Write($"connection {connection.Number} ended {e.GetType().Name}");
            }
            catch (Exception e)
            {
                McpLog.Write($"connection {connection.Number} error {e.GetType().Name}");
            }
            finally
            {
                lock (gate)
                {
                    connections.Remove(connection);
                }
                try
                {
                    pipe.Dispose();
                }
                catch (IOException)
                {
                }
                McpLog.Write($"connection {connection.Number} closed");
                OnStateChanged();
            }
        }

        private static int GetClientProcessId(NamedPipeServerStream pipe)
        {
            return NativeMethods.GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var id) ? (int)id : 0;
        }

        /// <summary>
        /// 最初の行が中継の前置きなら読みます。前置きでなければ、読んだ分を先に返すストリームにします。
        /// </summary>
        /// <returns>接続の情報と、MCP のストリームの入力（接続が切れたときは null）。</returns>
        internal static async Task<(McpSessionInfo Session, Stream Input)> ReadPreambleAsync(Stream pipe, string description, CancellationToken cancellationToken)
        {
            var buffer = new MemoryStream();
            var one = new byte[1];
            while (buffer.Length < 64 * 1024)
            {
                var read = await pipe.ReadAsync(one, cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    return (null, null);
                }
                buffer.WriteByte(one[0]);
                if (one[0] == (byte)'\n')
                {
                    break;
                }
            }
            var bytes = buffer.ToArray();
            var session = ParsePreamble(bytes, description);
            if (session != null)
            {
                return (session, pipe);
            }
            return (new McpSessionInfo { ClientDescription = description }, new PrefixedStream(bytes, pipe));
        }

        /// <summary>
        /// 前置き（{"ppdeditorRelay":{"version":1,"toolsets":[...]}}）を読みます。前置きでなければ null。
        /// </summary>
        internal static McpSessionInfo ParsePreamble(byte[] line, string description)
        {
            try
            {
                using var document = JsonDocument.Parse(line);
                if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("ppdeditorRelay", out var relay))
                {
                    return null;
                }
                var toolsets = new List<string>();
                if (relay.TryGetProperty("toolsets", out var array) && array.ValueKind == JsonValueKind.Array)
                {
                    toolsets.AddRange(array.EnumerateArray().Where(t => t.ValueKind == JsonValueKind.String).Select(t => t.GetString()));
                }
                return new McpSessionInfo { Toolsets = toolsets, ClientDescription = description };
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private async Task<bool> ConfirmAsync(McpConnectionRequest request, CancellationToken cancellationToken)
        {
            var confirm = ConfirmConnection;
            if (confirm == null)
            {
                return true;
            }
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(ConfirmTimeout);
            try
            {
                var task = await dispatcher.InvokeAsync(() => confirm(request, timeout.Token));
                return await task.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return false;
            }
        }

        private void OnStateChanged()
        {
            if (dispatcher.CheckAccess())
            {
                StateChanged?.Invoke(this, EventArgs.Empty);
            }
            else if (!dispatcher.HasShutdownStarted)
            {
                dispatcher.BeginInvoke(() => StateChanged?.Invoke(this, EventArgs.Empty));
            }
        }

        #region インスタンスのファイル

        /// <summary>
        /// 起動しているエディターの情報を置くフォルダ（%LOCALAPPDATA%\PPDEditor\Mcp\instances）です。
        /// </summary>
        public static string InstancesDirectory
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PPDEditor", "Mcp", "instances"); }
        }

        private static string InstanceFilePath
        {
            get { return Path.Combine(InstancesDirectory, Environment.ProcessId + ".json"); }
        }

        private void WriteInstanceFile()
        {
            try
            {
                Directory.CreateDirectory(InstancesDirectory);
                var json = JsonSerializer.Serialize(new
                {
                    pid = Environment.ProcessId,
                    pipe = PipeName,
                    project = projectPath,
                    lastActive = lastActive.ToUniversalTime().ToString("o"),
                    version = McpServerFactory.ServerVersion,
                });
                File.WriteAllText(InstanceFilePath, json, new UTF8Encoding(false));
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        private static void DeleteInstanceFile()
        {
            try
            {
                if (File.Exists(InstanceFilePath))
                {
                    File.Delete(InstanceFilePath);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        #endregion
    }

    /// <summary>
    /// 先に読んだバイト列を返してから、元のストリームを読むストリームです。
    /// </summary>
    internal sealed class PrefixedStream(byte[] prefix, Stream inner) : Stream
    {
        int position;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (position < prefix.Length)
            {
                var length = Math.Min(count, prefix.Length - position);
                Array.Copy(prefix, position, buffer, offset, length);
                position += length;
                return length;
            }
            return inner.Read(buffer, offset, count);
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (position < prefix.Length)
            {
                var length = Math.Min(buffer.Length, prefix.Length - position);
                prefix.AsMemory(position, length).CopyTo(buffer);
                position += length;
                return length;
            }
            return await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            throw new NotSupportedException();
        }

        public override void SetLength(long value)
        {
            throw new NotSupportedException();
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            throw new NotSupportedException();
        }
    }

    /// <summary>
    /// プロセスの説明（名前と親のプロセスの名前）を作ります。
    /// </summary>
    internal static class ProcessDescriptions
    {
        public static string Describe(int processId)
        {
            if (processId <= 0)
            {
                return "?";
            }
            var name = GetName(processId);
            var parentId = ParentProcess.GetParentId(processId);
            var parentName = parentId > 0 ? GetName(parentId) : null;
            return parentName == null ? $"{name} ({processId})" : $"{name} ({processId}) <- {parentName} ({parentId})";
        }

        private static string GetName(int processId)
        {
            try
            {
                using var process = Process.GetProcessById(processId);
                return process.ProcessName;
            }
            catch (ArgumentException)
            {
                return "?";
            }
            catch (InvalidOperationException)
            {
                return "?";
            }
        }
    }
}
