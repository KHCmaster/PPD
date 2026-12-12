using FlaUI.Core.AutomationElements;
using FlaUI.Core.Tools;
using System;
using System.IO;
using System.Linq;
using Xunit;

namespace UITests.PPDEditor
{
    /// <summary>
    /// PPDEditor の自動配置のテストです。設定は自動配置のドックで決め、選択範囲のマークを置き換えるか（タイムラインの右クリックのメニュー）、
    /// レイヤー全体のタイミングに置いたマークを新しいレイヤーに入れます（ドックのボタンと、編集のメニュー）。
    /// </summary>
    /// <remarks>
    /// モデル（学習済みの重み）はダウンロードしない（ネットワークにはつながない）。ノーツを置くテストは、環境変数 PPD_PLACEMENT_MODEL に
    /// モデルのファイル（placement_v3.safetensors）があるときだけ、それをアプリのフォルダーの placement にコピーして行う。ないときは何もしない。
    /// </remarks>
    public sealed class PPDEditorAutoPlacementTests() : PPDEditorProjectTestBase("PPDEditor.AutoPlacement")
    {
        /// <summary>
        /// メッセージを出す項目（メニューの項目やボタン）を押して、出たメッセージを読んで閉じます。
        /// </summary>
        string ReadMessageOf(AutomationElement item)
        {
            return ReadMessageAfter(() => AppSession.InvokeAsync(item));
        }

        /// <summary>
        /// メッセージを出す操作をして、出たメッセージを読んで閉じます。
        /// </summary>
        string ReadMessageAfter(Action action)
        {
            action();
            var message = session.WaitForModal();
            Assert.Equal("#32770", message.ClassName);
            var text = MessageBoxes.ReadAndClose(message);
            Assert.True(session.WaitForNoModal(), session.DescribeModalWindows());
            return text;
        }

        /// <summary>
        /// タイムラインを右クリックして、選択範囲を自動配置で置き換える項目を返します（押さない）。右クリックしても範囲は変わらない。
        /// </summary>
        AutomationElement TimeLineAutoPlaceItem(AutomationElement timeline)
        {
            return session.RightClickForPopup(timeline, Beat(2.5), Row(1), "TimeLineAutoPlaceMenuItem");
        }

        /// <summary>
        /// モデルのファイルが環境変数にあれば、アプリのフォルダーの placement にコピーして true を返します。
        /// </summary>
        bool CopyModel()
        {
            var model = Environment.GetEnvironmentVariable("PPD_PLACEMENT_MODEL");
            if (string.IsNullOrEmpty(model))
            {
                return false;
            }
            // モデルは自動配置を使うときに初めて確かめるので、起動した後に置いてよい。アプリのフォルダーにあれば（手で試したときのものなど）置き換える
            var placement = Path.Combine(workDirectory, "placement");
            Directory.CreateDirectory(placement);
            File.Copy(model, Path.Combine(placement, "placement_v3.safetensors"), overwrite: true);
            return true;
        }

        /// <summary>
        /// 3 拍目を同時押しにしてマークを置き、保存します。
        /// </summary>
        AutomationElement PlaceMarks()
        {
            SetBeatWidth();
            var timeline = session.Find("Seekmain");
            foreach (var (beat, row) in new[] { (1, 0), (2, 1), (3, 2), (3, 3), (4, 0) })
            {
                session.DoubleClickAt(timeline, Beat(beat), Row(row));
            }
            Save();
            return timeline;
        }

        /// <summary>
        /// 置き終わる（進み具合のダイアログが閉じて、ドックに結果が出る）のを待って、結果を返します。失敗のメッセージが出たら、テストを失敗にする。
        /// </summary>
        string WaitForResult()
        {
            var status = session.Find("AutoPlacementStatus");
            Window Failure() => session.ModalWindowsOf().FirstOrDefault(w => w.ClassName == "#32770");
            var done = Retry.WhileFalse(() => !string.IsNullOrEmpty(status.Name) || Failure() != null, TimeSpan.FromMinutes(2), ignoreException: true).Result;
            var failure = Failure();
            Assert.True(failure == null, "失敗しました: " + (failure == null ? "" : MessageBoxes.ReadAndClose(failure)));
            Assert.True(done, "結果が出ません: " + session.DescribeModalWindows());
            Assert.True(session.WaitForNoModal(), session.DescribeModalWindows());
            return status.Name;
        }

