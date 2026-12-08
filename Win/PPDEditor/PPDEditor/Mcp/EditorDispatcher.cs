using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace PPDEditor.Mcp
{
    /// <summary>
    /// エディターの状態です（UI のスレッドで調べる）。
    /// </summary>
    internal interface IEditorState
    {
        /// <summary>
        /// 変更を受け付けられない理由を返します（受け付けられるときは null）。<see cref="BusyReasons"/> の値。
        /// </summary>
        string GetBusyReason();

        /// <summary>
        /// モーダルのダイアログやメッセージボックスが開いているかです。
        /// </summary>
        bool HasModalWindow();

        /// <summary>
        /// プロジェクトが開かれているかです。
        /// </summary>
        bool IsProjectLoaded { get; }
    }

    /// <summary>
    /// ツールの処理を UI のスレッドに渡して、1 つずつ実行します。
    /// </summary>
    /// <remarks>
    /// すべての接続で 1 つのゲートを共有します。待つのは <see cref="QueueTimeout"/> までで、越えたら editor_busy にします。
    /// 処理の中で予定にないダイアログが開いたら、ダイアログはユーザーのために残して、すぐに unexpected_dialog を返します
    /// （処理はダイアログが閉じたあとに続き、そのときにゲートを開ける）。
    /// </remarks>
    internal sealed class EditorDispatcher(Dispatcher dispatcher, IEditorState state) : IDisposable
    {
        readonly SemaphoreSlim gate = new(1, 1);
        // UI のスレッドだけで使う
        int depth;
        // 処理の中でダイアログが開いて、ゲートを閉じたままになっているか
        volatile bool blockedByDialog;
        volatile string runningTool;

        public Dispatcher Dispatcher
        {
            get { return dispatcher; }
        }

        public IEditorState State
        {
            get { return state; }
        }

        /// <summary>
        /// ゲートが開くのを待つ時間です。
        /// </summary>
        public TimeSpan QueueTimeout { get; set; } = TimeSpan.FromSeconds(10);

        /// <summary>
        /// 処理の中でダイアログが開いたかを調べる間隔です。
        /// </summary>
        public TimeSpan DialogCheckInterval { get; set; } = TimeSpan.FromMilliseconds(400);

        /// <summary>
        /// 実行しているツールの名前です（ないときは null）。
        /// </summary>
        public string RunningTool
        {
            get { return runningTool; }
        }

        /// <summary>
        /// 実行しているツールが変わったときに起こります（UI のスレッドで起こる）。
        /// </summary>
        public event EventHandler RunningToolChanged;

        /// <summary>
        /// UI のスレッドで、ツールの処理を実行します。変更するツールは、ビジーの判定と元に戻す単位（McpOperation）の中で実行します。
        /// </summary>
        public Task<object> RunToolAsync(ToolCall call, Func<object> body)
        {
            var tool = call.Tool;
            return RunAsync(tool.Name, !tool.ReadOnly, () =>
            {
                if (!tool.Flags.HasFlag(ToolFlags.NoProject) && !state.IsProjectLoaded)
                {
                    throw McpToolException.NoProject();
                }
                using var operation = new McpOperation(call.Services.History, tool.Name, !tool.ReadOnly);
                call.Operation = operation;
                try
                {
                    var result = body();
                    operation.ThrowIfUnanswered();
                    var record = operation.Commit();
                    call.Messages.AddRange(operation.Interaction.Messages);
                    if (result is EditResult edit)
                    {
                        edit.OperationId = record?.Id;
                        edit.Undo = new UndoInfo
                        {
                            Layers = record?.LayerIds ?? [],
                            Undoable = record == null || record.EditorUndoable,
                        };
                    }
                    if (result is MessagesResult withMessages)
                    {
                        withMessages.Messages = [.. call.Messages];
                    }
                    return result;
                }
                catch
                {
                    operation.Rollback();
                    call.Messages.AddRange(operation.Interaction.Messages);
                    throw;
                }
                finally
                {
                    call.Operation = null;
                }
            }, call.CancellationToken);
        }

        /// <summary>
        /// UI のスレッドで処理を実行します（ゲートを通して 1 つずつ）。
        /// </summary>
        /// <param name="name">処理の名前（ステータスバーに出す）。</param>
        /// <param name="mutating">変更する処理か（ビジーなら editor_busy にする）。</param>
        public async Task<T> RunAsync<T>(string name, bool mutating, Func<T> body, CancellationToken cancellationToken)
        {
            if (!gate.Wait(0, CancellationToken.None))
            {
                if (blockedByDialog)
                {
                    throw McpToolException.Busy(BusyReasons.ModalDialog);
                }
                bool entered;
                try
                {
                    entered = await gate.WaitAsync(QueueTimeout, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw Canceled();
                }
                if (!entered)
                {
                    throw McpToolException.Busy(blockedByDialog ? BusyReasons.ModalDialog : BusyReasons.QueueTimeout);
                }
            }

            var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            DispatcherOperation operation;
            try
            {
                // 取り消しは下で扱う（始まっていなければ Abort する）
                operation = dispatcher.InvokeAsync(() => RunOnUIThread(name, mutating, body, completion), DispatcherPriority.Normal, CancellationToken.None);
            }
            catch
            {
                gate.Release();
                throw;
            }
            // UI のスレッドの処理が終わったら（ダイアログで先に答えたときも）、ゲートを開ける
            _ = operation.Task.ContinueWith(t =>
            {
                blockedByDialog = false;
                gate.Release();
                completion.TrySetException(Canceled());
            }, TaskScheduler.Default);
            using (cancellationToken.Register(() =>
            {
                // まだ始まっていなければ取り消す（始まった処理は最後まで実行する）
                if (operation.Status == DispatcherOperationStatus.Pending && operation.Abort())
                {
                    completion.TrySetException(Canceled());
                }
            }))
            {
                return await completion.Task.ConfigureAwait(false);
            }
        }

        private void RunOnUIThread<T>(string name, bool mutating, Func<T> body, TaskCompletionSource<T> completion)
        {
            if (depth > 0)
            {
                completion.TrySetException(McpToolException.Busy(BusyReasons.Nested));
                return;
            }
            if (mutating)
            {
                var reason = state.GetBusyReason();
                if (reason != null)
                {
                    completion.TrySetException(McpToolException.Busy(reason));
                    return;
                }
            }
            depth++;
            runningTool = name;
            RunningToolChanged?.Invoke(this, EventArgs.Empty);
            // 処理の中でダイアログが開いたら（メッセージボックスの中でもタイマーは動く）、先に答える
            var watchdog = new DispatcherTimer(DispatcherPriority.Normal, dispatcher) { Interval = DialogCheckInterval };
            watchdog.Tick += (sender, e) =>
            {
                if (state.HasModalWindow())
                {
                    watchdog.Stop();
                    blockedByDialog = true;
                    completion.TrySetException(new McpToolException(ErrorCodes.UnexpectedDialog, McpToolException.Text("McpUnexpectedDialog"), new { tool = name }));
                }
            };
            watchdog.Start();
            try
            {
                completion.TrySetResult(body());
            }
            catch (McpToolException e)
            {
                completion.TrySetException(e);
            }
            catch (ModelContextProtocol.Protocol.InputRequiredException e)
            {
                completion.TrySetException(e);
            }
            catch (Exception e)
            {
                completion.TrySetException(new McpToolException(ErrorCodes.Internal, e.Message, new { type = e.GetType().Name }, e));
            }
            finally
            {
                watchdog.Stop();
                depth--;
                runningTool = null;
                RunningToolChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        /// <summary>
        /// UI のスレッドで、ゲートを通さずに読み取りの処理を実行します（ジョブの進み具合など、すぐに答えるもの）。
        /// </summary>
        public Task<T> ReadAsync<T>(Func<T> body)
        {
            return dispatcher.InvokeAsync(body, DispatcherPriority.Normal).Task;
        }

        /// <summary>
        /// 次のフレームまで待ちます。描かれないとき（最小化など）は not_rendering にします。
        /// </summary>
        public static McpToolException NotRendering()
        {
            return new McpToolException(ErrorCodes.NotRendering, McpToolException.Text("McpNotRendering"));
        }

        public static McpToolException Canceled()
        {
            return new McpToolException(ErrorCodes.Canceled, McpToolException.Text("McpCanceled"));
        }

        /// <summary>
        /// ゲートを破棄します（サーバーを止めて、すべての処理が終わったあとに呼ぶ）。
        /// </summary>
        public void Dispose()
        {
            gate.Dispose();
        }
    }
}
