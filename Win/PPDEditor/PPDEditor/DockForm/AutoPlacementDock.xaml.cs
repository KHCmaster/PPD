using PPDEditor.Forms;
using PPDEditor.Models;
using PPDEditor.ViewModels.Docks;
using System.Windows.Documents;

namespace PPDEditor
{
    /// <summary>
    /// 自動配置の設定と、置くボタンのドックです。設定は <see cref="AutoPlacementViewModel"/> にあり、置く処理はメインのウィンドウの ViewModel が行います。
    /// </summary>
    public sealed partial class AutoPlacementDock : DockView, IAutoPlacementHost
    {
        public AutoPlacementDock()
        {
            InitializeComponent();
            AttachViewModel(new AutoPlacementViewModel(this, PlacementModelFile.Default.SizeInMegabytes));
        }

        public AutoPlacementViewModel ViewModel
        {
            get { return (AutoPlacementViewModel)DataContext; }
        }

        public void SetSkin()
        {
            TextElement.SetForeground(contentPanel, WpfSkin.TransparentTextBrush);
        }

        /// <summary>
        /// このドックを表示して前に出します（設定を見せたり、直してもらったりするとき）。
        /// </summary>
        public void ShowSettings()
        {
            ShowDock();
        }

        void IAutoPlacementHost.ReplaceSelection()
        {
            WindowUtility.Editor.AutoPlaceSelectionCommand.Execute(null);
        }

        void IAutoPlacementHost.PlaceOnNewLayer()
        {
            WindowUtility.Editor.AutoPlaceLayerCommand.Execute(null);
        }
    }
}
