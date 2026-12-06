using PPDEditor.Models;
using PPDEditor.ViewModels.Dialogs;
using PPDEditor.ViewModels.Docks;
using PPDPlacement;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using UnitTests.Libraries;
using Xunit;
using Utility = PPDEditor.Utility;

namespace UnitTests.PPDEditor
{
    /// <summary>
    /// エディターの自動配置（設定のドック、生成の入力、モデルのダウンロード、進み具合のダイアログ）のテストです。言語ファイルを一時フォルダーにコピーして、日本語で動かす。
    /// </summary>
    /// <remarks>
    /// モデルのダウンロードは、テスト用のサーバー（localhost）から行う。本物のモデルを使うテストは、環境変数 PPD_PLACEMENT_MODEL にモデルのファイルを指定したときだけ行う。
    /// </remarks>
    public sealed class AutoPlacementTests : IDisposable
    {
        static readonly AutoPlacementSettings settings = new(150, 20, 7, 0.5f, true, false, false, true, true, true);
        // 置くボタンの種類（□×○△、R、L）
        static readonly int[] kinds = [0, 1, 2, 3, 8, 9];

        readonly TempFolder folder = new(setCurrentDirectory: true);

        public AutoPlacementTests()
        {
            AppFiles.CopyTo("PPDEditor", folder);
            Utility.ChangeLanguage("jp");
        }

        public void Dispose()
        {
            folder.Dispose();
        }

        /// <summary>
        /// 押したボタンを覚えておく、自動配置のドックのホストです。
        /// </summary>
        private sealed class FakeAutoPlacementHost : IAutoPlacementHost
        {
            public List<string> Calls { get; } = [];

            public void ReplaceSelection() => Calls.Add("selection");

            public void PlaceOnNewLayer() => Calls.Add("layer");
        }

        /// <summary>
        /// 知らされたその場で呼ぶ IProgress です（Progress&lt;T&gt; と違い、呼んだスレッドで順に呼ぶ）。
        /// </summary>
        private sealed class ListProgress : IProgress<double>
        {
            public List<double> Values { get; } = [];

            public void Report(double value)
            {
                lock (Values)
                {
                    Values.Add(value);
                }
            }
        }

        /// <summary>
        /// SynchronizationContext のないスレッドとして ViewModel を作ります（知らせた状態を、その場で表示に反映する）。
        /// </summary>
        private static ProgressViewModel CreateProgress(Func<Action<string, double?>, CancellationToken, Task> work)
        {
            var saved = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(null);
            try
            {
                return new ProgressViewModel("title", work);
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(saved);
            }
        }

        [Fact]
        public void CreateRequest_SortsMarksAndUsesHoldsOnlyWhenAsked()
        {
            (float, float?)[] marks = [(2, 3), (1, null), (1.5f, null), (1, null)];

            var request = AutoPlacement.CreateRequest(marks, settings, [(0, 1), (10, 0.5f)]);

            Assert.Equal((150.0, 20.0), (request.Bpm, request.Difficulty));
            Assert.Equal([1.0, 1.0, 1.5, 2.0], request.Notes.Select(n => n.Time));
            // タイミングのほかはモデルが決める
            Assert.All(request.Notes, n => Assert.False(n.HasAny));
            Assert.Equal((1.0, 0.5), (request.SlideScale.At(5), request.SlideScale.At(10)));

            request = AutoPlacement.CreateRequest(marks, settings with { UseInputHolds = true }, []);

            Assert.Equal([false, false, false, true], request.Notes.Select(n => n.Hold.Value));
            Assert.Equal(3.0, request.Notes[3].EndTime);
            Assert.Null(request.Notes[0].EndTime);
            Assert.Equal(1.0, request.SlideScale.At(5));
        }

