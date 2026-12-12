using PPDEditor.Automation;
using PPDEditor.Mcp;
using PPDEditor.Mcp.Audio;
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Xunit;
using Xunit.Abstractions;

namespace UnitTests.PPDEditor
{
    /// <summary>
    /// MCP の曲の解析（audio_analyze）と、譜面のチェック（marks_check）のテストです。
    /// </summary>
    public sealed class McpAudioTests(ITestOutputHelper output)
    {
        const int Rate = 22050;

        /// <summary>
        /// 拍ごとにクリック、小節の頭に低い音、8 分の裏にハイハットのような雑音を鳴らした音を作ります。
        /// </summary>
        internal static float[] ClickTrack(double bpm, double firstBeat, double seconds, int rate = Rate, bool hats = true)
        {
            var samples = new float[(int)(seconds * rate)];
            var random = new Random(1);
            var beat = 60 / bpm;
            var index = 0;
            for (var t = firstBeat; t < seconds - 0.1; t += beat, index++)
            {
                var start = (int)Math.Round(t * rate);
                var downbeat = index % 4 == 0;
                for (int i = 0; i < 0.3 * rate && start + i < samples.Length; i++)
                {
                    var time = (double)i / rate;
                    var click = Math.Sin(2 * Math.PI * 1000 * time) * Math.Exp(-time / 0.01) * 0.5;
                    var kick = downbeat ? Math.Sin(2 * Math.PI * 60 * time) * Math.Exp(-time / 0.05) * 0.8 : 0;
                    samples[start + i] += (float)(click + kick);
                }
                if (hats)
                {
                    var hat = (int)Math.Round((t + beat / 2) * rate);
                    for (int i = 0; i < 0.02 * rate && hat + i < samples.Length; i++)
                    {
                        samples[hat + i] += (float)((random.NextDouble() * 2 - 1) * Math.Exp(-(double)i / rate / 0.004) * 0.15);
                    }
                }
            }
            return samples;
        }

        [Theory]
        [InlineData(128, 0.42)]
        [InlineData(150, 1.234)]
        [InlineData(97.5, 0.05)]
        [InlineData(174, 2.0)]
        public void Analyze_ClickTrack_FindsTempoAndFirstBeat(double bpm, double firstBeat)
        {
            var samples = ClickTrack(bpm, firstBeat, 40);
            var analysis = AudioAnalyzer.Analyze(samples, Rate, CancellationToken.None);
            var tempo = analysis.Tempo;
            Assert.NotNull(tempo);
            output.WriteLine($"bpm {tempo.Bpm} first {tempo.FirstBeat} score {tempo.Score} downbeat {tempo.DownbeatConfidence} candidates {string.Join(", ", tempo.Candidates)}");
            Assert.Equal(bpm, tempo.Bpm, 2);
            // 小節の頭（低い音のある拍）が、1 小節より前の位置で見つかる
            var bar = 4 * 60 / bpm;
            Assert.Equal(firstBeat % bar, tempo.FirstBeat, 0.005);
        }

        [Theory]
        [InlineData(129, 0.29, 129)]
        [InlineData(147.3, 0.3, 147.3)]
        public void Analyze_LongTrackWithJitter_FindsPreciseTempo(double bpm, double firstBeat, double expected)
        {
            // 人が演奏したように、出だしが ±5 ms ばらつく 90 秒の曲
            const int rate = Rate;
            var random = new Random(2);
            var samples = new float[90 * rate];
            var beat = 60 / bpm;
            var index = 0;
            for (var t = firstBeat; t < 89.5; t += beat / 2, index++)
            {
                var start = (int)Math.Round((t + (random.NextDouble() - 0.5) * 0.01) * rate);
                var onBeat = index % 2 == 0;
                for (int i = 0; i < 0.2 * rate && start + i < samples.Length; i++)
                {
                    var time = (double)i / rate;
                    var value = onBeat
                        ? Math.Sin(2 * Math.PI * (index % 8 == 0 ? 60 : 400) * time) * Math.Exp(-time / 0.04) * 0.7
                        : (random.NextDouble() * 2 - 1) * Math.Exp(-time / 0.005) * 0.3;
                    samples[start + i] += (float)value;
                }
            }
            var analysis = AudioAnalyzer.Analyze(samples, rate, CancellationToken.None);
            var tempo = analysis.Tempo;
            output.WriteLine($"bpm {tempo.Bpm} first {tempo.FirstBeat} score {tempo.Score} downbeat {tempo.DownbeatConfidence}");
            Assert.Equal(expected, tempo.Bpm, 0.02);
            // 小節の頭は曲しだいであいまいなので、拍の位置（表か裏か、何 ms ずれるか）だけを見る
            var offset = (tempo.FirstBeat - firstBeat) / beat;
            Assert.Equal(0, (offset - Math.Round(offset)) * beat, 0.004);
            Assert.True(AudioAnalyzer.Fit(analysis.Onsets, tempo.Bpm, tempo.FirstBeat).Stable);
        }

