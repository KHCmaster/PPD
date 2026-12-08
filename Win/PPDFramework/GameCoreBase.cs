using PPDFramework.Chars;
using PPDFramework.ScreenFilters.Impl;
using PPDFramework.Shaders;
using PPDFrameworkCore;
using System.Numerics;
using PPDMath;
using System;
using System.Diagnostics;
using System.Threading;
using System.Windows.Forms;

namespace PPDFramework
{
    /// <summary>
    /// ゲームコアの基底クラスです。
    /// </summary>
    public abstract class GameCoreBase : DisposableComponent
    {
        /// <summary>
        /// ゲームのタイマーです。
        /// </summary>
        protected GameTimer gameTimer;

        /// <summary>
        /// デバイスです。
        /// </summary>
        protected PPDDevice device;

        double nextframe;
        readonly float wait = 1000 / 60f;
        double lastPresentEndTime;
        double presentStartTime;
        int presentCount;
        RectangleComponent[] blackRectangles;
        PPDFramework.Resource.ResourceManager resourceManager;

        /// <summary>
        /// 引数を取得します。
        /// </summary>
        public PPDExecuteArg Args
        {
            get;
            private set;
        }

        /// <summary>
        /// FPSを取得します。
        /// </summary>
        public float FPS
        {
            get;
            private set;
        }

        /// <summary>
        /// 最後に更新した時間を取得します。
        /// </summary>
        public float LastUpdateTime
        {
            get;
            private set;
        }

        /// <summary>
        /// 最後に描画した時間を取得します。
        /// </summary>
        public float LastDrawTime
        {
            get;
            private set;
        }

        /// <summary>
        /// 閉じるべきかどうかを取得、設定します。
        /// </summary>
        public bool ShouldBeExit
        {
            get;
            set;
        }

        /// <summary>
        /// フルスクリーンかどうかを取得、設定します。
        /// </summary>
        public bool FullScreen
        {
            get;
            set;
        }

        /// <summary>
        /// コントロールを取得します。
        /// </summary>
        public Control Control
        {
            get;
            private set;
        }

        /// <summary>
        /// 現在のFPSを設定します。
        /// </summary>
        protected virtual string CurrentFPS
        {
            get;
            set;
        }

        /// <summary>
        /// ロード中かどうかを取得します。
        /// </summary>
        protected virtual bool IsLoading
        {
            get;
        }

        /// <summary>
        /// FPSを表示するかどうかを取得します。
        /// </summary>
        protected virtual bool ShowFPS
        {
            get;
        }

        /// <summary>
        /// 表示（Present）の前に待って、60 fps に合わせるかどうかを取得します（設定で切ったときは待たない）。
        /// </summary>
        /// <remarks>
        /// 画面の更新に合わせてフレームを進めるとき（エディター）は、ここで待つとその分だけ遅れるので false にする。
        /// </remarks>
        protected virtual bool LimitFrameRate => !PPDSetting.Setting.FixedFPSDisabled;

        /// <summary>
        /// 描いた画面を表示（Present）するかどうかを取得します。
        /// </summary>
        /// <remarks>
        /// 最小化しているウィンドウに表示すると、Present が 30 ms くらい待つので、見えないときは false にする（エディター）。
        /// </remarks>
        protected virtual bool ShouldPresent => true;

        /// <summary>
        /// コンストラクタです。
        /// </summary>
        /// <param name="args"></param>
        /// <param name="control"></param>
        protected GameCoreBase(PPDExecuteArg args, Control control)
        {
            // 最初の COM オブジェクトの破棄より前に設定する必要がある
            ComDiagnostics.Configure();
            // プレイ中に初めて動く処理のコンパイルで止まらないように、先にコンパイルしておく
            JitWarmup.Start();
            gameTimer = new GameTimer();
            Control = control;
            Args = args;
            ShouldBeExit = false;
        }

        /// <summary>
        /// WinForms のコントロールを使わずに、ウィンドウハンドルに描画するときのコンストラクタです（WPF のアプリで使う）。
        /// </summary>
        /// <param name="args"></param>
        /// <param name="windowHandle">スワップチェーンを作るウィンドウ。大きさは呼び出し側で合わせる。</param>
        protected GameCoreBase(PPDExecuteArg args, IntPtr windowHandle)
            : this(args, (Control)null)
        {
            this.windowHandle = windowHandle;
        }

        readonly IntPtr windowHandle;

