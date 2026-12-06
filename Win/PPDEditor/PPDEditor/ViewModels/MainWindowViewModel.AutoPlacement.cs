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
            var sheet = source.PPDData;
            var marks = !inSelection ? sheet.GetSortedData() : sheet.HasAreaSelection ? sheet.GetAreaData() : [];
            if (marks.Length == 0)
            {
                view.ShowMessage(Texts[inSelection ? "APNoMarksInSelection" : "APNoMarks"]);
                return;
            }
            var dock = AutoPlacementDock;
            var settings = dock.ViewModel.CreateSettings(sheet.BPM, out var error);
            if (settings == null)
            {
                dock.ShowSettings();
                view.ShowMessage(error);
                return;
            }

            var input = AutoPlacement.CreateInput(sheet, marks);
            // 選択範囲に置くときは、前後のマークに続くように決める
            var context = inSelection ? AutoPlacement.SelectContext(sheet.GetSortedData(), input) : [];
            var request = AutoPlacement.CreateRequest(input.Timings, settings, Events.ChangeData.Select(pair => (pair.Key, pair.Value.SlideScale)),
                context.Select(AutoPlacement.ToContext));
            var options = AutoPlacement.CreateOptions(settings);
            var modelFile = PlacementModelFile.Default;
            List<NoteOutput> notes = null;
            using var progress = new ProgressViewModel(Texts["AutoPlacement"], async (report, cancellationToken) =>
            {
                notes = await AutoPlacement.RunAsync(modelFile, request, options, report, cancellationToken);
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

            List<Mark> placed;
            string status;
            if (inSelection)
            {
                placed = AutoPlacement.AddNotes(sheet, notes, request, input.Timings, input.Replaced, modelFile.Version);
                // 範囲は選んだままなので、プロパティには置き換えた後の範囲のマークを出す（消したマークを出したままにしない）
                SetMarksInfo(sheet.GetAreaData());
                status = String.Format(Texts["APReplaced"], input.Replaced.Length, placed.Count);
            }
            else
            {
                var layer = Layers.ViewModel.InsertLayerAbove(source, String.Format(Texts["APLayerName"], settings.Difficulty, settings.Seed));
                placed = AutoPlacement.AddNotes(layer.PPDData, notes, request, input.Timings, version: modelFile.Version);
                if (settings.HideSourceLayer)
                {
                    source.DisplayVisible = false;
                }
                status = String.Format(Texts["APDone"], layer.DisplayName, placed.Count);
            }
            if (placed.Count < notes.Count)
            {
                status += Environment.NewLine + String.Format(Texts["APSkipped"], notes.Count - placed.Count);
            }
            WindowUtility.Seekmain.DrawAndRefresh();
            // 結果はドックに出す（置くたびにメッセージを閉じなくてよいように）
            dock.ViewModel.Status = status;
        }
    }
}