        [Fact]
        public void Analyze_ClickTrack_FindsEachClickOnTime()
        {
            const double bpm = 128;
            const double firstBeat = 0.42;
            var samples = ClickTrack(bpm, firstBeat, 20, hats: false);
            var analysis = AudioAnalyzer.Analyze(samples, Rate, CancellationToken.None);
            var expected = Enumerable.Range(0, 100).Select(i => firstBeat + i * 60 / bpm).Where(t => t < 19.9).ToArray();
            var errors = expected.Select(t => analysis.Onsets.Select(o => o.Time - t).OrderBy(Math.Abs).First()).ToArray();
            output.WriteLine($"mean {errors.Average() * 1000:F2} ms, max {errors.Max(Math.Abs) * 1000:F2} ms, onsets {analysis.Onsets.Length}");
            output.WriteLine(string.Join(" ", analysis.Onsets.Take(30).Select(o => $"{o.Time:F3}/{o.Strength:F2}/{o.Band}")));
            Assert.All(errors, e => Assert.InRange(e, -0.006, 0.006));
            // クリックのほかに、強い出だしはない
            Assert.True(analysis.Onsets.Count(o => o.Strength >= 0.2) <= expected.Length + 2, $"onsets: {analysis.Onsets.Length}");
            // 小節の頭は低い帯
            var downbeat = analysis.Onsets.OrderBy(o => Math.Abs(o.Time - firstBeat)).First();
            Assert.Equal(OnsetBand.Low, downbeat.Band);
        }

        [Fact]
        public void Analyze_Silence_HasNoTempo()
        {
            var analysis = AudioAnalyzer.Analyze(new float[Rate * 5], Rate, CancellationToken.None);
            Assert.Null(analysis.Tempo);
            Assert.Empty(analysis.Onsets);
        }

        [Fact]
        public void Analyze_FindsWhereTheMusicStartsAndTheLoudness()
        {
            // 前の 3 秒は無音、10 秒から先は小さい音
            var samples = ClickTrack(120, 3, 20);
            for (int i = 10 * Rate; i < samples.Length; i++)
            {
                samples[i] *= 0.05f;
            }
            var analysis = AudioAnalyzer.Analyze(samples, Rate, CancellationToken.None);
            output.WriteLine($"start {analysis.MusicStart} loud {AudioAnalyzer.Loudness(analysis, 4, 8)} quiet {AudioAnalyzer.Loudness(analysis, 12, 16)} silent {AudioAnalyzer.Loudness(analysis, 0, 2.5)}");
            Assert.InRange(analysis.MusicStart, 2.95, 3.05);
            Assert.True(AudioAnalyzer.Loudness(analysis, 4, 8) > 0.9);
            Assert.InRange(AudioAnalyzer.Loudness(analysis, 12, 16), 0.2, 0.5);
            Assert.Equal(0, AudioAnalyzer.Loudness(analysis, 0, 2.5));
        }

