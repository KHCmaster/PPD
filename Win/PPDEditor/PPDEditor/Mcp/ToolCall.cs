using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace PPDEditor.Mcp
{
    /// <summary>
    /// MCP のサーバーが使う、エディターの中の部品です。
    /// </summary>
    internal sealed class McpServices
    {
        public required EditorDispatcher Dispatcher { get; init; }

        public required ToolRegistry Tools { get; init; }

        public required McpHistory History { get; init; }

        public required JobManager Jobs { get; init; }

        /// <summary>
        /// MRTR の requestState に付ける署名の鍵です（起動ごとに作る）。
        /// </summary>
        public byte[] StateKey { get; } = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);

        readonly System.Collections.Concurrent.ConcurrentDictionary<CancellationTokenSource, byte> calls = new();

        /// <summary>
        /// ツールの呼び出しを覚えて、取り消せるようにします（ステータスバーのクリックで取り消す）。
        /// </summary>
        public CallCancellation TrackCall(CancellationToken cancellationToken)
        {
            var source = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            calls[source] = 0;
            return new CallCancellation(source, () => calls.TryRemove(source, out _));
        }

        /// <summary>
        /// 実行しているツールの呼び出しをすべて取り消します（長い処理は止まる。UI のスレッドで始めた短い処理は最後まで実行する）。
        /// </summary>
        public void CancelAllCalls()
        {
            foreach (var source in calls.Keys)
            {
                try
                {
                    source.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }
            }
            Jobs.CancelAll();
        }
    }

    /// <summary>
    /// 1 回のツールの呼び出しの取り消しです。
    /// </summary>
    internal sealed class CallCancellation(CancellationTokenSource source, Action remove) : IDisposable
    {
        public CancellationToken Token
        {
            get { return source.Token; }
        }

        public void Dispose()
        {
            remove();
            source.Dispose();
        }
    }

    /// <summary>
    /// 1 つの接続の情報です。
    /// </summary>
    internal sealed class McpSessionInfo
    {
        /// <summary>
        /// 公開する toolset（空のときはすべて）。
        /// </summary>
        public IReadOnlyCollection<string> Toolsets { get; init; } = [];

        /// <summary>
        /// 接続してきたプロセスの説明（ステータスバーなどに出す）。
        /// </summary>
        public string ClientDescription { get; init; } = "";
    }

    /// <summary>
    /// 1 回のツールの呼び出しです。
    /// </summary>
    internal sealed class ToolCall
    {
        public required ToolDefinition Tool { get; init; }

        public required McpServices Services { get; init; }

        public required McpSessionInfo Session { get; init; }

        /// <summary>
        /// 呼び出したサーバー（テストでは null のことがある）。
        /// </summary>
        public McpServer Server { get; init; }

        public CallToolRequestParams Params { get; init; }

        public CancellationToken CancellationToken { get; init; }

        /// <summary>
        /// UI のスレッドで実行している間の、元に戻す単位と問い合わせの代行です。
        /// </summary>
        public McpOperation Operation { get; internal set; }

        /// <summary>
        /// 結果に入れる知らせ（エディターが出そうとしたメッセージなど）です。
        /// </summary>
        public List<string> Messages { get; } = [];

        /// <summary>
        /// クライアントが、ユーザーに聞くこと（elicitation と MRTR）に対応しているかです。
        /// </summary>
        public bool CanElicit
        {
            get { return Server != null && Server.IsMrtrSupported && Server.ClientCapabilities?.Elicitation != null; }
        }

        /// <summary>
        /// 進捗を知らせます（クライアントが進捗のトークンを付けたときだけ）。
        /// </summary>
        public async Task ReportProgressAsync(double progress, double? total, string message)
        {
            if (Server == null || Params?.ProgressToken is not { } token)
            {
                return;
            }
            try
            {
                await Server.NotifyProgressAsync(token, new ProgressNotificationValue
                {
                    Progress = (float)progress,
                    Total = total == null ? null : (float)total.Value,
                    Message = message,
                }, null, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // 進捗を送れなくても、処理は続ける
            }
        }
    }
}
