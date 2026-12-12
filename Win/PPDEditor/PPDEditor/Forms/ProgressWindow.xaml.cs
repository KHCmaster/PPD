using PPDEditor.ViewModels.Dialogs;
using System;
using System.ComponentModel;
using System.Windows;

namespace PPDEditor.Forms
{
    /// <summary>
    /// 時間のかかる処理の進み具合を出すウィンドウです。表示したら処理を始め、処理が終わったら閉じます。処理は <see cref="ProgressViewModel"/> にあります。
    /// </summary>
    public partial class ProgressWindow : Window
    {
        readonly ProgressViewModel viewModel;

        public ProgressWindow(ProgressViewModel viewModel)
        {
            InitializeComponent();
            this.viewModel = viewModel;
            this.AttachDialog(viewModel);
        }

        protected override void OnContentRendered(EventArgs e)
        {
            base.OnContentRendered(e);
            _ = viewModel.RunAsync();
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            if (viewModel.IsRunning)
            {
                // 閉じるボタンでも取り消す。処理が止まったら ViewModel が閉じる
                viewModel.CancelCommand.Execute(null);
                e.Cancel = true;
            }
            base.OnClosing(e);
        }
    }
}