        /// <summary>
        /// 設定のダイアログで、コマンド（一覧に出る名前）にショートカットキーを割り当てて、OK で閉じます。
        /// </summary>
        /// <param name="keyText">一覧に出るキーの文字。</param>
        void AssignShortcut(string command, string keyText, params FlaUI.Core.WindowsAPI.VirtualKeyShort[] keys)
        {
            AppSession.InvokeAsync(session.FindMenuItem("OthersMenu", "SettingMenuItem"));
            var dialog = session.WaitForModal();
            // キーを押すので、ダイアログを前に出しておく
            dialog.SetForeground();
            AppSession.FindIn(dialog, "ShortcutKeyPageItem").AsListBoxItem().Select();
            // 一覧の行は見えるものしか作られないので、表として（スクロールさせながら）探して選ぶ。選ぶと、キーを入力する欄に移る
            AppSession.FindIn(dialog, "shortcutGrid").AsGrid().Select(0, command);
            var keyBox = AppSession.FindIn(dialog, "keyBox").AsTextBox();
            Assert.True(AppSession.WaitUntil(() => keyBox.Properties.HasKeyboardFocus.ValueOrDefault), "キーを入力する欄に移りません");
            Press(keys);
            Assert.True(AppSession.WaitUntil(() => keyBox.Text == keyText), keyBox.Text);
            AppSession.InvokeAsync(AppSession.FindIn(dialog, "SettingOkButton"));
            Assert.True(session.WaitForNoModal(), session.DescribeModalWindows());
        }

        [Fact]
        public void NoMarks_ShowsAMessageAndTheTimeLineMenuNeedsASelection()
        {
            CreateProject();
            var noMarks = ReadMessageOf(session.FindMenuItem("editMenu", "AutoPlacementMenu", "AutoPlaceLayerMenuItem"));
            Assert.NotEmpty(noMarks);

            // 範囲を選んでいないときは、タイムラインの右クリックのメニューでは押せない。編集のメニューでは、範囲にマークがないと出す
            SetBeatWidth();
            var timeline = session.Find("Seekmain");
            session.DoubleClickAt(timeline, Beat(1), Row(0));
            Assert.False(TimeLineAutoPlaceItem(timeline).IsEnabled);
            FlaUI.Core.Input.Keyboard.Type(FlaUI.Core.WindowsAPI.VirtualKeyShort.ESCAPE);
            var noMarksInSelection = ReadMessageOf(session.FindMenuItem("editMenu", "AutoPlacementMenu", "AutoPlaceSelectionMenuItem"));
            Assert.NotEmpty(noMarksInSelection);
            Assert.NotEqual(noMarks, noMarksInSelection);

            // 範囲を選ぶと押せる。範囲の中のマークだけを使う（ドックのボタンも同じ）
            session.DragAt(timeline, Beat(2), Row(0), Beat(3), Row(2));
            var item = TimeLineAutoPlaceItem(timeline);
            Assert.True(item.IsEnabled);
            Assert.Equal(noMarksInSelection, ReadMessageOf(item));
            Assert.Equal(noMarksInSelection, ReadMessageOf(session.Find("AutoPlacementReplaceSelection")));
        }

        [Fact]
        public void ShortcutKey_IsAssignedInTheSettingsAndWorksOnTheTimeLine()
        {
            const FlaUI.Core.WindowsAPI.VirtualKeyShort Ctrl = FlaUI.Core.WindowsAPI.VirtualKeyShort.CONTROL;
            const FlaUI.Core.WindowsAPI.VirtualKeyShort Shift = FlaUI.Core.WindowsAPI.VirtualKeyShort.SHIFT;
            CreateProject();

            // 設定のダイアログのショートカットキーの一覧に、自動配置のコマンドがあり、キーを割り当てて保存できる
            AssignShortcut("選択範囲を自動配置で置き換える", "Ctrl+Shift+A", Ctrl, Shift, FlaUI.Core.WindowsAPI.VirtualKeyShort.KEY_A);
            // ダイアログを閉じた後に保存する
            var keybind = Path.Combine(workDirectory, "PPDEditor_keybind.ini");
            Assert.True(AppSession.WaitUntil(() => File.ReadAllLines(keybind).Contains("Key:A, Control:1, Shift:1, Alt:0, Type:AutoPlaceSelection")), "割り当てたキーが保存されません");

            // タイムラインでキーを押すと、編集のメニューと同じことをする（範囲を選んでいないので、メッセージを出す）
            SetBeatWidth();
            var timeline = session.Find("Seekmain");
            session.DoubleClickAt(timeline, Beat(1), Row(0));
            var byKey = ReadMessageAfter(() => Press(Ctrl, Shift, FlaUI.Core.WindowsAPI.VirtualKeyShort.KEY_A));
            Assert.Equal(ReadMessageOf(session.FindMenuItem("editMenu", "AutoPlacementMenu", "AutoPlaceSelectionMenuItem")), byKey);
        }

