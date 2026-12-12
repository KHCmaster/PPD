using PPDFramework;
using PPDFramework.Sprites;
using PPDInput;
using PPDSound;
using System.Numerics;
using PPDMath;
using Point = Vortice.Mathematics.Int2;
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Interop;

namespace PPDEditor
{
    // ゲームのループは、ウィンドウが閉じたとき（Closed）に止まる（Game）。
    // 閉じる前（Closing）に止めると、保存の確かめでキャンセルしても、次のフレームでまた閉じようとしてしまう
    public class MyGame(PPDExecuteArg args) : Game(args)
    {
        Input input;
        Sound sound;
        MainGame mg;
        bool recording;
        bool playing;
        PPDFramework.Resource.ResourceManager resourceManager;
        KeyConfigManager keyConfigManager;
        SoundManager sm;
        Vector2 mousepos = new(-1, -1);
        readonly float[] eval = [0.05f, 0.1f, 0.15f, 0.2f];
        Vector2[] circlepoints;

        public IMovie Movie
        {
            get { return mg?.Movie; }
        }

        public bool Recording
        {
            get { return recording; }
        }

        public bool Playing
        {
            get { return playing; }
        }

        protected override bool IsBusy => playing || recording;

        /// <summary>
        /// マークの時間のどれだけ前のフレームで音を鳴らすか（秒）です。
        /// </summary>
        /// <remarks>
        /// フレームの間隔の半分にして、マークの時間にいちばん近いフレームで鳴らす（ずれは前後に半フレームまで）。
        /// 60 fps より遅いときは、以前と同じ 1/120 秒にする。
        /// </remarks>
        private float TriggerLead => (float)Math.Min(Mark.DefaultTriggerLead, FrameInterval / 2);

        protected override void Initialize()
        {
            base.Initialize();
            this.Window.ViewModel.MyGame = this;
            // 入力と音は、メインのウィンドウに結びつける
            var windowHandle = new WindowInteropHelper(this.Window).EnsureHandle();
            //Inputクラスの生成
            input = new Input(windowHandle);
            input.Load();
            //Soundクラスの生成
            sound = new Sound(windowHandle);
            sound.Initialize();
            keyConfigManager = new KeyConfigManager();
            keyConfigManager.Load("keyconfig.ini");

            var dirs = new[] { @"img\PPDEditor" };
            foreach (var dir in dirs)
            {
                var spriteManager = new DirSpriteManager(dir);
                spriteManager.Pack();
            }
            resourceManager = new PPDFramework.Resource.SpriteResourceManager(device, @"img\PPDEditor");
            CreateResource();
            sm = WindowUtility.SoundManager;
            sm.SetSound(this.sound);
            WindowUtility.ResourceManager.SetSound(sound);
            mg = new MainGame(device, resourceManager, Window.ViewModel.Grid);
            mg.Dummy.Drawing += Dummy_Drawing;
            Utility.Device = device;
            Utility.ResourceManager = resourceManager;
            Utility.Eval = eval;
            Utility.CirclePoints = circlepoints;
        }

        private void Dummy_Drawing()
        {
            WindowUtility.Seekmain.DrawMark();
        }

        private void CreateResource()
        {
            var pathes = new List<string>(30);
            var checktracelist = new List<string>(10);
            for (ButtonType type = ButtonType.Square; type < ButtonType.Start; type++)
            {
                pathes.Add(PPDEditorSkin.Skin.GetMarkImagePath(type));
                pathes.Add(PPDEditorSkin.Skin.GetMarkColorImagePath(type));
                string tracepath = PPDEditorSkin.Skin.GetTraceImagePath(type);
                pathes.Add(tracepath);
                if (!checktracelist.Contains(tracepath))
                {
                    checktracelist.Add(tracepath);
                }
            }
            pathes.Add(PPDEditorSkin.Skin.GetCircleAxisImagePath());
            pathes.Add(PPDEditorSkin.Skin.GetClockAxisImagePath());
            PPDEditorSkin.Skin.GetLongNoteCircleInfo(out PathObject fn, out float inner, out float outer);
            pathes.Add(fn);
            CreateCirclePoints(inner, outer);
            PPDEditorSkin.Skin.GetHoldInfo(out fn, out _, out _);
            pathes.Add(fn);
        }
        private void CreateCirclePoints(float smallrad, float bigrad)
        {
            int num = 361;
            circlepoints = new Vector2[num * 2];
            for (int i = 0; i < num; i++)
            {
                circlepoints[i * 2].X = (float)(bigrad * (Math.Cos(Math.PI * i / (num - 1) * 2 - Math.PI / 2)));
                circlepoints[i * 2].Y = (float)(bigrad * (Math.Sin(Math.PI * i / (num - 1) * 2 - Math.PI / 2)));
                circlepoints[i * 2 + 1].X = (float)(smallrad * (Math.Cos(Math.PI * i / (num - 1) * 2 - Math.PI / 2)));
                circlepoints[i * 2 + 1].Y = (float)(smallrad * (Math.Sin(Math.PI * i / (num - 1) * 2 - Math.PI / 2)));
            }
        }
        public void ChangeMousepos(Point p)
        {
            mousepos = new Vector2(p.X, p.Y);
        }
        public void StartRecord()
        {
            recording = true;
        }
        public void StopRecord()
        {
            if (recording)
            {
                WindowUtility.Seekmain.DrawAndRefresh();
            }
            recording = false;
        }
        public void StartPlay()
        {
            playing = true;
        }
        public void StopPlay()
        {
            playing = false;
        }