        /// <summary>
        /// DirectXの初期化に失敗したときの例外を取得します。
        /// </summary>
        protected Exception InitializeDirectXException
        {
            get;
            private set;
        }

        /// <summary>
        /// DirectXの初期化に失敗したときの処理です。
        /// </summary>
        protected virtual void OnFailedInitializeDirectX()
        {
        }

        /// <summary>
        /// DirectXの初期化に成功したときの処理です。
        /// </summary>
        protected virtual void OnSuccessInitializeDirectX()
        {
        }

        private static void PreventScreenSaver()
        {
            try
            {
                var prev = NativeMethods.SetThreadExecutionState(NativeMethods.EXECUTION_STATE.ES_DISPLAY_REQUIRED);
            }
            catch
            {
            }
        }

        /// <summary>
        /// ルーチンを実行します。
        /// </summary>
        public void Routine()
        {
            // 1 フレームの処理時間の記録（プレイ中でログが有効なときだけ記録される）
            var frameSession = FrameTimeStatistics.CurrentSession;
            FrameProfiler.BeginFrame(frameSession != 0);
            CharCacheManager.RenderThreadId = Environment.CurrentManagedThreadId;
            var frameStart = Stopwatch.GetTimestamp();
            nextframe = gameTimer.ElapsedTickTime;
            PreventScreenSaver();
            long last = gameTimer.ElapsedTime;
            double beforeUpdateTime = gameTimer.ElapsedTickTime;
            Update();
            LastUpdateTime = (float)(gameTimer.ElapsedTickTime - beforeUpdateTime);
            var afterUpdate = Stopwatch.GetTimestamp();
            long afterDraw = afterUpdate, afterSleep = afterUpdate, afterPresent = afterUpdate;
            long current = gameTimer.ElapsedTime;
            if ((double)current < nextframe + wait)
            {
                double beforeDrawTime = gameTimer.ElapsedTickTime;
                device.DrawStart();
                Draw();
                foreach (var rect in blackRectangles)
                {
                    rect.Draw();
                }
                device.GetModule<AlphaBlendContextCache>().Reset();
#if BENCHMARK
                Benchmark.Instance.EndLoop();
#endif
                DrawEnd();
                device.DrawEnd();
                OnFrameDrawn();
                LastDrawTime = (float)(gameTimer.ElapsedTickTime - beforeDrawTime);
                afterDraw = afterSleep = afterPresent = Stopwatch.GetTimestamp();
                try
                {
                    //更新
                    var diff = (int)(lastPresentEndTime + wait - gameTimer.ElapsedTickTime - 1);
                    if (diff > 0 && LimitFrameRate)
                    {
                        Thread.Sleep(diff);
                    }
                    afterSleep = Stopwatch.GetTimestamp();
                    if (ShouldPresent)
                    {
                        device.Present();
                    }
                    afterPresent = Stopwatch.GetTimestamp();
                    lastPresentEndTime = gameTimer.ElapsedTickTime;
                    presentCount++;
                    if (presentCount >= 60)
                    {
                        FPS = (float)(1000 / (lastPresentEndTime - presentStartTime) * 60);
                        if (ShowFPS)
                        {
                            CurrentFPS = String.Format("PPD [{0}] FPS:{1}", device.DirectXVersion, FPS);
                        }
                        presentCount = 0;
                        presentStartTime = lastPresentEndTime;
                    }
                }
                catch (SharpGen.Runtime.SharpGenException)
                {
                    // 表示に失敗したフレームは捨てて、次のフレームで再試行します
                    afterPresent = Stopwatch.GetTimestamp();
                }
            }
            FrameTimeStatistics.Record(frameSession, frameStart, afterUpdate, afterDraw, afterSleep, afterPresent);
        }

        /// <summary>
        /// 更新と描画だけを行います。表示（Present）とフレームの待ち合わせは行いません。
        /// 描画した結果は <see cref="PPDDevice.CopyBackBuffer"/> で読み出します（エディターの WPF の画面に表示するときに使う）。
        /// </summary>
        public void RenderWithoutPresent()
        {
            CharCacheManager.RenderThreadId = Environment.CurrentManagedThreadId;
            Update();
            device.DrawStart();
            Draw();
            foreach (var rect in blackRectangles)
            {
                rect.Draw();
            }
            device.GetModule<AlphaBlendContextCache>().Reset();
            DrawEnd();
            device.DrawEnd();
        }