        [Fact]
        public void Dock_ShowsTheSettingsAndChecksValues()
        {
            CreateProject();
            SetBeatWidth();
            var timeline = session.Find("Seekmain");
            session.DoubleClickAt(timeline, Beat(1), Row(0));

            // 設定を表示する項目は、ドックを出して前に出す（ここでは初めから出ている）
            session.RightClickForPopup(timeline, Beat(2), Row(1), "TimeLineAutoPlacementSettingsMenuItem").AsMenuItem().Invoke();
            session.FindMenuItem("editMenu", "AutoPlacementMenu", "AutoPlacementSettingsMenuItem").Invoke();
            var difficulty = session.Find("AutoPlacementDifficulty").AsTextBox();
            Assert.Equal("20", difficulty.Text);
            // 初めは置くたびに種を変える（使った種を出すだけで、書き換えられない）
            Assert.True(session.Find("AutoPlacementNewSeed").AsCheckBox().IsChecked);
            Assert.True(session.Find("AutoPlacementSeed").AsTextBox().IsReadOnly);
            // 置いた後に並びを整えるのは、初めから行う
            Assert.True(session.Find("AutoPlacementEvenSpacing").AsCheckBox().IsChecked);
            Assert.True(session.Find("AutoPlacementSmoothAngles").AsCheckBox().IsChecked);

            // 正しくない値では置かず、メッセージを出す
            difficulty.Text = "abc";
            Assert.NotEmpty(ReadMessageOf(session.Find("AutoPlacementNewLayer")));
            Save();
            Assert.Null(ProjectValue("Base.layer1"));
            Assert.Equal("", session.Find("AutoPlacementStatus").Name);
        }

        [Fact]
        public void Settings_AreSavedInTheProjectForEachDifficulty()
        {
            CreateProject();
            // 新しいプロジェクトには、初めの値を保存する
            Assert.Equal(("20", "1", "1"), (ProjectValue("Base.autoplacementdifficulty"), ProjectValue("Base.autoplacementnewseed"), ProjectValue("Base.autoplacementtemperature")));

            var difficulty = session.Find("AutoPlacementDifficulty").AsTextBox();
            var newSeed = session.Find("AutoPlacementNewSeed").AsCheckBox();
            var seed = session.Find("AutoPlacementSeed").AsTextBox();
            var temperature = session.Find("AutoPlacementTemperature").AsTextBox();
            var evenSpacing = session.Find("AutoPlacementEvenSpacing").AsCheckBox();
            var hideSourceLayer = session.Find("AutoPlacementHideSourceLayer").AsCheckBox();
            difficulty.Text = "35";
            // 種は、置くたびに変えないときだけ書き換えられる
            newSeed.IsChecked = false;
            seed.Text = "12345";
            temperature.Text = "0.8";
            evenSpacing.IsChecked = false;
            hideSourceLayer.IsChecked = false;
            Save();
            Assert.Equal(("35", "0", "12345", "0.8", "0"), (ProjectValue("Base.autoplacementdifficulty"), ProjectValue("Base.autoplacementnewseed"),
                ProjectValue("Base.autoplacementseed"), ProjectValue("Base.autoplacementtemperature"), ProjectValue("Base.autoplacementhidesourcelayer")));
            Assert.Equal(("0", "1"), (ProjectValue("Base.autoplacementevenspacing"), ProjectValue("Base.autoplacementsmoothangles")));

            // 開き直すと、保存した値に戻る（保存した後に変えた値は使わない）
            difficulty.Text = "50";
            temperature.Text = "1.5";
            evenSpacing.IsChecked = true;
            hideSourceLayer.IsChecked = true;
            ReopenProject();
            Assert.True(AppSession.WaitUntil(() => difficulty.Text == "35"), difficulty.Text);
            Assert.Equal(("12345", "0.8"), (seed.Text, temperature.Text));
            Assert.False(newSeed.IsChecked);
            Assert.False(evenSpacing.IsChecked);
            Assert.False(hideSourceLayer.IsChecked);

            // 難易度をコピーすると、設定もコピーする。OK は既定のボタン
            AppSession.InvokeAsync(session.FindMenuItem("DifficultyMenu", "CopyDifficultyMenuItem"));
            session.WaitForModal();
            System.Threading.Thread.Sleep(500);
            FlaUI.Core.Input.Keyboard.Type(FlaUI.Core.WindowsAPI.VirtualKeyShort.ENTER);
            Assert.True(session.WaitForNoModal(), session.DescribeModalWindows());
            session.FindMenuItem("DifficultyMenu", "DifficultyEasyMenuItem").Invoke();
            Assert.True(AppSession.WaitUntil(() => session.MainWindow.Title.Contains("Easy")), session.MainWindow.Title);
            Assert.Equal("35", difficulty.Text);

            // 難易度ごとに保存して、切り替えるとその難易度の設定にする
            difficulty.Text = "40";
            Save();
            Assert.Equal(("40", "35"), (ProjectValue("Easy.autoplacementdifficulty"), ProjectValue("Base.autoplacementdifficulty")));
            session.FindMenuItem("DifficultyMenu", "DifficultyBaseMenuItem").Invoke();
            Assert.True(AppSession.WaitUntil(() => session.MainWindow.Title.Contains("Base")), session.MainWindow.Title);
            Assert.Equal("35", difficulty.Text);
        }

