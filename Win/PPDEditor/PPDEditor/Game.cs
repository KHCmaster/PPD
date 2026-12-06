using PPDEditor.Forms;
using PPDFramework;
using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace PPDEditor
{
    /// <summary>
    /// エディターのゲームの部分です。メインのウィンドウ（WPF）の中のゲームの画面に描きます。
    /// </summary>
    /// <remarks>
    /// WPF が画面を描く前（CompositionTarget.Rendering）に、1 フレームずつ進める。
    /// 以前は Dispatcher の Background の優先度で次のフレームを予約していたが、ほかのメッセージ（時間の表示の更新など）があると
    /// WPF のタイマー（10 ms 以上）を待つので、フレームの間隔が 10～36 ms にばらつき、ノーツの音が遅れていた。
    /// 最小化しているときは、表示（Present が 30 ms くらい待つ）をせずに、タイマーで進める。
    /// WPF が画面を描かなくなったときも、タイマーで進める（再生中の音が遅れないように）。
    /// </remarks>
    public class Game : GameCoreBase
    {
        bool running;
        bool inFrame;
        Application application;
        readonly FramePacer pacer = new();
        DispatcherTimer stallTimer;

        /// <summary>
        /// フレームの処理で起きて、ゲームを止めた例外です。
        /// </summary>
        public Exception FatalException
        {
            get;
            private set;
        }

        public EditorForm Window
        {
            get;
            private set;
        }

        /// <summary>
        /// 進めたフレームの間隔の平均（秒）です。
        /// </summary>
        protected double FrameInterval => pacer.FrameInterval;

        /// <summary>
        /// 再生か記録をしているかを取得します。していないときは、フレームを間引きます。
        /// </summary>
        protected virtual bool IsBusy => false;

        /// <summary>
        /// 画面の更新に合わせてフレームを進めるので、60 fps に合わせて待ちません。
        /// </summary>
        protected override bool LimitFrameRate => false;

        /// <summary>
        /// 最小化している間は表示しません（Present が待って、フレームの間隔が 45 ms くらいに延びるため）。
        /// </summary>
        protected override bool ShouldPresent => !IsMinimized;

        public Game(PPDExecuteArg args) : this(args, new EditorForm())
        {
        }

        private Game(PPDExecuteArg args, EditorForm window) : base(args, window.GameView.RenderHandle)
        {
            Window = window;
            SplashWindow.ShowSplash(Window);
            SplashWindow.ChangeStatus(String.Format(Utility.Language["InitializingStart"], Utility.Language["MainWindow"]));
            Window.Initialize();
        }

        /// <summary>
        /// DirectX を初期化して、ウィンドウを表示し、閉じるまでフレームを進めます。
        /// </summary>
        public void Run(Application application)
        {
            this.application = application;
            if (!InitializeDirectX(PPDSetting.Setting.Width, PPDSetting.Setting.Height, 800, 450))
            {
                OnFailedInitializeDirectX();
                return;
            }
            OnSuccessInitializeDirectX();
            Window.Closed += Window_Closed;
            Window.Show();
            Initialize();
            running = true;
            CompositionTarget.Rendering += CompositionTarget_Rendering;
            stallTimer = new DispatcherTimer(DispatcherPriority.Normal, Window.Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(15)
            };
            stallTimer.Tick += StallTimer_Tick;
            stallTimer.Start();
            application.Run(Window);
        }

        static double Now => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

        bool IsMinimized => Window.WindowState == WindowState.Minimized;

        private void CompositionTarget_Rendering(object sender, EventArgs e)
        {
            var renderingTime = (e as RenderingEventArgs)?.RenderingTime ?? TimeSpan.Zero;
            // フレームの中でメッセージを処理したとき（ダイアログなど）に、そのフレームが終わる前に次のフレームを始めない
            if (running && !inFrame && pacer.OnRendering(renderingTime, Now, IsBusy, IsMinimized))
            {
                RunFrame();
            }
        }

        private void StallTimer_Tick(object sender, EventArgs e)
        {
            if (running && !inFrame && pacer.OnTimer(Now, IsMinimized))
            {
                RunFrame();
            }
        }

        private void RunFrame()
        {
            inFrame = true;
            try
            {
                Routine();
            }
            catch (Exception e)
            {
                // 以前の RenderLoop と同じく、フレームの中の例外ではゲームを止める（Program がデータを退避して閉じる）
                FatalException = e;
                StopLoop();
                application.Shutdown();
                return;
            }
            finally
            {
                inFrame = false;
            }
            if (ShouldBeExit)
            {
                ShouldBeExit = false;
                StopLoop();
                Window.Close();
            }
        }

        private void StopLoop()
        {
            running = false;
            CompositionTarget.Rendering -= CompositionTarget_Rendering;
            stallTimer?.Stop();
        }

        void Window_Closed(object sender, EventArgs e)
        {
            StopLoop();
            // エディターのウィンドウを閉じたら、アプリを終わらせる。
            // ShutdownMode.OnMainWindowClose はアプリのメインのウィンドウ（Application.MainWindow）が閉じたときだけ終わるので、
            // ほかのウィンドウがメインのウィンドウになっていると、閉じてもプロセスが残る
            application?.Shutdown();
        }
    }
}