        [Fact]
        public void Fit_WrongBpm_Drifts()
        {
            var samples = ClickTrack(128, 0.5, 60);
            var analysis = AudioAnalyzer.Analyze(samples, Rate, CancellationToken.None);
            var good = AudioAnalyzer.Fit(analysis.Onsets, 128, 0.5);
            Assert.True(good.Stable);
            Assert.True(good.Alignment > 0.9, $"alignment {good.Alignment}");
            var wrong = AudioAnalyzer.Fit(analysis.Onsets, 128.3, 0.5);
            Assert.False(wrong.Stable);
            Assert.True(wrong.Alignment < good.Alignment);
        }

        [Theory]
        [InlineData(1, 16)]
        [InlineData(1, 24)]
        [InlineData(3, 32)]
        public void TryReadWave_StereoPcm_MixesToMonoAndDecimates(int format, int bits)
        {
            const int rate = 44100;
            using var stream = new MemoryStream();
            var frames = rate;
            WriteWave(stream, format, bits, 2, rate, frames, (frame, channel) => channel == 0 ? 0.5 : -0.25);
            stream.Position = 0;
            var wave = AudioDecoder.TryReadWave(stream);
            Assert.NotNull(wave);
            Assert.Equal(22050, wave.Value.Rate);
            Assert.Equal(frames / 2, wave.Value.Samples.Length);
            Assert.All(wave.Value.Samples, s => Assert.Equal(0.125, s, 3));
        }

        [Fact]
        public void TryReadWave_NotWave_ReturnsNull()
        {
            using var stream = new MemoryStream(Encoding.ASCII.GetBytes("ID3 not a wave file at all"));
            Assert.Null(AudioDecoder.TryReadWave(stream));
        }

        [Fact]
        public void PcmConverter_StartTime_PadsOrSkips()
        {
            var bytes = BitConverter.GetBytes((short)16384).Concat(BitConverter.GetBytes((short)16384)).ToArray();
            var late = new AudioDecoder.PcmConverter(false, 16, 1, 22050);
            late.StartAt(0.1);
            late.Add(bytes, bytes.Length);
            Assert.Equal(2205 + 2, late.ToArray().Length);
            var early = new AudioDecoder.PcmConverter(false, 16, 1, 22050);
            early.StartAt(-1.0 / 22050);
            // 途中で切れたバッファも、次のバッファとつなぐ
            early.Add(bytes, 3);
            early.Add(bytes[3..], 1);
            Assert.Equal([0.5f], early.ToArray());
        }

        [Fact]
        public void TimingService_FirstBeatAndBpmOffset_AreInverse()
        {
            var offset = TimingService.ToBpmOffset(0.42, 128);
            Assert.Equal(114.688, offset, 3);
            Assert.Equal(0.42, TimingService.GetOffsetSeconds(128, (float)offset), 5);
            Assert.Equal(0.42, TimingService.BeatsToSeconds(0, 128, (float)offset), 5);
        }

        private static void WriteWave(Stream stream, int format, int bits, int channels, int rate, int frames, Func<int, int, double> value)
        {
            var writer = new BinaryWriter(stream, Encoding.ASCII, true);
            var bytes = bits / 8;
            var dataSize = frames * channels * bytes;
            writer.Write(Encoding.ASCII.GetBytes("RIFF"));
            writer.Write(36 + 8 + dataSize);
            writer.Write(Encoding.ASCII.GetBytes("WAVE"));
            // 読み飛ばすチャンク
            writer.Write(Encoding.ASCII.GetBytes("LIST"));
            writer.Write(3);
            writer.Write(new byte[4]);
            writer.Write(Encoding.ASCII.GetBytes("fmt "));
            writer.Write(16);
            writer.Write((short)format);
            writer.Write((short)channels);
            writer.Write(rate);
            writer.Write(rate * channels * bytes);
            writer.Write((short)(channels * bytes));
            writer.Write((short)bits);
            writer.Write(Encoding.ASCII.GetBytes("data"));
            writer.Write(dataSize);
            for (int frame = 0; frame < frames; frame++)
            {
                for (int channel = 0; channel < channels; channel++)
                {
                    var v = value(frame, channel);
                    if (format == 3)
                    {
                        writer.Write((float)v);
                    }
                    else if (bits == 16)
                    {
                        writer.Write((short)Math.Round(v * 32767));
                    }
                    else
                    {
                        var i = (int)Math.Round(v * 8388607);
                        writer.Write((byte)(i & 0xFF));
                        writer.Write((byte)((i >> 8) & 0xFF));
                        writer.Write((byte)((i >> 16) & 0xFF));
                    }
                }
            }
            writer.Flush();
        }
    }

