using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PPDEditor.Models;
using System;
using System.Collections.Generic;
using System.Globalization;

namespace PPDEditor.ViewModels.Docks
{
    /// <summary>
    /// 自動配置のドックから使う、エディターの機能です。
    /// </summary>
    public interface IAutoPlacementHost
    {
        /// <summary>
        /// 選択範囲のマークを、自動配置で決めたマークに置き換えます。
        /// </summary>
        void ReplaceSelection();

        /// <summary>
        /// 選択されたレイヤーのマーク全部のタイミングに置いたマークを、すぐ上に作る新しいレイヤーに入れます。
        /// </summary>
        void PlaceOnNewLayer();
    }

    /// <summary>
    /// 自動配置の設定と、置くボタンのドックです。置く処理は、ここの設定（<see cref="CreateSettings"/>）でメインのウィンドウが行う。
    /// </summary>
    /// <remarks>
    /// 設定はプロジェクトに難易度ごとに保存する（<see cref="GetProjectSettings"/>、<see cref="LoadProjectSettings"/>）。
    /// BPM は、置くときに選ばれているレイヤーのものを使う。
    /// </remarks>
    public partial class AutoPlacementViewModel : DockViewModel
    {
        // プロジェクトのファイルのキー（の、難易度の後ろの部分）
        const string DifficultyKey = "autoplacementdifficulty";
        const string SeedKey = "autoplacementseed";
        const string NewSeedEachTimeKey = "autoplacementnewseed";
        const string TemperatureKey = "autoplacementtemperature";
        const string HoldRulesKey = "autoplacementholdrules";
        const string UseInputHoldsKey = "autoplacementuseinputholds";
        const string KeepGroupsKey = "autoplacementkeepgroups";
        const string EvenSpacingKey = "autoplacementevenspacing";
        const string SmoothAnglesKey = "autoplacementsmoothangles";
        const string HideSourceLayerKey = "autoplacementhidesourcelayer";

        readonly IAutoPlacementHost host;
        readonly double modelMegabytes;

        /// <param name="modelMegabytes">ダウンロードするモデルの大きさ（MB）。</param>
        public AutoPlacementViewModel(IAutoPlacementHost host, double modelMegabytes)
        {
            this.host = host;
            this.modelMegabytes = modelMegabytes;
            ResetSettings();
            // 言語を変えたら、モデルの説明を作り直す
            Texts.PropertyChanged += (sender, e) => OnPropertyChanged(nameof(ModelNote));
        }

        [ObservableProperty]
        public partial string Difficulty { get; set; }

        [ObservableProperty]
        public partial string Seed { get; set; }

        /// <summary>
        /// 置くたびに乱数のシードを変えるかです（変えたシードは <see cref="Seed"/> に出す）。
        /// </summary>
        [ObservableProperty]
        public partial bool NewSeedEachTime { get; set; }

        [ObservableProperty]
        public partial string Temperature { get; set; }

        [ObservableProperty]
        public partial bool HoldRules { get; set; }

        [ObservableProperty]
        public partial bool UseInputHolds { get; set; }

        [ObservableProperty]
        public partial bool KeepGroups { get; set; }

        /// <summary>
        /// 置いた後に、単押しのまっすぐな並びを等間隔にするかです。
        /// </summary>
        [ObservableProperty]
        public partial bool EvenSpacing { get; set; }

        /// <summary>
        /// 置いた後に、単押しの並びの角度を一定の割合で変わるようにするかです。
        /// </summary>
        [ObservableProperty]
        public partial bool SmoothAngles { get; set; }

        [ObservableProperty]
        public partial bool HideSourceLayer { get; set; }

        /// <summary>
        /// 最後に置いた結果です。
        /// </summary>
        [ObservableProperty]
        public partial string Status { get; set; } = "";

        /// <summary>
        /// モデルのダウンロードについての説明です。
        /// </summary>
        public string ModelNote
        {
            get { return String.Format(Texts["APModelNote"], modelMegabytes); }
        }

        [RelayCommand]
        private void ReplaceSelection()
        {
            host.ReplaceSelection();
        }

        [RelayCommand]
        private void PlaceOnNewLayer()
        {
            host.PlaceOnNewLayer();
        }

