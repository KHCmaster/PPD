using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace PPDEditorMcp
{
    /// <summary>
    /// MCP のクライアント（Claude Code など）から起動される中継です。
    /// 標準入出力を、起動している PPDEditor の名前付きパイプ（\\.\pipe\PPDEditor.Mcp.&lt;PID&gt;）につなぎます。
    /// </summary>
    static class Program
    {
        static readonly TimeSpan LaunchTimeout = TimeSpan.FromSeconds(60);
        const int ConnectTimeoutMilliseconds = 3000;

        static async Task<int> Main(string[] args)
        {
            RelayOptions options;
            try
            {
                options = RelayOptions.Parse(args);
            }
            catch (ArgumentException e)
            {
                await Console.Error.WriteLineAsync(e.Message);
                await Console.Error.WriteLineAsync(RelayOptions.Usage);
                return 2;
            }
            if (options.ShowHelp)
            {
                await Console.Error.WriteLineAsync(RelayOptions.Usage);
                return 0;
            }
            var connector = new EditorConnector(options);
            using var input = Console.OpenStandardInput();
            using var output = Console.OpenStandardOutput();
            using var relay = new Relay(input, output, connector.ConnectAsync, JsonRpc.Preamble(options.Toolsets));
            await relay.RunAsync(CancellationToken.None);
            return 0;
        }

        /// <summary>
        /// エディターを選んでパイプにつなぎます。
        /// </summary>
        sealed class EditorConnector(RelayOptions options)
        {
            bool launched;

            public async Task<Stream> ConnectAsync(CancellationToken cancellationToken)
            {
                var instance = Find();
                if (instance == null && options.Launch && options.Pid == null && !launched)
                {
                    launched = true;
                    instance = await LaunchAsync(cancellationToken);
                }
                if (instance == null)
                {
                    return null;
                }
                var pipe = new NamedPipeClientStream(".", instance.Pipe, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                try
                {
                    // CurrentUserOnly は、パイプを作ったのが今のユーザーかも確かめる
                    await pipe.ConnectAsync(ConnectTimeoutMilliseconds, cancellationToken);
                    // ほかのプロセスが同じ名前のパイプを先に作っていないか、サーバーのプロセスを確かめる
                    if (!NativeMethods.GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var serverPid) || serverPid != instance.Pid)
                    {
                        await Console.Error.WriteLineAsync("[PPDEditorMcp] the pipe does not belong to the editor");
                        await pipe.DisposeAsync();
                        return null;
                    }
                    return pipe;
                }
                catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException)
                {
                    await Console.Error.WriteLineAsync($"[PPDEditorMcp] connect failed: {e.GetType().Name}");
                    await pipe.DisposeAsync();
                    return null;
                }
            }

            private EditorInstance Find()
            {
                return EditorInstances.Select(EditorInstances.Load(EditorInstances.Directory), options, EditorInstances.IsEditorAlive);
            }

            // PPDEditor.exe -mcp を起動して、インスタンスのファイルができるまで待つ
            private static async Task<EditorInstance> LaunchAsync(CancellationToken cancellationToken)
            {
                var path = Path.Combine(AppContext.BaseDirectory, "PPDEditor.exe");
                if (!File.Exists(path))
                {
                    await Console.Error.WriteLineAsync("[PPDEditorMcp] PPDEditor.exe was not found next to the relay");
                    return null;
                }
                int pid;
                try
                {
                    // 標準入出力のハンドルを渡さないように、シェルで起動する（渡すと、中継が終わってもクライアントのパイプが閉じない）
                    using var process = Process.Start(new ProcessStartInfo(path, "-mcp")
                    {
                        UseShellExecute = true,
                        WorkingDirectory = AppContext.BaseDirectory,
                    });
                    pid = process?.Id ?? 0;
                }
                catch (System.ComponentModel.Win32Exception e)
                {
                    await Console.Error.WriteLineAsync($"[PPDEditorMcp] launch failed: {e.NativeErrorCode}");
                    return null;
                }
                var stopwatch = Stopwatch.StartNew();
                while (stopwatch.Elapsed < LaunchTimeout)
                {
                    await Task.Delay(500, cancellationToken);
                    var instance = EditorInstances.Load(EditorInstances.Directory).FirstOrDefault(i => i.Pid == pid);
                    if (instance != null)
                    {
                        return instance;
                    }
                }
                await Console.Error.WriteLineAsync("[PPDEditorMcp] the editor did not start its MCP server in time");
                return null;
            }
        }
    }
}