    /// <summary>
    /// 譜面のチェック（marks_check）のテストです。
    /// </summary>
    public sealed class McpChartCheckerTests
    {
        static CheckedMark Mark(MarkType type, float time, float x = 400, float y = 225, float? end = null, string layer = "L1", bool spread = false)
        {
            return new CheckedMark(layer, type, time, end, x, y, spread);
        }

        [Fact]
        public void Check_FindsEachKindOfProblem()
        {
            var marks = new[]
            {
                Mark(MarkType.Circle, 1, 100, 100),
                // 別のレイヤーの、同じ種類のほぼ同じ時間
                Mark(MarkType.Circle, 1.005f, 300, 100, layer: "L2"),
                // 0.5 秒後に近い位置
                Mark(MarkType.Cross, 1.5f, 110, 110),
                Mark(MarkType.Up, 3, 600, 300),
                Mark(MarkType.Square, 4, 795, 200),
                Mark(MarkType.Triangle, 9, 400, 225, end: 11),
            };
            var problems = ChartChecker.Check(marks, new ChartCheckOptions
            {
                MovieLength = 10,
                VisibleTypes = [MarkType.Square, MarkType.Cross, MarkType.Circle, MarkType.Triangle],
            });
            Assert.Collection(problems,
                p =>
                {
                    Assert.Equal(ChartChecker.TooClose, p.Code);
                    Assert.Equal("L2", p.Mark.Layer);
                    Assert.Equal("L1", p.Other.Layer);
                },
                p =>
                {
                    Assert.Equal(ChartChecker.Overlap, p.Code);
                    Assert.Equal(MarkType.Cross, p.Mark.Type);
                    Assert.Equal(MarkType.Circle, p.Other.Type);
                    Assert.Equal(14.1, p.Distance);
                },
                p => Assert.Equal(ChartChecker.HiddenType, p.Code),
                p => Assert.Equal(ChartChecker.Edge, p.Code),
                p => Assert.Equal(ChartChecker.AfterEnd, p.Code));
        }

        [Fact]
        public void Check_SimultaneousMarks_OverlapOnlyWhenTheGameDoesNotSpreadThem()
        {
            CheckedMark[] Pair(bool spread)
            {
                return [Mark(MarkType.Circle, 2, spread: spread), Mark(MarkType.Cross, 2, spread: spread)];
            }
            var options = new ChartCheckOptions();
            Assert.Single(ChartChecker.Check(Pair(false), options), p => p.Code == ChartChecker.Overlap);
            Assert.Empty(ChartChecker.Check(Pair(true), options));
        }

        [Fact]
        public void Check_HoldCoversLaterMarks()
        {
            // ホールドの間は画面に残るので、終わりから overlapWindow の間に同じ位置に出るマークは重なる
            var marks = new[] { Mark(MarkType.Circle, 1, end: 5), Mark(MarkType.Cross, 5.5f), Mark(MarkType.Square, 7) };
            var problems = ChartChecker.Check(marks, new ChartCheckOptions());
            var overlap = Assert.Single(problems);
            Assert.Equal(MarkType.Cross, overlap.Mark.Type);
            Assert.Equal(0.5, overlap.Gap);
            // 同じ種類のマークがホールドの途中にあれば too_close
            var inside = ChartChecker.Check([Mark(MarkType.Circle, 1, end: 5), Mark(MarkType.Circle, 3, 100, 100)], new ChartCheckOptions());
            Assert.Equal(ChartChecker.TooClose, Assert.Single(inside).Code);
        }
    }
}
