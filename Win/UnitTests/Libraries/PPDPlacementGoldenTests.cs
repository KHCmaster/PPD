using PPDPlacement;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Xunit;
using Xunit.Abstractions;

namespace UnitTests.Libraries
{
    /// <summary>
    /// 自動配置のライブラリ（PPDPlacement）の結果を、照合用のデータ（モデルを作るときに、同じモデルと入力から CPU の fp32 で求めた途中の値と結果）と比べるテストです。
    /// </summary>
    /// <remarks>
    /// 照合用のデータは譜面から作るので、リポジトリには入れない。環境変数 PPD_PLACEMENT_TESTDATA にデータのフォルダーを指定したときだけ比べる（ないときは何もしない）。
    /// 配る int8 の重みのテストは、環境変数 PPD_PLACEMENT_MODEL にそのファイルも指定したときだけ行う。
    /// </remarks>
    public sealed class PPDPlacementGoldenTests(ITestOutputHelper output)
    {
        static readonly ConcurrentDictionary<string, PlacementModel> models = new();
        static readonly string[] forcedNames = ["v17_forced", "v15_forced"];

        static string TestDataDir()
        {
            var dir = Environment.GetEnvironmentVariable("PPD_PLACEMENT_TESTDATA");
            return !string.IsNullOrEmpty(dir) && Directory.Exists(dir) ? dir : null;
        }

        public static TheoryData<string> Cases()
        {
            var dir = TestDataDir();
            if (dir == null)
            {
                return [""];
            }
            var cases = new TheoryData<string>();
            foreach (var file in Directory.GetFiles(dir, "*.safetensors").Order())
            {
                using var reader = new SafeTensorsReader(file);
                if (reader.Metadata.ContainsKey("model"))
                {
                    cases.Add(Path.GetFileNameWithoutExtension(file));
                }
            }
            return cases;
        }

        sealed class Recorder : IGenerationObserver
        {
            public float[] Gvec { get; private set; }
            public float[] EncProj { get; private set; }
            public List<float[]> H { get; } = [];
            public List<float[]>[] Steps { get; } = [.. Enumerable.Range(0, Vocab.NSteps).Select(_ => new List<float[]>())];

            public void OnEncoded(float[] gvec, float[] encProj, int groups)
            {
                Gvec = (float[])gvec.Clone();
                EncProj = (float[])encProj.Clone();
            }

            public void OnDecoderState(int pos, ReadOnlySpan<float> h) => H.Add(h.ToArray());

            public void OnStep(int pos, int step, ReadOnlySpan<float> logits) => Steps[step].Add(logits.ToArray());
        }

        static GenerateOptions Options(JsonElement o)
        {
            var options = BaseOptions(o);
            // 生成のときの補正：データの options に書いたもの（ないときは補正なし。モデルのメタデータの補正は使わない）
            if (o.TryGetProperty("calib", out var calib) && calib.ValueKind == JsonValueKind.Object)
            {
                options.Calibration = Calibration.FromJson(calib.GetRawText());
            }
            else
            {
                options.Calibrate = false;
            }
            return options;
        }

        static GenerateOptions BaseOptions(JsonElement o) => new()
        {
            Temperature = o.GetProperty("temperature").GetDouble(),
            TopP = o.GetProperty("top_p").GetDouble(),
            MaxSimultaneous = o.GetProperty("max_simultaneous").GetInt32(),
            KeepGroups = o.GetProperty("keep_groups").GetBoolean(),
            Seed = (ulong)o.GetProperty("seed").GetInt64(),
            ReturnAll = o.GetProperty("return_all").GetBoolean(),
            HoldRules = o.GetProperty("hold_rules").GetBoolean(),
            // 生成した後に整える処理がなかったころのデータは、整えずに作ったもの
            EvenSpacing = o.TryGetProperty("even_spacing", out var evenSpacing) && evenSpacing.GetBoolean(),
            SmoothAngles = o.TryGetProperty("smooth_angles", out var smoothAngles) && smoothAngles.GetBoolean(),
        };

        static float MaxAbsDiff(float[] a, float[] b, int offsetB = 0)
        {
            float m = 0;
            for (int i = 0; i < a.Length; i++)
            {
                m = Math.Max(m, Math.Abs(a[i] - b[offsetB + i]));
            }
            return m;
        }

