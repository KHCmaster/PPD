using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace PPDEditor.ViewModels.Dialogs
{
    /// <summary>
    /// 時間のかかる処理の進み具合を出し、取り消せるようにするダイアログです。処理が終わったら閉じます（成功したときは OK）。
    /// </summary>
    /// <remarks>
    /// 取り消しに使う CancellationTokenSource を持つので、ダイアログを閉じた後に Dispose する。
    /// </remarks>
    /// <param name="title">ウィンドウの題。</param>
    /// <param name="work">処理です。今していることと終わった割合を <see cref="Report"/> で知らせ、取り消されたら OperationCanceledException で終わる。</param>
    public sealed partial class ProgressViewModel(string title, Func<Action<string, double?>, CancellationToken, Task> work) : DialogViewModel, IDisposable
    {
        readonly CancellationTokenSource cancellation = new();
        readonly SynchronizationContext context = SynchronizationContext.Current;
        readonly Lock gate = new();
        // まだ画面に出していない、最後に知らされた状態
        (string Message, double? Fraction) pending;
        bool posted;
        bool started;

        public string Title { get; } = title;

        [ObservableProperty]
        public partial string Message { get; set; } = "";

        /// <summary>
        /// 終わった割合（0～100）です。
        /// </summary>
        [ObservableProperty]
        public partial double Percentage { get; set; }

        /// <summary>
        /// 終わった割合が分からないか（そのときは進み具合のバーを動かし続ける）。
        /// </summary>
        [ObservableProperty]
        public partial bool IsIndeterminate { get; set; } = true;

        /// <summary>
        /// 処理しているところか。
        /// </summary>
        public bool IsRunning { get; private set; }

        /// <summary>
        /// 取り消して終わったか。
        /// </summary>
        public bool IsCanceled { get; private set; }

        /// <summary>
        /// 処理が失敗したときの例外です。
        /// </summary>
        public Exception Error { get; private set; }

        /// <summary>
        /// 処理をして、終わったらダイアログを閉じます（ウィンドウを表示したときに呼ぶ。2 回目からは何もしない）。
        /// </summary>
        public async Task RunAsync()
        {
            if (started)
            {
                return;
            }
            started = true;
            IsRunning = true;
            var succeeded = false;
            try
            {
                await work(Report, cancellation.Token);
                succeeded = true;
            }
            catch (OperationCanceledException)
            {
                IsCanceled = true;
            }
            catch (Exception e)
            {
                Error = e;
            }
            finally
            {
                IsRunning = false;
            }
            Close(succeeded);
        }

        /// <summary>
        /// 今していることと、終わった割合（0～1。分からないときは null）を知らせます。どのスレッドから呼んでもよい。
        /// </summary>
        public void Report(string message, double? fraction)
        {
            if (context == null)
            {
                Apply(message, fraction);
                return;
            }
            lock (gate)
            {
                pending = (message, fraction);
                if (posted)
                {
                    // 前に知らせた分をまだ画面に出していないので、最後の状態だけを出す
                    return;
                }
                posted = true;
            }
            context.Post(_ =>
            {
                (string Message, double? Fraction) state;
                lock (gate)
                {
                    state = pending;
                    posted = false;
                }
                Apply(state.Message, state.Fraction);
            }, null);
        }

        private void Apply(string message, double? fraction)
        {
            Message = message;
            IsIndeterminate = !fraction.HasValue;
            Percentage = Math.Clamp((fraction ?? 0) * 100, 0, 100);
        }

        /// <summary>
        /// 処理を取り消します（処理が止まったらダイアログを閉じる）。
        /// </summary>
        [RelayCommand]
        private void Cancel()
        {
            if (IsRunning)
            {
                cancellation.Cancel();
            }
        }

        public void Dispose()
        {
            cancellation.Dispose();
        }
    }
}
