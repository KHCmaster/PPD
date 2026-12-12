using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace PPDEditor.Mcp.Audio
{
    /// <summary>
    /// 音の出だしが強い周波数の帯です。
    /// </summary>
    internal enum OnsetBand
    {
        /// <summary>200 Hz まで（バスドラムやベース）。</summary>
        Low,
        /// <summary>200〜2000 Hz（スネア、声、多くの楽器）。</summary>
        Mid,
        /// <summary>2000 Hz から（ハイハット、シンバル）。</summary>
        High,
    }

    /// <summary>
    /// 音の出だし（オンセット）です。
    /// </summary>
    /// <param name="Time">時間（秒）。</param>
    /// <param name="Strength">強さ（0〜1。曲の中の強い出だしが 1）。</param>
    /// <param name="Band">いちばん強く変わった帯。</param>
    /// <param name="Low">低い帯の強さ（小節の頭を探すのに使う）。</param>
    internal readonly record struct Onset(double Time, double Strength, OnsetBand Band, double Low);

    /// <summary>
    /// テンポの推定です。
    /// </summary>
    /// <param name="Bpm">BPM。</param>
    /// <param name="FirstBeat">小節の頭になる拍のうち、いちばん早いもの（秒、0 以上で 1 小節より前）。</param>
    /// <param name="Score">拍の位置に出だしがそろっている度合い（拍の位置の重みの割合）。</param>
    /// <param name="DownbeatConfidence">小節の頭の選び方の確かさ（0〜1）。</param>
    internal sealed record TempoEstimate(double Bpm, double FirstBeat, double Score, double DownbeatConfidence, (double Bpm, double Score)[] Candidates);

    /// <summary>
    /// グリッドと出だしのずれです。
    /// </summary>
    /// <param name="Alignment">強い出だしのうち、8 分のグリッドから 25 ms 以内にあるものの割合（重みつき）。</param>
    /// <param name="Drift">8 小節ごとの、出だしのグリッドからのずれ（ms、中央値）。[時間, ずれ]。</param>
    internal sealed record GridFit(double Alignment, (double Time, double Milliseconds)[] Drift)
    {
        /// <summary>
        /// ずれが小さく、テンポが変わっていないように見えるかです。
        /// </summary>
        public bool Stable
        {
            get { return Drift.All(d => Math.Abs(d.Milliseconds) <= 15); }
        }
    }

    /// <summary>
    /// 曲を解析した結果です（ファイルごとに 1 回作って使い回す）。
    /// </summary>
    internal sealed class AudioAnalysis
    {
        public double Duration { get; init; }

        /// <summary>
        /// 1 フレームの秒数です。
        /// </summary>
        public double FrameSeconds { get; init; }

        /// <summary>
        /// フレームごとの音の大きさ（RMS の dB）です。
        /// </summary>
        public float[] Decibels { get; init; }

        public Onset[] Onsets { get; init; }

        public TempoEstimate Tempo { get; init; }

        /// <summary>
        /// 音が始まる時間と終わる時間（いちばん大きいところから 30 dB 以内）です。
        /// </summary>
        public double MusicStart { get; init; }

        public double MusicEnd { get; init; }

        /// <summary>
        /// 大きさの基準（大きいところの dB）です。
        /// </summary>
        public double LoudDecibels { get; init; }
    }

    /// <summary>
    /// 曲の音から、テンポ、拍の位置、音の出だし、大きさを求めます（audio_analyze）。
    /// </summary>
    /// <remarks>
    /// 出だしは、短い時間ごとの周波数の強さ（対数）が増えた量（spectral flux）の山です。
    /// テンポは、出だしの強さの自己相関で候補を選び、出だしの時間を拍の長さで畳んだときに 1 か所に集まる BPM と位置を細かく探します。
    /// </remarks>
    internal static class AudioAnalyzer
    {
        /// <summary>
        /// 解析に使うサンプリング周波数の目安です（これに近くなるように間引く）。
        /// </summary>
        public const int TargetRate = 22050;

        const int FrameSize = 512;
        const int Hop = 128;

        // 窓の始まりから、急な音の出だしで flux が最大になるところまでの遅れ（窓の長さに対する割合）。クリックの音で合わせた
        const double OnsetLatencyFrames = 0.64;

        public const double MinBpm = 60;
        public const double MaxBpm = 240;

        /// <summary>
        /// 解析します。
        /// </summary>
        /// <param name="samples">モノラルの音（-1〜1）。</param>
        /// <param name="rate">サンプリング周波数。</param>
        public static AudioAnalysis Analyze(float[] samples, int rate, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(samples);
            var frameSeconds = (double)Hop / rate;
            var (flux, bands, decibels) = Spectrum(samples, rate, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            var onsets = PickOnsets(flux, bands, frameSeconds, (double)FrameSize / rate);
            var loud = LoudLevel(decibels, frameSeconds);
            var audible = Enumerable.Range(0, decibels.Length).Where(i => decibels[i] > loud - 30).ToArray();
            var tempo = EstimateTempo(flux, frameSeconds, onsets, (double)samples.Length / rate, cancellationToken);
            return new AudioAnalysis
            {
                Duration = (double)samples.Length / rate,
                FrameSeconds = frameSeconds,
                Decibels = decibels,
                Onsets = onsets,
                Tempo = tempo,
                MusicStart = audible.Length > 0 ? audible[0] * frameSeconds : 0,
                MusicEnd = audible.Length > 0 ? Math.Min((double)samples.Length / rate, (audible[^1] * Hop + FrameSize) / (double)rate) : 0,
                LoudDecibels = loud,
            };
        }

        #region スペクトル

        /// <summary>
        /// フレームごとの flux（全体と 3 つの帯）と、大きさ（dB）を求めます。
        /// </summary>
        private static (float[] Flux, float[][] Bands, float[] Decibels) Spectrum(float[] samples, int rate, CancellationToken cancellationToken)
        {
            var frames = samples.Length < FrameSize ? 0 : (samples.Length - FrameSize) / Hop + 1;
            var bins = FrameSize / 2 + 1;
            var window = new double[FrameSize];
            for (int i = 0; i < FrameSize; i++)
            {
                window[i] = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / FrameSize);
            }
            int Bin(double hz)
            {
                return Math.Clamp((int)Math.Round(hz * FrameSize / rate), 1, bins - 1);
            }
            var lowEnd = Bin(200);
            var midEnd = Bin(2000);

            // フレームごとの対数の強さ。並列に計算する
            var magnitudes = new float[frames][];
            var decibels = new float[frames];
            var options = new ParallelOptions { CancellationToken = cancellationToken };
            Parallel.For(0, frames, options, () => (Re: new double[FrameSize], Im: new double[FrameSize]), (frame, state, buffers) =>
            {
                var start = frame * Hop;
                double energy = 0;
                for (int i = 0; i < FrameSize; i++)
                {
                    var value = samples[start + i];
                    energy += value * value;
                    buffers.Re[i] = value * window[i];
                    buffers.Im[i] = 0;
                }
                Fft.Transform(buffers.Re, buffers.Im);
                var magnitude = new float[bins];
                for (int k = 0; k < bins; k++)
                {
                    var amplitude = Math.Sqrt(buffers.Re[k] * buffers.Re[k] + buffers.Im[k] * buffers.Im[k]) * 2 / FrameSize;
                    magnitude[k] = (float)Math.Log(1 + 100 * amplitude);
                }
                magnitudes[frame] = magnitude;
                decibels[frame] = (float)(10 * Math.Log10(energy / FrameSize + 1e-12));
                return buffers;
            }, _ => { });

            var flux = new float[frames];
            var bands = new[] { new float[frames], new float[frames], new float[frames] };
            for (int frame = 1; frame < frames; frame++)
            {
                var current = magnitudes[frame];
                var previous = magnitudes[frame - 1];
                double low = 0, mid = 0, high = 0;
                for (int k = 1; k < bins; k++)
                {
                    var rise = current[k] - previous[k];
                    if (rise <= 0)
                    {
                        continue;
                    }
                    if (k < lowEnd)
                    {
                        low += rise;
                    }
                    else if (k < midEnd)
                    {
                        mid += rise;
                    }
                    else
                    {
                        high += rise;
                    }
                }
                bands[0][frame] = (float)low;
                bands[1][frame] = (float)mid;
                bands[2][frame] = (float)high;
                flux[frame] = (float)(low + mid + high);
            }
            return (flux, bands, decibels);
        }

        #endregion

        #region 出だし

        /// <summary>
        /// flux の山を出だしにします。
        /// </summary>
        /// <param name="frameSeconds">1 フレームの秒数。</param>
        /// <param name="windowSeconds">窓の長さ（秒）。</param>
        private static Onset[] PickOnsets(float[] flux, float[][] bands, double frameSeconds, double windowSeconds)
        {
            var count = flux.Length;
            if (count < 3)
            {
                return [];
            }
            // まわり（前後 0.1 秒）の平均より十分に大きい山だけを取る
            var radius = Math.Max(1, (int)Math.Round(0.1 / frameSeconds));
            var prefix = new double[count + 1];
            for (int i = 0; i < count; i++)
            {
                prefix[i + 1] = prefix[i] + flux[i];
            }
            var positive = flux.Where(f => f > 0).Select(f => (double)f).ToArray();
            var floor = Percentile(positive, 0.5, 0) * 0.5;
            var neighborhood = Math.Max(1, (int)Math.Round(0.02 / frameSeconds));
            var minGap = 0.03;
            var peaks = new List<(int Frame, double Value)>();
            for (int i = 1; i < count - 1; i++)
            {
                var value = flux[i];
                if (value <= floor)
                {
                    continue;
                }
                var isPeak = true;
                for (int j = Math.Max(0, i - neighborhood); j <= Math.Min(count - 1, i + neighborhood) && isPeak; j++)
                {
                    if (flux[j] > value || (flux[j] == value && j < i))
                    {
                        isPeak = false;
                    }
                }
                if (!isPeak)
                {
                    continue;
                }
                var from = Math.Max(0, i - radius);
                var to = Math.Min(count, i + radius + 1);
                var mean = (prefix[to] - prefix[from]) / (to - from);
                if (value > mean * 1.3)
                {
                    peaks.Add((i, value));
                }
            }
            if (peaks.Count == 0)
            {
                return [];
            }
            var scale = Percentile(peaks.Select(p => p.Value), 0.95, 1);
            var bandScales = bands.Select(band => Percentile(peaks.Select(p => (double)band[p.Frame]), 0.9, 1)).ToArray();
            var onsets = new List<Onset>();
            foreach (var (frame, value) in peaks)
            {
                // 山の頂上を 2 次式で補う
                var before = flux[frame - 1];
                var after = flux[frame + 1];
                var denominator = before - 2 * value + after;
                var shift = denominator < 0 ? Math.Clamp(0.5 * (before - after) / denominator, -0.5, 0.5) : 0;
                var time = (frame + shift) * frameSeconds + OnsetLatencyFrames * windowSeconds;
                var strength = Math.Min(1, value / scale);
                var bandValues = new[] { bands[0][frame] / bandScales[0], bands[1][frame] / bandScales[1], bands[2][frame] / bandScales[2] };
                var band = (OnsetBand)Array.IndexOf(bandValues, bandValues.Max());
                var low = bands[0][frame] / bandScales[0];
                if (onsets.Count > 0 && time - onsets[^1].Time < minGap)
                {
                    if (strength > onsets[^1].Strength)
                    {
                        onsets[^1] = new Onset(time, strength, band, low);
                    }
                    continue;
                }
                onsets.Add(new Onset(time, strength, band, low));
            }
            return [.. onsets.Where(o => o.Strength >= 0.05).Select(o => o with { Time = Math.Max(0, o.Time) })];
        }

        #endregion

        #region テンポ

        private static TempoEstimate EstimateTempo(float[] flux, double frameSeconds, Onset[] onsets, double duration, CancellationToken cancellationToken)
        {
            var strong = onsets.Where(o => o.Strength >= 0.15).ToArray();
            if (strong.Length < 8 || duration < 4)
            {
                return null;
            }
            // 1. 出だしの強さの自己相関から、候補の BPM を選ぶ
            var envelope = Envelope(flux, frameSeconds);
            var minLag = (int)Math.Floor(60 / (MaxBpm * 2) / frameSeconds);
            var maxLag = (int)Math.Ceiling(60 / (MinBpm / 2) / frameSeconds);
            var correlation = new double[maxLag + 2];
            Parallel.For(minLag, maxLag + 2, new ParallelOptions { CancellationToken = cancellationToken }, lag =>
            {
                double sum = 0;
                for (int i = 0; i + lag < envelope.Length; i++)
                {
                    sum += envelope[i] * envelope[i + lag];
                }
                correlation[lag] = sum / Math.Max(1, envelope.Length - lag);
            });
            double At(double lag)
            {
                var index = (int)Math.Floor(lag);
                if (index < minLag || index + 1 >= correlation.Length)
                {
                    return 0;
                }
                var fraction = lag - index;
                return correlation[index] * (1 - fraction) + correlation[index + 1] * fraction;
            }
            // 拍の長さ、その 2 倍（2 拍）、半分（8 分）の相関。8 分の相関を入れると、3:2 の取り違え（174 と 116 など）が減る。
            // リズムゲームの曲に多い速さを少し優先する
            double Comb(double bpm)
            {
                var lag = 60 / bpm / frameSeconds;
                var prior = Math.Exp(-0.5 * Math.Pow(Math.Log2(bpm / 140) / 0.9, 2));
                return (At(lag) + 0.5 * At(2 * lag) + 0.5 * At(lag / 2)) * prior;
            }
            var coarse = new List<(double Bpm, double Score)>();
            for (var bpm = MinBpm; bpm <= MaxBpm; bpm += 0.5)
            {
                var lag = 60 / bpm / frameSeconds;
                coarse.Add((bpm, Comb(bpm)));
            }
            var peaksOfScore = coarse.Where((c, i) => i > 0 && i < coarse.Count - 1 && c.Score >= coarse[i - 1].Score && c.Score >= coarse[i + 1].Score)
                .OrderByDescending(c => c.Score).Take(5).ToArray();
            if (peaksOfScore.Length == 0 || !(peaksOfScore[0].Score > 0))
            {
                return null;
            }

            // 2. 候補のまわり（±2%）で、出だしが拍の位置にいちばんそろう BPM を細かく探す。
            //    8 分のグリッドに出だしがよくそろう候補の中から、相関のいちばん大きいものを選ぶ
            //    （そろう度合いだけで選ぶと、8 分の裏の音も拍に入る速いテンポが選ばれてしまう）
            var refined = peaksOfScore.Select(peak =>
            {
                var r = Refine(strong, peak.Bpm, Math.Round(peak.Bpm * 0.02, 2), 0.01);
                return (Result: r, peak.Score, Fit(strong, r.Bpm, r.Phase, 0).Alignment);
            }).ToArray();
            var maxAlignment = refined.Max(r => r.Alignment);
            var chosen = refined.Where(r => r.Alignment >= maxAlignment - 0.1).OrderByDescending(r => r.Score).First();
            var best = chosen.Result;
            var top = chosen.Score;
            double Relative(double bpm)
            {
                return Math.Round(Comb(bpm) / top, 3);
            }
            var candidates = new List<(double Bpm, double Score)>();
            foreach (var other in refined.Where(r => r != chosen))
            {
                candidates.Add((Math.Round(other.Result.Bpm, 2), Math.Round(other.Score / top, 3)));
            }
            // 半分と 2 倍も、どちらが正しいかは曲によるので候補に入れる
            foreach (var factor in new[] { 0.5, 2.0 })
            {
                var related = Math.Round(best.Bpm * factor, 2);
                if (!candidates.Any(c => Math.Abs(c.Bpm - related) < 1))
                {
                    candidates.Add((related, Relative(related)));
                }
            }

            // 3. 8 分のグリッドの近くにある出だしの時間に、直線を当てはめて BPM と位置を精密にする（数分の曲で数 ms もずれないように）
            var (fittedBpm, fittedPhase, residual) = Regress(strong, best.Bpm, best.Phase);
            best = (fittedBpm, fittedPhase, Score(strong, fittedBpm, fittedPhase));
            // 整数か 0.5 刻みの BPM でも同じくらい合うならそれにする（多くの曲はそう作られている）
            var round = Math.Round(best.Bpm * 2) / 2;
            if (Math.Abs(round - best.Bpm) < 0.1)
            {
                var roundPhase = FitPhase(strong, round, best.Phase);
                var roundResidual = Residual(strong, round, roundPhase);
                if (roundResidual <= residual * 1.15 + 0.0005)
                {
                    best = (round, roundPhase, Score(strong, round, roundPhase));
                }
            }

            var period = 60 / best.Bpm;
            // 4. 表と裏: ハイハットのような高い音は 8 分の裏にも多く、強さだけで畳むと裏を拍に選ぶことがある。
            //    低い音（キックやベース）の出だしが裏のほうにずっと多いときは、半拍ずらす
            double onBeat = 0, offBeat = 0;
            foreach (var onset in strong)
            {
                if (Deviation(onset.Time, best.Bpm, best.Phase, 0.03) == null)
                {
                    continue;
                }
                var k = (long)Math.Round((onset.Time - best.Phase) / (period / 2));
                if (k % 2 == 0)
                {
                    onBeat += onset.Low;
                }
                else
                {
                    offBeat += onset.Low;
                }
            }
            if (offBeat > onBeat * 1.5)
            {
                var phase = (best.Phase + period / 2) % period;
                best = (best.Bpm, phase, Score(strong, best.Bpm, phase));
            }

            // 5. 小節の頭: 4 つの位置のうち、低い音の出だしがいちばん多い拍
            var sums = new double[4];
            foreach (var onset in strong)
            {
                var position = (onset.Time - best.Phase) / period;
                var nearest = Math.Round(position);
                if (Math.Abs(position - nearest) * period > 0.04)
                {
                    continue;
                }
                var index = (int)(((long)nearest % 4 + 4) % 4);
                sums[index] += onset.Low;
            }
            var order = Enumerable.Range(0, 4).OrderByDescending(i => sums[i]).ToArray();
            var downbeat = best.Phase + order[0] * period;
            var bar = period * 4;
            var firstBeat = ((downbeat % bar) + bar) % bar;
            var confidence = sums[order[0]] > 0 ? (sums[order[0]] - sums[order[1]]) / sums[order[0]] : 0;
            return new TempoEstimate(best.Bpm, firstBeat, best.Score, Math.Round(confidence, 2), [.. candidates.OrderByDescending(c => c.Score).Take(5)]);
        }

        /// <summary>
        /// 出だしの強さ（前後 0.15 秒の平均を引いて、負を 0 にしたもの）です。
        /// </summary>
        private static double[] Envelope(float[] flux, double frameSeconds)
        {
            var radius = Math.Max(1, (int)Math.Round(0.15 / frameSeconds));
            var prefix = new double[flux.Length + 1];
            for (int i = 0; i < flux.Length; i++)
            {
                prefix[i + 1] = prefix[i] + flux[i];
            }
            var envelope = new double[flux.Length];
            for (int i = 0; i < flux.Length; i++)
            {
                var from = Math.Max(0, i - radius);
                var to = Math.Min(flux.Length, i + radius + 1);
                envelope[i] = Math.Max(0, flux[i] - (prefix[to] - prefix[from]) / (to - from));
            }
            return envelope;
        }

        /// <summary>
        /// BPM を center ± range の中で step ごとに試し、出だしを拍の長さで畳んだときにいちばん 1 か所に集まるものを返します。
        /// </summary>
        /// <returns>BPM、拍の位置（秒、0 以上で 1 拍より前）、そろう度合い（拍の位置から 25 ms 以内の重みの割合）。</returns>
        public static (double Bpm, double Phase, double Score) Refine(IReadOnlyList<Onset> onsets, double center, double range, double step)
        {
            const double binSeconds = 0.002;
            const double sigma = 0.008;
            var kernelRadius = (int)Math.Ceiling(3 * sigma / binSeconds);
            var kernel = new double[kernelRadius * 2 + 1];
            for (int i = -kernelRadius; i <= kernelRadius; i++)
            {
                kernel[i + kernelRadius] = Math.Exp(-0.5 * Math.Pow(i * binSeconds / sigma, 2));
            }
            var total = onsets.Sum(o => o.Strength);
            (double Bpm, double Phase, double Score) best = (center, 0, -1);
            var steps = step > 0 ? (int)Math.Round(range / step) : 0;
            for (int s = -steps; s <= steps; s++)
            {
                var bpm = center + s * step;
                if (bpm <= 0)
                {
                    continue;
                }
                var period = 60 / bpm;
                var binCount = Math.Max(1, (int)Math.Round(period / binSeconds));
                var histogram = new double[binCount];
                foreach (var onset in onsets)
                {
                    var phase = onset.Time / period;
                    phase -= Math.Floor(phase);
                    histogram[Math.Min(binCount - 1, (int)(phase * binCount))] += onset.Strength;
                }
                // 山を滑らかにしていちばん高い位置
                var bestBin = 0;
                var bestValue = double.MinValue;
                var smooth = new double[binCount];
                for (int b = 0; b < binCount; b++)
                {
                    double sum = 0;
                    for (int k = -kernelRadius; k <= kernelRadius; k++)
                    {
                        sum += histogram[((b + k) % binCount + binCount) % binCount] * kernel[k + kernelRadius];
                    }
                    smooth[b] = sum;
                    if (sum > bestValue)
                    {
                        bestValue = sum;
                        bestBin = b;
                    }
                }
                var left = smooth[(bestBin - 1 + binCount) % binCount];
                var right = smooth[(bestBin + 1) % binCount];
                var denominator = left - 2 * bestValue + right;
                var offset = denominator < 0 ? Math.Clamp(0.5 * (left - right) / denominator, -0.5, 0.5) : 0;
                var phaseSeconds = ((bestBin + 0.5 + offset) * period / binCount) % period;
                // そろう度合いは、山の位置から 25 ms 以内にある出だしの重みの割合
                double near = 0;
                foreach (var onset in onsets)
                {
                    var position = (onset.Time - phaseSeconds) / period;
                    if (Math.Abs(position - Math.Round(position)) * period <= 0.025)
                    {
                        near += onset.Strength;
                    }
                }
                var score = total > 0 ? near / total : 0;
                // 同じくらいなら、滑らかにした山の高いほう（細かい位置まで合っているほう）
                var value = score + bestValue / Math.Max(total, 1e-9) * 1e-3;
                if (value > best.Score)
                {
                    best = (bpm, phaseSeconds, value);
                }
            }
            return (best.Bpm, best.Phase, Math.Round(Math.Min(1, best.Score), 4));
        }

        // 8 分のグリッドの線と、近くの出だしのずれ（秒）。線から離れすぎたもの（8 分の間の音）は null
        private static double? Deviation(double time, double bpm, double phase, double limit)
        {
            var half = 30 / bpm;
            var position = (time - phase) / half;
            var deviation = (position - Math.Round(position)) * half;
            return Math.Abs(deviation) <= limit ? deviation : null;
        }

        /// <summary>
        /// 8 分のグリッドの近く（30 ms 以内）にある出だしの時間に、重みつきの最小 2 乗で直線（拍の位置と 8 分の長さ）を当てはめます。
        /// </summary>
        /// <returns>BPM、拍の位置（秒、0 以上で 1 拍より前）、ずれの RMS（秒）。</returns>
        internal static (double Bpm, double Phase, double Residual) Regress(IReadOnlyList<Onset> onsets, double bpm, double phase)
        {
            for (int iteration = 0; iteration < 5; iteration++)
            {
                var half = 30 / bpm;
                double sw = 0, sk = 0, st = 0, skk = 0, skt = 0;
                foreach (var onset in onsets)
                {
                    if (onset.Strength < 0.3 || Deviation(onset.Time, bpm, phase, 0.03) == null)
                    {
                        continue;
                    }
                    var k = Math.Round((onset.Time - phase) / half);
                    var w = onset.Strength;
                    sw += w;
                    sk += w * k;
                    st += w * onset.Time;
                    skk += w * k * k;
                    skt += w * k * onset.Time;
                }
                var denominator = sw * skk - sk * sk;
                if (sw < 4 || !(denominator > 0))
                {
                    break;
                }
                var slope = (sw * skt - sk * st) / denominator;
                if (!(slope > 0) || Math.Abs(30 / slope - bpm) > bpm * 0.02)
                {
                    break;
                }
                // k = 0 は元の拍の位置なので、切片も拍の位置
                phase = (st - slope * sk) / sw;
                bpm = 30 / slope;
            }
            var period = 60 / bpm;
            phase = ((phase % period) + period) % period;
            return (bpm, phase, Residual(onsets, bpm, phase));
        }

        /// <summary>
        /// BPM を変えずに、拍の位置だけを出だしに合わせます。
        /// </summary>
        private static double FitPhase(IReadOnlyList<Onset> onsets, double bpm, double phase)
        {
            for (int iteration = 0; iteration < 3; iteration++)
            {
                double sum = 0, weight = 0;
                foreach (var onset in onsets)
                {
                    if (onset.Strength >= 0.3 && Deviation(onset.Time, bpm, phase, 0.03) is double deviation)
                    {
                        sum += deviation * onset.Strength;
                        weight += onset.Strength;
                    }
                }
                if (weight <= 0)
                {
                    break;
                }
                phase += sum / weight;
            }
            var period = 60 / bpm;
            return ((phase % period) + period) % period;
        }

        // 8 分のグリッドの近くにある出だしの、ずれの RMS（秒）
        private static double Residual(IReadOnlyList<Onset> onsets, double bpm, double phase)
        {
            double sum = 0, weight = 0;
            foreach (var onset in onsets)
            {
                if (onset.Strength >= 0.3 && Deviation(onset.Time, bpm, phase, 0.03) is double deviation)
                {
                    sum += deviation * deviation * onset.Strength;
                    weight += onset.Strength;
                }
            }
            return weight > 0 ? Math.Sqrt(sum / weight) : double.MaxValue;
        }

        // 拍の位置から 25 ms 以内にある出だしの重みの割合
        private static double Score(IReadOnlyList<Onset> onsets, double bpm, double phase)
        {
            var period = 60 / bpm;
            double near = 0, total = 0;
            foreach (var onset in onsets)
            {
                total += onset.Strength;
                var position = (onset.Time - phase) / period;
                if (Math.Abs(position - Math.Round(position)) * period <= 0.025)
                {
                    near += onset.Strength;
                }
            }
            return total > 0 ? Math.Round(near / total, 4) : 0;
        }

        /// <summary>
        /// グリッド（BPM と拍の 0 の位置）に、強い出だしがどれだけそろっているかを調べます。
        /// </summary>
        public static GridFit Fit(IReadOnlyList<Onset> onsets, double bpm, double firstBeat, double minStrength = 0.3)
        {
            var strong = onsets.Where(o => o.Strength >= minStrength).ToArray();
            if (strong.Length == 0 || !(bpm > 0))
            {
                return new GridFit(0, []);
            }
            var eighth = 30 / bpm;
            double Deviation(Onset onset)
            {
                var position = (onset.Time - firstBeat) / eighth;
                return (position - Math.Round(position)) * eighth;
            }
            var total = strong.Sum(o => o.Strength);
            var aligned = strong.Where(o => Math.Abs(Deviation(o)) <= 0.025).Sum(o => o.Strength) / total;
            var windowSeconds = 8 * 4 * 60 / bpm;
            var drift = strong.GroupBy(o => (int)Math.Floor((o.Time - firstBeat) / windowSeconds))
                .Where(g => g.Count() >= 8)
                .OrderBy(g => g.Key)
                .Select(g =>
                {
                    var deviations = g.Select(Deviation).Where(d => Math.Abs(d) <= eighth / 2).OrderBy(d => d).ToArray();
                    var median = deviations.Length == 0 ? 0 : deviations[deviations.Length / 2];
                    return (Time: Math.Round(Math.Max(0, firstBeat + g.Key * windowSeconds), 3), Milliseconds: Math.Round(median * 1000, 1));
                }).ToArray();
            return new GridFit(Math.Round(aligned, 3), drift);
        }

        #endregion

        /// <summary>
        /// 区間の音の大きさ（0〜1。大きいところが 1、40 dB 小さいと 0）です。
        /// </summary>
        public static double Loudness(AudioAnalysis analysis, double from, double to)
        {
            var start = Math.Max(0, (int)Math.Floor(from / analysis.FrameSeconds));
            var end = Math.Min(analysis.Decibels.Length, (int)Math.Ceiling(to / analysis.FrameSeconds));
            if (end <= start)
            {
                return 0;
            }
            double power = 0;
            for (int i = start; i < end; i++)
            {
                power += Math.Pow(10, analysis.Decibels[i] / 10);
            }
            var decibels = 10 * Math.Log10(power / (end - start) + 1e-12);
            return Math.Round(Math.Clamp((decibels - (analysis.LoudDecibels - 40)) / 40, 0, 1), 2);
        }

        /// <summary>
        /// 曲の大きいところの大きさ（1 秒ごとの平均の dB のうち、上から 5% のところ）です。
        /// </summary>
        private static double LoudLevel(float[] decibels, double frameSeconds)
        {
            var span = Math.Max(1, (int)Math.Round(1 / frameSeconds));
            var levels = new List<double>();
            for (int start = 0; start < decibels.Length; start += span)
            {
                var end = Math.Min(decibels.Length, start + span);
                double power = 0;
                for (int i = start; i < end; i++)
                {
                    power += Math.Pow(10, decibels[i] / 10);
                }
                var level = 10 * Math.Log10(power / (end - start) + 1e-12);
                if (level > -100)
                {
                    levels.Add(level);
                }
            }
            return Percentile(levels, 0.95, -100);
        }

        private static double Percentile(IEnumerable<double> values, double p, double fallback)
        {
            var sorted = values.OrderBy(v => v).ToArray();
            if (sorted.Length == 0)
            {
                return fallback;
            }
            var value = sorted[Math.Clamp((int)Math.Round(p * (sorted.Length - 1)), 0, sorted.Length - 1)];
            return value > 0 || fallback <= 0 ? value : fallback;
        }
    }

    /// <summary>
    /// 2 のべき乗の長さの FFT です。
    /// </summary>
    internal static class Fft
    {
        public static void Transform(double[] re, double[] im)
        {
            var n = re.Length;
            for (int i = 1, j = 0; i < n; i++)
            {
                var bit = n >> 1;
                for (; (j & bit) != 0; bit >>= 1)
                {
                    j ^= bit;
                }
                j ^= bit;
                if (i < j)
                {
                    (re[i], re[j]) = (re[j], re[i]);
                    (im[i], im[j]) = (im[j], im[i]);
                }
            }
            for (int length = 2; length <= n; length <<= 1)
            {
                var angle = -2 * Math.PI / length;
                var wRe = Math.Cos(angle);
                var wIm = Math.Sin(angle);
                for (int i = 0; i < n; i += length)
                {
                    double uRe = 1, uIm = 0;
                    for (int k = 0; k < length / 2; k++)
                    {
                        var a = i + k;
                        var b = a + length / 2;
                        var tRe = re[b] * uRe - im[b] * uIm;
                        var tIm = re[b] * uIm + im[b] * uRe;
                        re[b] = re[a] - tRe;
                        im[b] = im[a] - tIm;
                        re[a] += tRe;
                        im[a] += tIm;
                        var next = uRe * wRe - uIm * wIm;
                        uIm = uRe * wIm + uIm * wRe;
                        uRe = next;
                    }
                }
            }
        }
    }
}