        [Fact]
        public void NotesArePlacedOnANewLayerAndUndone()
        {
            if (!CopyModel())
            {
                return;
            }
            CreateProject();
            var emptySize = new FileInfo(LayerFile).Length;
            PlaceMarks();
            var sourceSize = new FileInfo(LayerFile).Length;

            AppSession.InvokeAsync(session.Find("AutoPlacementNewLayer"));
            var result = WaitForResult();

            // 新しいレイヤーは元のレイヤーの上に入り、元のレイヤーは隠す。元のレイヤーは変わらない。名前には使った種が入る
            Save();
            var layerName = ProjectValue("Base.layer1");
            Assert.Contains(session.Find("AutoPlacementSeed").AsTextBox().Text, layerName);
            Assert.Contains(layerName, result);
            Assert.Equal("0", ProjectValue("Base.layer0Visible"));
            Assert.Equal("1", ProjectValue("Base.layer1Visible"));
            Assert.Equal(sourceSize, new FileInfo(LayerFile).Length);
            var placedFile = Path.Combine(ProjectDirectory, "Base_layers", "layer1.ppd");
            var placedSize = new FileInfo(placedFile).Length;
            Assert.True(placedSize > emptySize, $"{placedSize} > {emptySize}");

            // 元に戻すと、置いたノーツがまとめて消える（レイヤーは残る）
            session.FindMenuItem("editMenu", "UndoMenuItem").Invoke();
            Save();
            Assert.Equal(emptySize, new FileInfo(placedFile).Length);
        }

        [Fact]
        public void SelectionIsReplacedInTheSameLayerAndUndone()
        {
            if (!CopyModel())
            {
                return;
            }
            CreateProject();
            var timeline = PlaceMarks();
            var source = File.ReadAllBytes(LayerFile);

            // 2 拍目と 3 拍目（同時押し）のマークを選んで、置き換える
            session.DragAt(timeline, Beat(1.5), Row(0), Beat(3.5), Row(3));
            AppSession.InvokeAsync(TimeLineAutoPlaceItem(timeline));
            Assert.NotEmpty(WaitForResult());

            // 新しいレイヤーは作らず、同じレイヤーのマークを置き換える
            Save();
            Assert.Null(ProjectValue("Base.layer1"));
            Assert.Equal("1", ProjectValue("Base.layer0Visible"));
            Assert.NotEqual(source, File.ReadAllBytes(LayerFile));

            // 1 回の「元に戻す」で元のマークに戻る
            session.FindMenuItem("editMenu", "UndoMenuItem").Invoke();
            Save();
            Assert.Equal(source, File.ReadAllBytes(LayerFile));
        }
    }
}
