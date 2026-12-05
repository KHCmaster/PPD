using PPDFrameworkCore;
using System.Windows.Forms;

namespace PPDFramework
{
    /// <summary>
    /// ゲームのコアクラスです。
    /// </summary>
    public abstract class GameCore : GameCoreBase
    {
        /// <summary>
        /// ゲームフォームを取得します。
        /// </summary>
        public IGameForm Form
        {
            get;
            private set;
        }

        /// <summary>
        /// 現在のFPSを設定します。
        /// </summary>
        protected override string CurrentFPS
        {
            set
            {
                Form.MainForm.Invoke(() =>
                {
                    Form.MainForm.Text = value;
                });
            }
        }

        /// <summary>
        /// コンストラクタです。
        /// </summary>
        /// <param name="args"></param>
        /// <param name="form"></param>
        protected GameCore(PPDExecuteArg args, IGameForm form) : base(args, new TextEditableControl())
        {
            Form = form;
            gameTimer = new GameTimer();
        }

        /// <summary>
        /// ウィンドウモードのときのクライアント領域の大きさ（ピクセル）を取得します。
        /// PPD.ini の大きさは 96 DPI のときの大きさなので、DPI 対応のプロセスでは DPI に合わせて拡大します。
        /// DPI 非対応のプロセスでは DeviceDpi が 96 になるので、PPD.ini の大きさのままです。
        /// </summary>
        protected System.Drawing.Size WindowClientSize
        {
            get
            {
                var dpi = Form.RenderForm.DeviceDpi;
                return new System.Drawing.Size(
                    (int)System.Math.Round(PPDSetting.Setting.Width * dpi / 96.0),
                    (int)System.Math.Round(PPDSetting.Setting.Height * dpi / 96.0));
            }
        }

        /// <summary>
        /// ウィンドウが表示されたときの処理です。
        /// </summary>
        protected virtual void OnWindowShown()
        {
        }

        /// <summary>
        /// ウィンドウが閉じられたときの処理です。
        /// </summary>
        protected virtual void OnWindowClose()
        {
        }

        /// <summary>
        /// 実行します。
        /// </summary>
        public void Run()
        {
            var width = 0;
            var height = 0;
            if (!FullScreen)
            {
                var size = WindowClientSize;
                width = size.Width;
                height = size.Height;
            }
            else
            {
                width = Screen.PrimaryScreen.Bounds.Width;
                height = Screen.PrimaryScreen.Bounds.Height;
            }
            if (!InitializeDirectX(width, height, 800, 450))
            {
                OnFailedInitializeDirectX();
                return;
            }
            OnSuccessInitializeDirectX();
            Form.RenderForm.Controls.Add(Control);
            Control.Dock = DockStyle.Fill;
            Form.MainForm.Show();
            OnWindowShown();
            Initialize();
            RenderLoop.Run(Form.RenderForm, Render);
            OnWindowClose();
        }

        private void Render()
        {
            Routine();
            if (ShouldBeExit)
            {
                ShouldBeExit = false;
                Form.MainForm.Close();
            }
        }

        /// <summary>
        /// 初期化の処理です。
        /// </summary>
        protected override void InitializeUI()
        {
            base.InitializeUI();
            if (FullScreen)
            {
                Form.RenderForm.ClientSize = new System.Drawing.Size(Screen.PrimaryScreen.Bounds.Width, Screen.PrimaryScreen.Bounds.Height);
                Form.RenderForm.FormBorderStyle = FormBorderStyle.None;
                Form.RenderForm.WindowState = FormWindowState.Maximized;
            }
        }
    }
}