        [Theory]
        [MemberData(nameof(Cases))]
        public void MatchesTheReference(string name)
        {
            if (name == "")
            {
                output.WriteLine("PPD_PLACEMENT_TESTDATA is not set: skipped");
                return;
            }
            var dir = TestDataDir();
            using var golden = new SafeTensorsReader(Path.Combine(dir, name + ".safetensors"));
            var modelFile = golden.Metadata["model"];
            var model = models.GetOrAdd(modelFile, f => PlacementModel.Load(Path.Combine(dir, f)));
            var request = JsonFormat.ReadRequest(golden.Metadata["input"]);
            using var optionsDocument = JsonDocument.Parse(golden.Metadata["options"]);
            var options = Options(optionsDocument.RootElement);
            var expected = JsonFormat.ReadOutputNotes(golden.Metadata["output"]);
            int d = model.Config.DModel;

            // 特徴量
            var gtimes = golden.ReadDouble("gtimes");
            double bpm = request.Bpm;
            double phase = Features.EstimatePhase(gtimes, bpm);
            Assert.Equal(golden.ReadDouble("phase")[0], phase, 12);
            var gf = Features.Groups(gtimes, bpm, phase);
            Assert.Equal(golden.ReadInt64("gf.dbp").Select(v => (int)v), gf.Dbp);
            Assert.Equal(golden.ReadInt64("gf.dbn").Select(v => (int)v), gf.Dbn);
            Assert.Equal(golden.ReadInt64("gf.phase").Select(v => (int)v), gf.Phase);
            Assert.True(MaxAbsDiff(golden.ReadFloat("gf.cont"), gf.Cont) < 1e-6f, "group cont");
            var gl = Features.Global(request.Difficulty, bpm, gtimes.Length, gtimes[^1] - gtimes[0]);
            Assert.True(MaxAbsDiff(golden.ReadFloat("gl.cont"), gl.Cont) < 1e-6f, "global cont");
            Assert.Equal((int)golden.ReadInt64("gl.diff_bin")[0], gl.DiffBin);
            Assert.Equal(golden.ReadInt64("dtq").Select(v => (int)v), Features.GroupDtq(gtimes, bpm));

            // 生成
            var recorder = new Recorder();
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            var notes = new Generator(model).Generate(request, options, observer: recorder);
            stopwatch.Stop();
            float dg = MaxAbsDiff(recorder.Gvec, golden.ReadFloat("gvec"));
            float de = MaxAbsDiff(recorder.EncProj, golden.ReadFloat("enc_proj"));
            var hExpected = golden.ReadFloat("h");
            int nExpected = hExpected.Length / d;

            // 最初に結果が分かれたノーツまでの、各手順の差
            int nCommon = Math.Min(nExpected, recorder.H.Count);
            int firstNoteDiff = -1;
            for (int i = 0; i < Math.Min(expected.Count, notes.Count); i++)
            {
                if (!SameNote(expected[i], notes[i]))
                {
                    firstNoteDiff = i;
                    break;
                }
            }
            if (firstNoteDiff < 0 && expected.Count != notes.Count)
            {
                firstNoteDiff = Math.Min(expected.Count, notes.Count);
            }
            float dh = 0;
            for (int p = 0; p < nCommon; p++)
            {
                dh = Math.Max(dh, MaxAbsDiff(recorder.H[p], hExpected, p * d));
            }
            var stepDiff = new float[Vocab.NSteps];
            for (int s = 0; s < Vocab.NSteps; s++)
            {
                var lp = golden.ReadFloat("lp." + Vocab.StepNames[s]);
                int size = Vocab.StepSizes[s];
                for (int p = 0; p < Math.Min(nCommon, recorder.Steps[s].Count); p++)
                {
                    stepDiff[s] = Math.Max(stepDiff[s], MaxAbsDiff(recorder.Steps[s][p], lp, p * size));
                }
            }
            output.WriteLine($"{name}: {notes.Count} notes ({recorder.H.Count} steps, expected {nExpected}) in {stopwatch.ElapsedMilliseconds} ms");
            output.WriteLine($"  max|diff| gvec {dg:E1} enc {de:E1} h {dh:E1} | "
                + string.Join(" ", Vocab.StepNames.Select((n, s) => $"{n} {stepDiff[s]:E1}")));
            output.WriteLine(firstNoteDiff < 0 ? "  notes: identical" : $"  notes differ from #{firstNoteDiff}");

            Assert.True(dg < 1e-4f, $"gvec {dg}");
            Assert.True(de < 1e-3f, $"enc_proj {de}");
            Assert.True(dh < 1e-3f, $"h {dh}");
            for (int s = 0; s < Vocab.NSteps; s++)
            {
                Assert.True(stepDiff[s] < 2e-3f, $"{Vocab.StepNames[s]} {stepDiff[s]}");
            }
            Assert.Equal(-1, firstNoteDiff);
        }