        /// <summary>
        /// DirectXを初期化します。
        /// </summary>
        /// <returns></returns>
        public bool InitializeDirectX(int? width = 800, int? height = 450, int? expectedWidth = 800, int? expectedHeight = 450, float? expectedAspectRatio = 16f / 9)
        {
            try
            {
                if (width <= 0)
                {
                    width = 800;
                }
                if (height <= 0)
                {
                    height = 450;
                }
                Control?.Size = new System.Drawing.Size(width.Value, height.Value);
                InitializeUI();

                device = PPDDevice.Initialize(Control != null ? Control.Handle : windowHandle, width.Value, height.Value, expectedWidth.Value, expectedHeight.Value, expectedAspectRatio.Value);
                device.RegisterModule(new AlphaBlendContextCache(1024));
                device.RegisterModule(new ShaderCommon(device));
                device.RegisterModule(new ColorTextureAllcator(device));
                device.RegisterModule(new CharCacheManager(device));
                device.RegisterModule(new AlphaBlend(device));
                device.RegisterModule(new GaussianFilter(device));
                device.RegisterModule(new ColorScreenFilter());
                device.RegisterModule(new GlassFilter(device));
                device.RegisterModule(new BorderFilter(device));
                device.RegisterModule(new MosaicFilter(device));
                device.GetModule<ShaderCommon>().InitializeScreenVertex(device);
                resourceManager = new PPDFramework.Resource.ResourceManager();
                blackRectangles = new RectangleComponent[2];
                for (var i = 0; i < blackRectangles.Length; i++)
                {
                    blackRectangles[i] = new RectangleComponent(device, resourceManager, PPDColors.Black);
                }
                var invScale = 1 / device.Scale.X;
                if (device.Offset.X == 0)
                {
                    blackRectangles[0].Position = new Vector2(0, -device.Offset.Y * invScale);
                    blackRectangles[0].RectangleWidth = width.Value * invScale;
                    blackRectangles[0].RectangleHeight = device.Offset.Y * invScale;
                    blackRectangles[1].Position = new Vector2(0, device.ExpectedHeight);
                    blackRectangles[1].RectangleWidth = width.Value * invScale;
                    blackRectangles[1].RectangleHeight = device.Offset.Y * invScale;
                }
                else
                {
                    blackRectangles[0].Position = new Vector2(-device.Offset.X * invScale, 0);
                    blackRectangles[0].RectangleWidth = device.Offset.X * invScale;
                    blackRectangles[0].RectangleHeight = height.Value * invScale;
                    blackRectangles[1].Position = new Vector2(device.ExpectedWidth, 0);
                    blackRectangles[1].RectangleWidth = device.Offset.X * invScale;
                    blackRectangles[1].RectangleHeight = height.Value * invScale;
                }
                blackRectangles[0].Update();
                blackRectangles[1].Update();
                return true;
            }
#if DEBUG
            catch (Exception e)
            {
                MessageBox.Show(e.StackTrace);
                throw;
#else
            catch (Exception e)
            {
                //初期化失敗
                InitializeDirectXException = e;
                return false;
#endif
            }
        }

        /// <summary>
        /// UIを初期化します。
        /// </summary>
        protected virtual void InitializeUI()
        {

        }

        /// <summary>
        /// 初期化の処理です。
        /// </summary>
        protected virtual void Initialize()
        {

        }

        /// <summary>
        /// 更新する処理です。
        /// </summary>
        protected virtual void Update()
        {

        }

        /// <summary>
        /// 描画する処理です。
        /// </summary>
        protected virtual void Draw()
        {

        }

        /// <summary>
        /// 描画が完全に終わったときの処理です。
        /// </summary>
        protected virtual void DrawEnd()
        {

        }

        /// <summary>
        /// フレームを描き終わって、バックバッファーにできあがったとき（表示の前）の処理です。
        /// <see cref="PPDDevice.CopyBackBuffer"/> でフレームを読み出せます（エディターのスクリーンショットで使う）。
        /// </summary>
        protected virtual void OnFrameDrawn()
        {

        }

        /// <summary>
        /// リソースを破棄します。
        /// </summary>
        protected override void DisposeResource()
        {
            base.DisposeResource();
            if (blackRectangles != null)
            {
                foreach (var rect in blackRectangles)
                {
                    rect?.Dispose();
                }
                blackRectangles = null;
            }

            resourceManager?.Dispose();
            resourceManager = null;
            device?.Dispose();
            device = null;
            ComDiagnostics.ReportActiveObjects("Active COM objects after GameCoreBase.Dispose");
        }
    }
}