        [Fact]
        public void CreateRequest_PutsTheContextFirstAtTheSameTime()
        {
            NoteInput[] context =
            [
                new() { Time = 3, Kind = 0, Hold = false, X = 100, Y = 200, Angle = 0 },
                new() { Time = 1, Kind = 2, Hold = true, EndTime = 1.5, X = 300, Y = 200, Angle = 1 },
            ];

            var request = AutoPlacement.CreateRequest([(2, null), (1, null)], settings, [], context);

            // 時間の順。同じ時間では文脈のノーツが先（モデルは、先に読んだノーツに続けて決める）
            Assert.Equal([1.0, 1.0, 2.0, 3.0], request.Notes.Select(n => n.Time));
            Assert.Same(context[1], request.Notes[0]);
            Assert.False(request.Notes[1].HasAny);
            Assert.Same(context[0], request.Notes[3]);
        }

        [Fact]
        public void Dock_ChecksValuesAndChangesTheSeedEachTime()
        {
            var viewModel = new AutoPlacementViewModel(new FakeAutoPlacementHost(), 51.02);

            Assert.Equal(String.Format(Utility.Language["APModelNote"], 51.02), viewModel.ModelNote);
            Assert.Contains("51 MB", viewModel.ModelNote);
            Assert.Equal(("20", "1"), (viewModel.Difficulty, viewModel.Temperature));
            Assert.Equal((true, false, false, true, true, true),
                (viewModel.HoldRules, viewModel.UseInputHolds, viewModel.KeepGroups, viewModel.EvenSpacing, viewModel.SmoothAngles, viewModel.HideSourceLayer));
            Assert.True(viewModel.NewSeedEachTime);
            Assert.True(ulong.Parse(viewModel.Seed) > 0);

            // 正しくない値では作らず、理由を返す。シードは変えない
            var seed = viewModel.Seed;
            viewModel.Difficulty = "100";
            Assert.Null(viewModel.CreateSettings(140, out var error));
            Assert.Equal(String.Format(Utility.Language["APInvalidValue"], Utility.Language["APDifficulty"]), error);
            Assert.Equal(seed, viewModel.Seed);
            viewModel.Difficulty = "25.5";
            viewModel.Temperature = "3";
            Assert.Null(viewModel.CreateSettings(140, out error));
            Assert.Equal(String.Format(Utility.Language["APInvalidValue"], Utility.Language["APTemperature"]), error);
            viewModel.Temperature = "0.5";
            // BPM はレイヤーのもの
            Assert.Null(viewModel.CreateSettings(0, out error));
            Assert.Equal(String.Format(Utility.Language["APInvalidBpm"], 0), error);

            // 置くたびに変えるときは、新しいシードにして欄に出す（欄の値は使わない）
            viewModel.KeepGroups = true;
            viewModel.SmoothAngles = false;
            viewModel.Seed = "abc";
            var settings = viewModel.CreateSettings(140, out error);
            Assert.Null(error);
            Assert.Equal(new AutoPlacementSettings(140, 25.5f, settings.Seed, 0.5f, true, false, true, true, false, true), settings);
            Assert.Equal(settings.Seed.ToString(), viewModel.Seed);
            Assert.InRange(settings.Seed, 1UL, 999999UL);

            // 変えないときは、欄のシードを使う
            viewModel.NewSeedEachTime = false;
            viewModel.Seed = "-1";
            Assert.Null(viewModel.CreateSettings(140, out error));
            Assert.Equal(String.Format(Utility.Language["APInvalidValue"], Utility.Language["APSeed"]), error);
            viewModel.Seed = "42";
            Assert.Equal(42UL, viewModel.CreateSettings(140, out _).Seed);
            Assert.Equal(42UL, viewModel.CreateSettings(140, out _).Seed);
            Assert.Equal("42", viewModel.Seed);
        }

