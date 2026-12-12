using CommunityToolkit.Mvvm.Input;
using PPDEditor.Models;
using PPDEditor.ViewModels.Dialogs;
using PPDPlacement;
using System;
using System.Collections.Generic;
using System.Linq;

namespace PPDEditor.ViewModels
{
    // 自動配置（マークのタイミングに、学習済みのモデルでノーツを置く）。設定は自動配置のドックにある
    public partial class MainWindowViewModel
    {
        /// <summary>
        /// 選択範囲のマークを、自動配置で決めたマークに置き換えます（タイムラインの右クリックのメニューと、自動配置のドックから使う）。
        /// </summary>
        [RelayCommand]
        private void AutoPlaceSelection()
        {
            AutoPlace(true);
        }

        /// <summary>
        /// 選択されたレイヤーのマーク全部のタイミングに置いたマークを、すぐ上に作る新しいレイヤーに入れます。
        /// </summary>
        [RelayCommand]
        private void AutoPlaceLayer()
        {
            AutoPlace(false);
        }

        [RelayCommand]
        private static void ShowAutoPlacementSettings()
        {
            AutoPlacementDock.ShowSettings();
        }

        private void AutoPlace(bool inSelection)
        {
            var source = Layers.ViewModel.SelectedLayer;
            if (source == null)
            {
                return;
            }
            // 準備（UI のスレッド）、実行（バックグラウンド）、反映（UI のスレッド）の 3 つに分けてある（MCP の自動配置も同じものを使う）
            var plan = PrepareAutoPlacement(source, inSelection, out var error, out var invalidSettings);
            if (plan == null)
            {
                if (invalidSettings)
                {
                    AutoPlacementDock.ShowSettings();
                }
                view.ShowMessage(error);
                return;
            }

            List<NoteOutput> notes = null;
            using var progress = new ProgressViewModel(Texts["AutoPlacement"], async (report, cancellationToken) =>
            {
                notes = await RunAutoPlacementAsync(plan, report, cancellationToken);
            });
            view.ShowDialog(progress);
            if (progress.IsCanceled)
            {
                return;
            }
            if (progress.Error != null)
            {
                view.ShowMessage(String.Format(Texts["APFailed"], progress.Error.Message));
                return;
            }
            ApplyAutoPlacement(plan, notes, null);
        }
    }
}