        /// <summary>
        /// 配る int8 の重みでも、照合用のデータ（fp32）とほぼ同じ確率になること：全部の属性を与えた譜面で、与えた値の負の対数尤度（ノーツあたり）を比べる。
        /// </summary>
        [Fact]
        public void Int8Weights_KeepTheLikelihood()
        {
            var dir = TestDataDir();
            var int8 = Environment.GetEnvironmentVariable("PPD_PLACEMENT_MODEL");
            if (dir == null || !File.Exists(int8))
            {
                output.WriteLine("PPD_PLACEMENT_TESTDATA or PPD_PLACEMENT_MODEL is not set: skipped");
                return;
            }
            // 全部の属性を与えた実モデルのデータ（v17 か v15）
            var forced = forcedNames.Select(n => Path.Combine(dir, n + ".safetensors")).FirstOrDefault(File.Exists);
            if (forced == null)
            {
                output.WriteLine("no v17_forced / v15_forced in PPD_PLACEMENT_TESTDATA: skipped");
                return;
            }
            using var golden = new SafeTensorsReader(forced);
            var request = JsonFormat.ReadRequest(golden.Metadata["input"]);
            using var optionsDocument = JsonDocument.Parse(golden.Metadata["options"]);
            var model = models.GetOrAdd("int8", _ => PlacementModel.Load(int8));
            Assert.Equal("int8-row", model.Weights);
            var recorder = new Recorder();
            var notes = new Generator(model).Generate(request, Options(optionsDocument.RootElement), observer: recorder);
            // 与えた値：出力（文脈のノーツ）をビンにしたもの。グループの大きさは同じ時刻のノーツの数
            var sizes = notes.GroupBy(n => Math.Round(n.Time, 6)).ToDictionary(x => x.Key, x => x.Count());
            double nllInt8 = 0, nllRef = 0;
            float[][] lp = [.. Vocab.StepNames.Select(n => golden.ReadFloat("lp." + n))];
            for (int i = 0; i < notes.Count; i++)
            {
                var n = notes[i];
                bool first = i == 0 || Math.Round(notes[i - 1].Time, 6) != Math.Round(n.Time, 6);
                int holdClass = Vocab.HoldToClass(n.Hold, (n.EndTime - n.Time) * request.Bpm / 60.0);
                int[] values = [sizes[Math.Round(n.Time, 6)] - 1, Vocab.KindIndex(n.Kind), holdClass, Vocab.XToBin(n.X), Vocab.YToBin(n.Y), Vocab.AngleToBin(n.Angle)];
                for (int s = 0; s < Vocab.NSteps; s++)
                {
                    if (s == Vocab.StepNGroup && !first)
                    {
                        continue;
                    }
                    nllInt8 -= LogProb(s, recorder.Steps[s][i], values[s]);
                    nllRef -= LogProb(s, new ReadOnlySpan<float>(lp[s], i * Vocab.StepSizes[s], Vocab.StepSizes[s]), values[s]);
                }
            }
            nllInt8 /= notes.Count;
            nllRef /= notes.Count;
            output.WriteLine($"NLL/note: int8 {nllInt8:F4}, reference fp32 {nllRef:F4} ({notes.Count} notes)");
            Assert.True(Math.Abs(nllInt8 - nllRef) < 0.02, $"{nllInt8} vs {nllRef}");
        }

        /// <summary>
        /// 手順 s の値 v の対数確率です（ngroup はロジットなので log_softmax にする。ほかはコピーを混ぜた対数確率）。
        /// </summary>
        static double LogProb(int s, ReadOnlySpan<float> x, int v)
        {
            if (s != Vocab.StepNGroup)
            {
                return x[v];
            }
            double max = double.NegativeInfinity, sum = 0;
            foreach (var t in x)
            {
                max = Math.Max(max, t);
            }
            foreach (var t in x)
            {
                sum += Math.Exp(t - max);
            }
            return x[v] - max - Math.Log(sum);
        }

        static bool SameNote(NoteOutput a, NoteOutput b) =>
            Math.Abs(a.Time - b.Time) < 1e-9 && a.Kind == b.Kind && a.Hold == b.Hold && Math.Abs(a.EndTime - b.EndTime) < 1e-9
            && Math.Abs(a.X - b.X) < 1e-9 && Math.Abs(a.Y - b.Y) < 1e-9 && Math.Abs(a.Angle - b.Angle) < 1e-9;
    }
}