        [Fact]
        public void Dock_ForwardsTheButtonsAndFollowsTheLanguage()
        {
            var host = new FakeAutoPlacementHost();
            var viewModel = new AutoPlacementViewModel(host, 51.02);

            viewModel.ReplaceSelectionCommand.Execute(null);
            viewModel.PlaceOnNewLayerCommand.Execute(null);
            Assert.Equal(["selection", "layer"], host.Calls);

            var changed = new List<string>();
            viewModel.PropertyChanged += (sender, e) => changed.Add(e.PropertyName);
            var japanese = viewModel.ModelNote;
            Utility.ChangeLanguage("en");
            Assert.Contains(nameof(AutoPlacementViewModel.ModelNote), changed);
            Assert.NotEqual(japanese, viewModel.ModelNote);
            Assert.Equal(String.Format(Utility.Language["APModelNote"], 51.02), viewModel.ModelNote);
        }

        [Fact]
        public void Dock_SavesTheSettingsInTheProjectAndReadsThem()
        {
            var viewModel = new AutoPlacementViewModel(new FakeAutoPlacementHost(), 51.02)
            {
                Difficulty = "35.5",
                NewSeedEachTime = false,
                Seed = "12345",
                Temperature = "0.8",
                HoldRules = false,
                UseInputHolds = true,
                KeepGroups = true,
                EvenSpacing = false,
                SmoothAngles = false,
                HideSourceLayer = false,
                Status = "result",
            };

            // プロジェクトのファイルでは、キーを難易度の後ろに付ける（[Base.autoplacementdifficulty]35.5 など）
            var saved = viewModel.GetProjectSettings();
            Assert.Equal(
            [
                "autoplacementdifficulty=35.5",
                "autoplacementseed=12345",
                "autoplacementnewseed=0",
                "autoplacementtemperature=0.8",
                "autoplacementholdrules=0",
                "autoplacementuseinputholds=1",
                "autoplacementkeepgroups=1",
                "autoplacementevenspacing=0",
                "autoplacementsmoothangles=0",
                "autoplacementhidesourcelayer=0",
            ], saved.Select(pair => pair.Key + "=" + pair.Value));

            // 読むと同じ設定になる。前の結果の表示は消す
            var values = saved.ToDictionary(pair => pair.Key, pair => pair.Value);
            var loaded = new AutoPlacementViewModel(new FakeAutoPlacementHost(), 51.02) { Status = "old result" };
            loaded.LoadProjectSettings(key => values[key]);
            Assert.Equal(("35.5", "12345", "0.8", ""), (loaded.Difficulty, loaded.Seed, loaded.Temperature, loaded.Status));
            Assert.Equal((false, false, true, true, false, false, false),
                (loaded.NewSeedEachTime, loaded.HoldRules, loaded.UseInputHolds, loaded.KeepGroups, loaded.EvenSpacing, loaded.SmoothAngles, loaded.HideSourceLayer));

            // 正しくない値は空で書く
            loaded.Difficulty = "abc";
            loaded.Seed = "-1";
            loaded.Temperature = "";
            values = loaded.GetProjectSettings().ToDictionary(pair => pair.Key, pair => pair.Value);
            Assert.Equal(("", "", ""), (values["autoplacementdifficulty"], values["autoplacementseed"], values["autoplacementtemperature"]));

            // 空の値、ない値（自動配置やその設定がなかったころのプロジェクト）、正しくない値は、初めの値にする
            values["autoplacementholdrules"] = "2";
            values.Remove("autoplacementhidesourcelayer");
            values.Remove("autoplacementevenspacing");
            values.Remove("autoplacementsmoothangles");
            loaded.LoadProjectSettings(key => values.GetValueOrDefault(key, ""));
            Assert.Equal(("20", "1"), (loaded.Difficulty, loaded.Temperature));
            Assert.InRange(ulong.Parse(loaded.Seed), 1UL, 999999UL);
            Assert.Equal((false, true, true, true, true, true, true),
                (loaded.NewSeedEachTime, loaded.HoldRules, loaded.UseInputHolds, loaded.KeepGroups, loaded.EvenSpacing, loaded.SmoothAngles, loaded.HideSourceLayer));

            // 新しいプロジェクトでは、全部を初めの値に戻す
            loaded.EvenSpacing = false;
            loaded.SmoothAngles = false;
            loaded.ResetSettings();
            Assert.Equal((true, true, false, false, true, true, true),
                (loaded.NewSeedEachTime, loaded.HoldRules, loaded.UseInputHolds, loaded.KeepGroups, loaded.EvenSpacing, loaded.SmoothAngles, loaded.HideSourceLayer));
        }