        void Movie_Finished(object sender, EventArgs e)
        {
            if (playing)
            {
                playing = false;
            }
            if (recording)
            {
                recording = false;
            }
        }

        public void ChangeData(Vector2[] positions, float[] angles)
        {
            mg.MarkPointDrawer.ChangeData(positions, angles);
        }

        protected override void Update()
        {
            if (recording || playing)
            {
                this.Window.ViewModel.UpdateStatus();
            }
            if (recording)
            {
                var shouldbecheck = input.GetInput(keyConfigManager.CurrentConfig.Keys,
                    keyConfigManager.CurrentConfig.Buttons, out InputInfoBase inputInfo);
                inputInfo ??= EmptyInputInfo.Instance;
                if (shouldbecheck)
                {
                    double movietime = Window.ViewModel.CurrentTime;
                    for (int i = 0; i < keyConfigManager.CurrentConfig.Buttons.Length; i++)
                    {
                        if (inputInfo.IsPressed((ButtonType)i))
                        {
                            this.Window.ViewModel.Record(movietime, i);
                        }
                    }
                }
            }
            if (!recording)
            {
                var ret = this.Window.ViewModel.Updatemark(this.Window.ViewModel.CurrentTime, TriggerLead);
                if (playing)
                {
                    sm.Playsound(ret);
                }
            }
            mg.UpdateAssist(WindowUtility.Seekmain.MarkSelectMode, WindowUtility.Seekmain.OnMouseMarkSelectMode);
            mg.Grid.Hidden = !this.Window.ViewModel.DisplayGrid;
            mg.Kasi.Text = this.Window.ViewModel.CurrentKasi;
            mg.MarkPointDrawer.DrawAngle = WindowUtility.PosAndAngleLoaderSaver.DrawAngle;
            mg.MarkPointDrawer.Hidden = !this.Window.DrawPoint;
            if (mg != null && !mg.Disposed)
            {
                mg.Update();
            }
        }

        protected override void Draw()
        {
            mg.Draw();
        }

        // 描き終わったフレームを待っている処理（MCP のスクリーンショットなど）
        readonly List<Action<PPDDevice>> frameWaiters = [];

        /// <summary>
        /// 次のフレームを描き終わったとき（表示の前）に、デバイスを渡して呼びます。UI のスレッドで呼びます。
        /// </summary>
        /// <param name="action">バックバッファーを読むなどの処理。</param>
        public void OnNextFrameDrawn(Action<PPDDevice> action)
        {
            frameWaiters.Add(action);
        }

        protected override void OnFrameDrawn()
        {
            base.OnFrameDrawn();
            if (frameWaiters.Count == 0)
            {
                return;
            }
            var waiters = frameWaiters.ToArray();
            frameWaiters.Clear();
            foreach (var waiter in waiters)
            {
                waiter(device);
            }
        }

        public bool InitializeMovie(string fileName)
        {
            try
            {
                mg.InitializeMovie(fileName);
                mg.Movie.Finished += Movie_Finished;
            }
            catch (Exception ex)
            {
                Automation.EditorInteraction.ShowMessage(null, ex.Message);
                return false;
            }
            return true;
        }

        protected override void DisposeResource()
        {
            base.DisposeResource();
            if (mg != null && !mg.Disposed)
            {
                mg.Dispose();
                mg = null;
            }

            sound?.Dispose();
            sound = null;
            input?.Dispose();
            input = null;
            resourceManager?.Dispose();
            resourceManager = null;
        }
    }
}