        /// <summary>
        /// 置くときの設定を作ります。置くたびに乱数のシードを変えるときは、ここで新しいシードにします。
        /// </summary>
        /// <param name="bpm">選ばれているレイヤーの BPM。</param>
        /// <param name="error">値が正しくないときの、メッセージ。</param>
        /// <returns>値が正しくないときは null。</returns>
        public AutoPlacementSettings CreateSettings(float bpm, out string error)
        {
            error = null;
            if (!(bpm > 0 && bpm < 1000))
            {
                error = String.Format(Texts["APInvalidBpm"], bpm);
                return null;
            }
            if (!float.TryParse(Difficulty, out var difficulty) || !(difficulty >= 0 && difficulty <= 99))
            {
                error = InvalidValue("APDifficulty");
                return null;
            }
            ulong seed = 0;
            if (!NewSeedEachTime && !ulong.TryParse(Seed, out seed))
            {
                error = InvalidValue("APSeed");
                return null;
            }
            if (!float.TryParse(Temperature, out var temperature) || !(temperature >= 0 && temperature <= 2))
            {
                error = InvalidValue("APTemperature");
                return null;
            }
            if (NewSeedEachTime)
            {
                seed = (ulong)NewSeed();
                Seed = seed.ToString();
            }
            return new AutoPlacementSettings(bpm, difficulty, seed, temperature, HoldRules, UseInputHolds, KeepGroups, EvenSpacing, SmoothAngles, HideSourceLayer);
        }

        /// <summary>
        /// プロジェクトに保存する設定です（キーの難易度の後ろの部分と、値）。
        /// </summary>
        /// <remarks>
        /// 数はほかのプロジェクトの設定と同じく InvariantCulture で書き、正しくない値は空にする（読むときに初めの値に戻る）。
        /// 置くたびにシードを変えるときも、最後に使ったシードを書く。
        /// </remarks>
        public KeyValuePair<string, string>[] GetProjectSettings()
        {
            return
            [
                new(DifficultyKey, FormatNumber(Difficulty)),
                new(SeedKey, ulong.TryParse(Seed, out var seed) ? seed.ToString(CultureInfo.InvariantCulture) : ""),
                new(NewSeedEachTimeKey, FormatBoolean(NewSeedEachTime)),
                new(TemperatureKey, FormatNumber(Temperature)),
                new(HoldRulesKey, FormatBoolean(HoldRules)),
                new(UseInputHoldsKey, FormatBoolean(UseInputHolds)),
                new(KeepGroupsKey, FormatBoolean(KeepGroups)),
                new(EvenSpacingKey, FormatBoolean(EvenSpacing)),
                new(SmoothAnglesKey, FormatBoolean(SmoothAngles)),
                new(HideSourceLayerKey, FormatBoolean(HideSourceLayer)),
            ];
        }

        /// <summary>
        /// プロジェクトから設定を読みます。ない値（自動配置がなかったころのプロジェクトなど）と正しくない値は、初めの値にします。
        /// </summary>
        /// <param name="read">キーの難易度の後ろの部分から、値（ないときは空）を返す関数。</param>
        public void LoadProjectSettings(Func<string, string> read)
        {
            Difficulty = ParseNumber(read(DifficultyKey)) ?? "20";
            Seed = ulong.TryParse(read(SeedKey), NumberStyles.Integer, CultureInfo.InvariantCulture, out var seed) ? seed.ToString() : NewSeed().ToString();
            NewSeedEachTime = ParseBoolean(read(NewSeedEachTimeKey)) ?? true;
            Temperature = ParseNumber(read(TemperatureKey)) ?? "1";
            HoldRules = ParseBoolean(read(HoldRulesKey)) ?? true;
            UseInputHolds = ParseBoolean(read(UseInputHoldsKey)) ?? false;
            KeepGroups = ParseBoolean(read(KeepGroupsKey)) ?? false;
            EvenSpacing = ParseBoolean(read(EvenSpacingKey)) ?? true;
            SmoothAngles = ParseBoolean(read(SmoothAnglesKey)) ?? true;
            HideSourceLayer = ParseBoolean(read(HideSourceLayerKey)) ?? true;
            Status = "";
        }

        /// <summary>
        /// 設定を初めの値に戻します（新しいプロジェクトを作るとき）。
        /// </summary>
        public void ResetSettings()
        {
            LoadProjectSettings(_ => "");
        }

        // 今の言語の書き方の数を、InvariantCulture で書く（数でなければ空）
        private static string FormatNumber(string text)
        {
            return float.TryParse(text, out var value) ? value.ToString(CultureInfo.InvariantCulture) : "";
        }

        // InvariantCulture で書いた数を、今の言語の書き方にする（数でなければ null）
        private static string ParseNumber(string text)
        {
            return float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value.ToString() : null;
        }

        private static string FormatBoolean(bool value)
        {
            return value ? "1" : "0";
        }

        private static bool? ParseBoolean(string text)
        {
            return text switch
            {
                "1" => true,
                "0" => false,
                _ => null,
            };
        }

        private string InvalidValue(string nameKey)
        {
            return String.Format(Texts["APInvalidValue"], Texts[nameKey]);
        }

        private static int NewSeed()
        {
            return Random.Shared.Next(1, 1000000);
        }
    }
}