        [Fact]
        public void Dock_WritesNumbersInTheProjectTheSameWayInAnyCulture()
        {
            // 欄は今の言語の書き方（「,」を小数点にする言語では 0,8）で、プロジェクトのファイルには「.」で書く
            var culture = Thread.CurrentThread.CurrentCulture;
            Thread.CurrentThread.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            try
            {
                var viewModel = new AutoPlacementViewModel(new FakeAutoPlacementHost(), 51.02) { Difficulty = "35,5", Temperature = "0,8" };
                var values = viewModel.GetProjectSettings().ToDictionary(pair => pair.Key, pair => pair.Value);
                Assert.Equal(("35.5", "0.8"), (values["autoplacementdifficulty"], values["autoplacementtemperature"]));

                viewModel.LoadProjectSettings(key => values[key]);
                Assert.Equal(("35,5", "0,8"), (viewModel.Difficulty, viewModel.Temperature));
                var settings = viewModel.CreateSettings(140, out _);
                Assert.Equal((35.5f, 0.8f), (settings.Difficulty, settings.Temperature));
            }
            finally
            {
                Thread.CurrentThread.CurrentCulture = culture;
            }
        }

        [Fact]
        public void CreateOptions_CopiesSettings()
        {
            var options = AutoPlacement.CreateOptions(settings with { HoldRules = false, KeepGroups = true, SmoothAngles = false });

            Assert.Equal((0.5, 7UL, false, true), (options.Temperature, options.Seed.Value, options.HoldRules, options.KeepGroups));
            Assert.Equal((true, false), (options.EvenSpacing, options.SmoothAngles));
            // 上位の候補だけにしない（学習した譜面に最も近い）
            Assert.Equal(1.0, options.TopP);
        }

        [Fact]
        public async Task Progress_ClosesWithOkWhenTheWorkEnds()
        {
            ProgressViewModel shown = null;
            (string, bool, double) during = default;
            using var progress = CreateProgress(async (report, cancellationToken) =>
            {
                report("a", 0.25);
                during = (shown.Message, shown.IsIndeterminate, shown.Percentage);
                await Task.Yield();
                report("b", null);
            });
            shown = progress;
            bool? closed = null;
            progress.CloseRequested += ok => closed = ok;

            await progress.RunAsync();

            Assert.True(closed);
            Assert.Equal(("a", false, 25.0), during);
            Assert.Equal(("b", true, 0.0), (progress.Message, progress.IsIndeterminate, progress.Percentage));
            Assert.Equal("title", progress.Title);
            Assert.False(progress.IsRunning);
            Assert.False(progress.IsCanceled);
            Assert.Null(progress.Error);

            // 2 回目は何もしない
            closed = null;
            await progress.RunAsync();
            Assert.Null(closed);
        }

        [Fact]
        public async Task Progress_KeepsTheError()
        {
            using var progress = CreateProgress((report, cancellationToken) => throw new InvalidOperationException("failed"));
            bool? closed = null;
            progress.CloseRequested += ok => closed = ok;

            await progress.RunAsync();

            Assert.False(closed);
            Assert.Equal("failed", Assert.IsType<InvalidOperationException>(progress.Error).Message);
            Assert.False(progress.IsCanceled);
        }

