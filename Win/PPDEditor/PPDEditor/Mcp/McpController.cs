using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace PPDEditor.Mcp
{
    /// <summary>
    /// 画面から MCP のサーバーを扱います（開始と停止、ステータスバーの表示、接続とファイルの場所の確認）。
    /// </summary>
    public sealed partial class McpController : ObservableObject, IDisposable
    {
        /// <summary>
        /// 確認の帯の中身が変わってから、ボタンを押せるようになるまでの時間です（読む前に、変わった確認に答えないように）。
        /// </summary>
        static readonly TimeSpan AnswerDelay = TimeSpan.FromSeconds(1);

        static readonly Lazy<bool> elevated = new(CheckElevated);

        readonly Dispatcher dispatcher;
        readonly Queue<PendingConfirmation> pending = new();
        readonly DispatcherTimer readyTimer;
        McpHost host;
        McpFileAccess fileAccess;
        string projectPath = "";
        bool disposed;

        /// <summary>
        /// ユーザーに確かめていることです（接続か、ファイルの場所）。
        /// </summary>
        /// <param name="folder">「フォルダーを常に許可」で許すフォルダー（そのボタンを出さないときは null）。</param>
        sealed class PendingConfirmation(string text, string folder)
        {
            public string Text { get; } = text;

            public string Folder { get; } = folder;

            public TaskCompletionSource<McpFileAccessAnswer> Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        public McpController(Dispatcher dispatcher)
        {
            this.dispatcher = dispatcher;
            readyTimer = new DispatcherTimer(AnswerDelay, DispatcherPriority.Normal, (sender, e) =>
            {
                readyTimer.Stop();
                IsConfirmReady = true;
            }, dispatcher);
            readyTimer.Stop();
        }

        /// <summary>
        /// コマンドラインで -mcp を指定したかです（設定は変えずに、今回だけサーバーを動かす）。
        /// </summary>
        public static bool IsRequestedByCommandLine
        {
            get
            {
                return Environment.GetCommandLineArgs().Skip(1)
                    .Any(a => string.Equals(a, "-mcp", StringComparison.OrdinalIgnoreCase) || string.Equals(a, "/mcp", StringComparison.OrdinalIgnoreCase));
            }
        }

        /// <summary>
        /// エディターが管理者として動いているかです（MCP の相手も、管理者の権限でファイルを読み書きできてしまう）。
        /// </summary>
        public static bool IsElevated
        {
            get { return elevated.Value; }
        }

        /// <summary>
        /// サーバーが動いているかです。メニューから変えると、設定（EnableMcpServer）も変わります。
        /// </summary>
        public bool IsRunning
        {
            get { return host != null && host.IsRunning; }
            set
            {
                if (value == IsRunning)
                {
                    return;
                }
                PPDStaticSetting.EnableMcpServer = value;
                if (value)
                {
                    Start();
                }
                else
                {
                    Stop();
                }
            }
        }

        /// <summary>
        /// ステータスバーの表示です（止まっているときは空）。
        /// </summary>
        [ObservableProperty]
        public partial string StatusText { get; set; } = "";

        /// <summary>
        /// 確かめていることの説明です（確かめていないときは null）。
        /// </summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsConfirming))]
        public partial string ConfirmText { get; set; }

        /// <summary>
        /// 帯に出している確認です（ボタンの CommandParameter。押したときに、出していたものにだけ答える）。
        /// </summary>
        [ObservableProperty]
        public partial object CurrentConfirmation { get; set; }

        /// <summary>
        /// 「フォルダーを常に許可」のボタンを出すかです。
        /// </summary>
        [ObservableProperty]
        public partial bool CanAllowFolder { get; set; }

        /// <summary>
        /// 確認のボタンを押せるかです（帯の中身が変わってから少し待つ）。
        /// </summary>
        [ObservableProperty]
        [NotifyCanExecuteChangedFor(nameof(AllowCommand), nameof(AllowFolderCommand), nameof(DenyCommand))]
        public partial bool IsConfirmReady { get; set; }

        /// <summary>
        /// 確かめているか（確認の帯を出すか）です。
        /// </summary>
        public bool IsConfirming
        {
            get { return ConfirmText != null; }
        }

        /// <summary>
        /// 起動したときに、設定かコマンドラインで有効ならサーバーを動かします。
        /// </summary>
        public void StartIfEnabled()
        {
            if (PPDStaticSetting.EnableMcpServer || IsRequestedByCommandLine)
            {
                Start();
            }
        }

        /// <summary>
        /// 設定の画面で変えた設定を反映します。
        /// </summary>
        /// <param name="wasEnabled">変える前の EnableMcpServer。</param>
        public void ApplySettings(bool wasEnabled)
        {
            McpLog.Enabled = PPDStaticSetting.McpLog;
            if (PPDStaticSetting.EnableMcpServer != wasEnabled)
            {
                if (PPDStaticSetting.EnableMcpServer)
                {
                    Start();
                }
                else
                {
                    Stop();
                }
            }
        }

        /// <summary>
        /// 開いているプロジェクトが変わったときに呼びます。
        /// </summary>
        public void SetProject(string path)
        {
            projectPath = path;
            host?.SetProject(path);
        }

        /// <summary>
        /// ウィンドウがアクティブになったときに呼びます。
        /// </summary>
        public void Activated()
        {
            host?.Activated();
        }

        private void Start()
        {
            if (disposed || IsRunning)
            {
                return;
            }
            McpLog.Enabled = PPDStaticSetting.McpLog;
            if (host == null)
            {
                var services = new McpServices
                {
                    Dispatcher = new EditorDispatcher(dispatcher, new EditorState()),
                    Tools = Tools.McpTools.CreateRegistry(),
                    History = new McpHistory(),
                    Jobs = new JobManager(),
                };
                host = new McpHost(dispatcher, services)
                {
                    ConfirmConnection = ConfirmConnectionAsync,
                };
                host.StateChanged += (sender, e) => UpdateStatus();
                fileAccess = new McpFileAccess
                {
                    // ツールを UI のスレッドに渡す前に呼ばれる
                    Confirm = (request, cancellationToken) => dispatcher.InvokeAsync(() => ConfirmFileAccessAsync(request, cancellationToken)).Task.Unwrap(),
                    AddAllowedFolder = folder => dispatcher.BeginInvoke(() => AddAllowedFolder(folder)),
                };
            }
            McpFileAccess.Current = fileAccess;
            host.SetProject(projectPath);
            host.Start();
            if (IsElevated)
            {
                McpLog.Write("host running elevated");
            }
            UpdateStatus();
        }

        private void Stop()
        {
            if (host == null)
            {
                return;
            }
            host.Services.Jobs.CancelAll();
            host.Stop();
            // 止めたら、この起動の間に許したファイルの場所も忘れる
            fileAccess?.ClearGrants();
            if (McpFileAccess.Current == fileAccess)
            {
                McpFileAccess.Current = null;
            }
            while (pending.Count > 0)
            {
                pending.Dequeue().Answer.TrySetResult(McpFileAccessAnswer.Deny);
            }
            UpdateConfirm();
            UpdateStatus();
        }

        public void Dispose()
        {
            if (disposed)
            {
                return;
            }
            Stop();
            readyTimer.Stop();
            if (host != null)
            {
                host.Dispose();
                host.Services.Dispatcher.Dispose();
                host = null;
            }
            disposed = true;
        }

        private void UpdateStatus()
        {
            OnPropertyChanged(nameof(IsRunning));
            if (!IsRunning)
            {
                StatusText = "";
                return;
            }
            var tool = host.Services.Dispatcher.RunningTool;
            var count = host.ConnectionCount;
            var text = tool != null
                ? String.Format(McpToolException.Text("McpStatusRunning"), tool)
                : count > 0
                    ? String.Format(McpToolException.Text("McpStatusConnected"), count)
                    : McpToolException.Text("McpStatusIdle");
            StatusText = IsElevated ? String.Format(McpToolException.Text("McpStatusElevated"), text) : text;
        }

        /// <summary>
        /// 実行中の MCP の操作をすべて取り消します（ステータスバーをクリックしたとき）。
        /// </summary>
        [RelayCommand]
        private void CancelCalls()
        {
            if (host == null)
            {
                return;
            }
            host.Services.CancelAllCalls();
            host.Services.Jobs.CancelAll();
        }

        // 確かめない設定なら、すぐに許す
        private async Task<bool> ConfirmConnectionAsync(McpConnectionRequest request, CancellationToken cancellationToken)
        {
            if (!PPDStaticSetting.McpConfirmConnections)
            {
                return true;
            }
            var text = String.Format(McpToolException.Text("McpConfirmConnection"), request.Description);
            return await Enqueue(new PendingConfirmation(WithElevationWarning(text), null), cancellationToken) == McpFileAccessAnswer.Allow;
        }

        private Task<McpFileAccessAnswer> ConfirmFileAccessAsync(McpFileAccessRequest request, CancellationToken cancellationToken)
        {
            var key = request.Kind switch
            {
                McpPathKind.Read => "McpConfirmFileRead",
                McpPathKind.WriteFile => "McpConfirmFileWrite",
                McpPathKind.WriteFolder => "McpConfirmFolderWrite",
                _ => "McpConfirmProject",
            };
            var text = String.Format(McpToolException.Text(key), request.Tool, request.Path);
            return Enqueue(new PendingConfirmation(WithElevationWarning(text), request.Folder), cancellationToken);
        }

        private static string WithElevationWarning(string text)
        {
            return IsElevated ? text + " " + McpToolException.Text("McpElevatedWarning") : text;
        }

        private Task<McpFileAccessAnswer> Enqueue(PendingConfirmation confirmation, CancellationToken cancellationToken)
        {
            if (!IsRunning)
            {
                return Task.FromResult(McpFileAccessAnswer.Deny);
            }
            pending.Enqueue(confirmation);
            UpdateConfirm();
            var registration = cancellationToken.Register(() => dispatcher.BeginInvoke(() => Answer(confirmation, McpFileAccessAnswer.Deny)));
            _ = confirmation.Answer.Task.ContinueWith(_ => registration.Dispose(), TaskScheduler.Default);
            return confirmation.Answer.Task;
        }

        private static void AddAllowedFolder(string folder)
        {
            if (!PPDStaticSetting.McpAllowedFolders.Any(f => string.Equals(f.TrimEnd('\\'), folder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)))
            {
                PPDStaticSetting.McpAllowedFolders = [.. PPDStaticSetting.McpAllowedFolders, folder];
            }
        }

        private bool CanAnswer(object confirmation)
        {
            return IsConfirmReady && confirmation != null && pending.Count > 0 && ReferenceEquals(confirmation, pending.Peek());
        }

        private bool CanAllowFolderOf(object confirmation)
        {
            return CanAnswer(confirmation) && ((PendingConfirmation)confirmation).Folder != null;
        }

        [RelayCommand(CanExecute = nameof(CanAnswer))]
        private void Allow(object confirmation)
        {
            Answer((PendingConfirmation)confirmation, McpFileAccessAnswer.Allow);
        }

        [RelayCommand(CanExecute = nameof(CanAllowFolderOf))]
        private void AllowFolder(object confirmation)
        {
            Answer((PendingConfirmation)confirmation, McpFileAccessAnswer.AllowFolder);
        }

        [RelayCommand(CanExecute = nameof(CanAnswer))]
        private void Deny(object confirmation)
        {
            Answer((PendingConfirmation)confirmation, McpFileAccessAnswer.Deny);
        }

        private void Answer(PendingConfirmation confirmation, McpFileAccessAnswer answer)
        {
            if (!confirmation.Answer.TrySetResult(answer))
            {
                return;
            }
            var rest = pending.Where(p => p != confirmation).ToArray();
            pending.Clear();
            foreach (var p in rest)
            {
                pending.Enqueue(p);
            }
            UpdateConfirm();
        }

        private void UpdateConfirm()
        {
            var head = pending.Count > 0 ? pending.Peek() : null;
            if (!ReferenceEquals(head, CurrentConfirmation))
            {
                // 中身が変わったら、少し待ってから押せるようにする
                CurrentConfirmation = head;
                IsConfirmReady = false;
                readyTimer.Stop();
                if (head != null)
                {
                    readyTimer.Start();
                }
            }
            ConfirmText = head?.Text;
            CanAllowFolder = head?.Folder != null;
            AllowCommand.NotifyCanExecuteChanged();
            AllowFolderCommand.NotifyCanExecuteChanged();
            DenyCommand.NotifyCanExecuteChanged();
        }

        private static bool CheckElevated()
        {
            try
            {
                using var identity = WindowsIdentity.GetCurrent();
                return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
}