        [Fact]
        public async Task Progress_CancelsTheWork()
        {
            var started = new TaskCompletionSource();
            using var progress = CreateProgress(async (report, cancellationToken) =>
            {
                started.SetResult();
                await Task.Delay(Timeout.Infinite, cancellationToken);
            });
            bool? closed = null;
            progress.CloseRequested += ok => closed = ok;

            var run = progress.RunAsync();
            await started.Task;
            Assert.True(progress.IsRunning);
            progress.CancelCommand.Execute(null);
            await run;

            Assert.False(closed);
            Assert.True(progress.IsCanceled);
            Assert.Null(progress.Error);
            // 終わった後の取り消しは何もしない
            progress.CancelCommand.Execute(null);
        }

        [Fact]
        public async Task ModelFile_DownloadsAndChecksTheHash()
        {
            byte[] data = [.. Enumerable.Range(0, 300000).Select(i => (byte)(i * 7 + i / 1000))];
            var sha256 = Convert.ToHexStringLower(SHA256.HashData(data));
            using var server = new TestWebServer();
            server.On("/placement/v1/model.safetensors", _ => new TestWebServer.Response(HttpStatusCode.OK, data));
            var uri = new Uri(server.BaseUrl + "/placement/v1/model.safetensors");
            var file = new PlacementModelFile(folder.Combine("placement", "model.safetensors"), uri, data.Length, sha256);
            Assert.False(file.IsValid());

            var progress = new ListProgress();
            await file.DownloadAsync(progress, CancellationToken.None);

            Assert.Equal(data, File.ReadAllBytes(file.Path));
            Assert.True(file.IsValid());
            Assert.False(File.Exists(file.Path + ".download"));
            Assert.Equal(1.0, progress.Values[^1]);
            Assert.True(progress.Values.Zip(progress.Values.Skip(1)).All(p => p.First <= p.Second));

            // 大きさが同じでも、中身が違えば使わない（更新日時が変わったら確かめ直す）
            File.WriteAllBytes(file.Path, new byte[data.Length]);
            File.SetLastWriteTimeUtc(file.Path, DateTime.UtcNow.AddMinutes(1));
            Assert.False(file.IsValid());
            File.WriteAllBytes(file.Path, [1, 2, 3]);
            Assert.False(file.IsValid());
        }

        [Fact]
        public async Task ModelFile_KeepsNothingWhenTheDownloadIsWrong()
        {
            byte[] data = [.. Enumerable.Range(0, 1000).Select(i => (byte)i)];
            var sha256 = Convert.ToHexStringLower(SHA256.HashData(data));
            using var server = new TestWebServer();
            server.On("/model", _ => new TestWebServer.Response(HttpStatusCode.OK, data));
            var uri = new Uri(server.BaseUrl + "/model");

            // SHA-256 が違う
            var wrongHash = new PlacementModelFile(folder.Combine("placement", "a.safetensors"), uri, data.Length, new string('0', 64));
            var error = await Assert.ThrowsAsync<InvalidDataException>(() => wrongHash.DownloadAsync(null, CancellationToken.None));
            Assert.Equal(Utility.Language["APInvalidDownload"], error.Message);
            Assert.False(File.Exists(wrongHash.Path));
            Assert.False(File.Exists(wrongHash.Path + ".download"));

            // 思っていたより大きい、小さい
            var tooLarge = new PlacementModelFile(folder.Combine("placement", "b.safetensors"), uri, data.Length - 1, sha256);
            await Assert.ThrowsAsync<InvalidDataException>(() => tooLarge.DownloadAsync(null, CancellationToken.None));
            var tooSmall = new PlacementModelFile(folder.Combine("placement", "c.safetensors"), uri, data.Length + 1, sha256);
            await Assert.ThrowsAsync<InvalidDataException>(() => tooSmall.DownloadAsync(null, CancellationToken.None));
            Assert.False(File.Exists(tooLarge.Path));
            Assert.False(File.Exists(tooSmall.Path));

            // サイトにない
            var missing = new PlacementModelFile(folder.Combine("placement", "d.safetensors"), new Uri(server.BaseUrl + "/none"), data.Length, sha256);
            await Assert.ThrowsAsync<HttpRequestException>(() => missing.DownloadAsync(null, CancellationToken.None));
            Assert.False(File.Exists(missing.Path));
        }

        [Fact]
        public async Task Run_StopsWhenTheModelCannotBeDownloaded()
        {
            using var server = new TestWebServer();
            var file = new PlacementModelFile(folder.Combine("placement", "model.safetensors"), new Uri(server.BaseUrl + "/model"), 10, new string('0', 64));
            var request = AutoPlacement.CreateRequest([(1, null), (2, null)], settings, []);
            var messages = new List<(string Message, double? Fraction)>();

            await Assert.ThrowsAsync<HttpRequestException>(() => AutoPlacement.RunAsync(file, request, AutoPlacement.CreateOptions(settings),
                (message, fraction) =>
                {
                    lock (messages)
                    {
                        messages.Add((message, fraction));
                    }
                }, CancellationToken.None));

            Assert.Equal([(Utility.Language["APChecking"], null), (String.Format(Utility.Language["APDownloading"], file.SizeInMegabytes), 0)], messages);
        }

        /// <summary>
        /// 本物のモデルを、ダウンロードして、読み込んで、ノーツを決めます（環境変数 PPD_PLACEMENT_MODEL にモデルのファイルを指定したときだけ）。
        /// </summary>
        [Fact]
        public async Task Run_DownloadsLoadsAndPlaces()
        {
            var modelPath = Environment.GetEnvironmentVariable("PPD_PLACEMENT_MODEL");
            if (string.IsNullOrEmpty(modelPath) || !File.Exists(modelPath))
            {
                return;
            }
            var data = File.ReadAllBytes(modelPath);
            using var server = new TestWebServer();
            server.On("/model", _ => new TestWebServer.Response(HttpStatusCode.OK, data));
            var file = new PlacementModelFile(folder.Combine("placement", "model.safetensors"), new Uri(server.BaseUrl + "/model"), data.Length,
                Convert.ToHexStringLower(SHA256.HashData(data)));
            // 120 BPM の 8 分音符（2 拍ごとに同時押しのマーク）
            var marks = Enumerable.Range(0, 64).Select(i => (Time: 2 + i * 0.25f, EndTime: (float?)null))
                .Concat(Enumerable.Range(0, 16).Select(i => (Time: 2 + i * 1f, EndTime: (float?)null)));
            var request = AutoPlacement.CreateRequest(marks, settings with { Bpm = 120 }, []);
            var options = AutoPlacement.CreateOptions(settings);
            var messages = new List<string>();
            void Report(string message, double? fraction)
            {
                lock (messages)
                {
                    messages.Add(message);
                }
            }

            var notes = await AutoPlacement.RunAsync(file, request, options, Report, CancellationToken.None);

            Assert.Single(server.Requests);
            Assert.Equal([Utility.Language["APChecking"], String.Format(Utility.Language["APDownloading"], file.SizeInMegabytes),
                Utility.Language["APLoading"], Utility.Language["APGenerating"]], messages.Distinct());
            var times = request.Notes.Select(n => n.Time).ToHashSet();
            Assert.All(notes, n => Assert.Contains(n.Time, times));
            Assert.True(notes.Count >= 64);
            Assert.All(notes, n => Assert.Contains(n.Kind, kinds));
            // 同時押しのマークの数は守る
            Assert.All(notes.GroupBy(n => n.Time).Where(g => g.Key % 1 == 0), g => Assert.True(g.Count() >= 2));

            // 2 回目はダウンロードしない。同じ設定なら同じ結果
            var again = await AutoPlacement.RunAsync(file, request, options, (message, fraction) => { }, CancellationToken.None);
            Assert.Single(server.Requests);
            Assert.Equal(notes.Select(n => (n.Time, n.Kind, n.Hold, n.EndTime, n.X, n.Y, n.Angle)), again.Select(n => (n.Time, n.Kind, n.Hold, n.EndTime, n.X, n.Y, n.Angle)));
        }
    }
}
