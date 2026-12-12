using PPDEditor.Automation;
using PPDEditor.Mcp.Audio;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using static PPDEditor.Mcp.Tools.ToolSupport;

namespace PPDEditor.Mcp.Tools
{
    /// <summary>
    /// 曲の音を解析するツールです（audio_analyze）。モデルは曲を聴けないので、テンポや音の出だしを数値で渡す。
    /// </summary>
    internal static class AudioTools
    {
        const int DefaultOnsetLimit = 300;
        const int MaxOnsetLimit = 3000;

        static readonly Lock cacheLock = new();
        static (string Key, AudioAnalysis Analysis) cache;

        public static void Register(ToolRegistry registry)
        {
            registry.AddAsync<AudioAnalyzeArgs, AudioAnalyzeResult>("audio_analyze", Toolsets.Core, "Analyze the song", ToolFlags.ReadOnly | ToolFlags.NoProject,
                "Analyze the song's audio (the project's movie, or path), since you cannot hear it. tempo: bpm and firstBeat (seconds of the first beat of a bar); " +
                "put them on the layer with layers_update bpm and firstBeat so that the grid, snap and timeMode beats follow the music. " +
                "sections: for each bar, loudness (0-1) and onsets per beat, to find the intro, breaks and the loud parts. " +
                "onsets: times where sounds start, with strength (0-1), band (low: kick or bass, mid: snare, voice and most instruments, high: hi-hat) and beat number; " +
                "place marks on the strong ones. layerGrid tells how well a layer's grid fits the onsets (alignment 0-1; drift in ms per 8 bars that grows means a wrong bpm or a tempo change). " +
                "The first call decodes the audio, which takes a few seconds.",
                AnalyzeAsync);
        }

        private sealed record Context(string Path, LayerSummary Layer, float LayerBpm, float LayerOffset, int LayerBeatsPerBar);

        private static async Task<AudioAnalyzeResult> AnalyzeAsync(ToolCall call, AudioAnalyzeArgs args)
        {
            var include = args.Include == null || args.Include.Length == 0 ? [AudioPart.Tempo, AudioPart.Sections] : args.Include;
            var minStrength = Math.Clamp(args.MinStrength ?? 0.2, 0, 1);
            var limit = Math.Clamp(args.Limit ?? DefaultOnsetLimit, 1, MaxOnsetLimit);
            var context = await call.Services.Dispatcher.ReadAsync(() => ReadContext(args)).ConfigureAwait(false);
            var analysis = await Task.Run(() => GetAnalysis(context.Path, call.CancellationToken), call.CancellationToken).ConfigureAwait(false);

            var tempo = analysis.Tempo;
            var messages = new List<string>();
            TempoInfo tempoInfo = null;
            if (tempo != null)
            {
                var fit = AudioAnalyzer.Fit(analysis.Onsets, tempo.Bpm, tempo.FirstBeat);
                tempoInfo = new TempoInfo
                {
                    Bpm = Math.Round(tempo.Bpm, 2),
                    FirstBeat = Math.Round(tempo.FirstBeat, 4),
                    BpmOffset = Math.Round(TimingService.ToBpmOffset(tempo.FirstBeat, (float)tempo.Bpm), 3),
                    BeatsPerBar = 4,
                    Alignment = fit.Alignment,
                    Stable = fit.Stable,
                    Drift = [.. fit.Drift.Select(d => new[] { d.Time, d.Milliseconds })],
                    DownbeatConfidence = tempo.DownbeatConfidence,
                    Candidates = [.. tempo.Candidates.Select(c => new BpmCandidate { Bpm = c.Bpm, Score = c.Score })],
                };
                if (!fit.Stable)
                {
                    messages.Add(Text("McpAudioDrift"));
                }
                if (tempo.DownbeatConfidence < 0.1)
                {
                    messages.Add(Text("McpAudioDownbeatUncertain"));
                }
            }
            else
            {
                messages.Add(Text("McpAudioNoTempo"));
            }

            LayerGridInfo layerGrid = null;
            if (context.Layer != null && context.LayerBpm > 0)
            {
                var first = TimingService.GetOffsetSeconds(context.LayerBpm, context.LayerOffset);
                var fit = AudioAnalyzer.Fit(analysis.Onsets, context.LayerBpm, first);
                layerGrid = new LayerGridInfo
                {
                    Layer = context.Layer,
                    Bpm = context.LayerBpm,
                    FirstBeat = Math.Round(first, 4),
                    Alignment = fit.Alignment,
                    Stable = fit.Stable,
                    Drift = [.. fit.Drift.Select(d => new[] { d.Time, d.Milliseconds })],
                };
            }

            // 拍の番号と小節に使うグリッド
            double? gridBpm = null;
            double gridFirst = 0;
            var beatsPerBar = 4;
            var gridName = args.Grid;
            if (args.Grid == AudioGrid.Layer)
            {
                if (layerGrid == null)
                {
                    throw McpToolException.InvalidArgument(Text("McpAudioNoLayerGrid"));
                }
                gridBpm = layerGrid.Bpm;
                gridFirst = layerGrid.FirstBeat;
                beatsPerBar = context.LayerBeatsPerBar;
            }
            else if (tempo != null)
            {
                gridBpm = tempo.Bpm;
                gridFirst = tempo.FirstBeat;
            }
            double? Beat(double time)
            {
                return gridBpm is double bpm ? Math.Round((time - gridFirst) * bpm / 60, 3) : null;
            }

            var from = Math.Max(0, args.From ?? 0);
            var to = Math.Min(analysis.Duration, args.To ?? analysis.Duration);
            SectionsInfo sections = null;
            if (include.Contains(AudioPart.Sections))
            {
                sections = Sections(analysis, from, to, gridBpm, gridFirst, beatsPerBar);
            }
            OnsetsInfo onsets = null;
            if (include.Contains(AudioPart.Onsets))
            {
                var bands = args.Bands == null || args.Bands.Length == 0 ? null : args.Bands.Select(b => (OnsetBand)(int)b).ToHashSet();
                var selected = analysis.Onsets.Where(o => o.Time >= from && o.Time <= to && o.Strength >= minStrength && (bands == null || bands.Contains(o.Band))).ToArray();
                onsets = new OnsetsInfo
                {
                    Columns = ["time", "beat", "strength", "band"],
                    Rows = [.. selected.Take(limit).Select(o => new object[] { Math.Round(o.Time, 3), Beat(o.Time), Math.Round(o.Strength, 2), BandName(o.Band) })],
                    Total = selected.Length,
                    Truncated = selected.Length > limit ? true : null,
                };
            }
            return new AudioAnalyzeResult
            {
                File = context.Path,
                Duration = Math.Round(analysis.Duration, 3),
                MusicStart = Math.Round(analysis.MusicStart, 3),
                MusicEnd = Math.Round(analysis.MusicEnd, 3),
                Tempo = include.Contains(AudioPart.Tempo) ? tempoInfo : null,
                LayerGrid = include.Contains(AudioPart.Tempo) ? layerGrid : null,
                Grid = gridBpm == null ? null : gridName,
                Sections = sections,
                Onsets = onsets,
                Messages = [.. messages],
            };
        }

        private static Context ReadContext(AudioAnalyzeArgs args)
        {
            var editor = Editor;
            string path;
            if (args.Path != null)
            {
                path = ExistingFile(args.Path, "path");
            }
            else if (!editor.IsProjectLoaded)
            {
                throw McpToolException.NoProject();
            }
            else if (editor.MyGame == null || !editor.MovieInitialized || string.IsNullOrEmpty(editor.MovieFileName))
            {
                throw McpToolException.NotFound(Text("McpAudioNoMovie"));
            }
            else
            {
                path = editor.MovieFileName;
            }
            if (!editor.IsProjectLoaded)
            {
                return new Context(path, null, 0, 0, 4);
            }
            var layer = args.Layer == null ? Layers.SelectedLayer : Refs.Layer(args.Layer);
            if (layer == null)
            {
                return new Context(path, null, 0, 0, 4);
            }
            var sheet = layer.PPDData;
            return new Context(path, Refs.Summary(layer), sheet.BPM, sheet.BPMStart, BeatsPerBar(sheet.BeatType));
        }

        private static AudioAnalysis GetAnalysis(string path, CancellationToken cancellationToken)
        {
            string key;
            try
            {
                var info = new FileInfo(path);
                key = string.Join("|", info.FullName.ToUpperInvariant(), info.Length.ToString(CultureInfo.InvariantCulture), info.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw new McpToolException(ErrorCodes.IoError, e.Message, new { path });
            }
            lock (cacheLock)
            {
                if (cache.Key == key)
                {
                    return cache.Analysis;
                }
            }
            float[] samples;
            int rate;
            try
            {
                (samples, rate) = AudioDecoder.Decode(path, cancellationToken);
            }
            catch (AudioDecodeException e)
            {
                throw new McpToolException(ErrorCodes.NotSupported, string.Format(Text(e.MissingDecoder ? "McpAudioNoDecoder" : "McpAudioDecodeFailed"), path), new { path, reason = e.Message });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw new McpToolException(ErrorCodes.IoError, e.Message, new { path });
            }
            if (samples.Length == 0)
            {
                throw new McpToolException(ErrorCodes.NotSupported, string.Format(Text("McpAudioDecodeFailed"), path), new { path, reason = "no samples" });
            }
            var analysis = AudioAnalyzer.Analyze(samples, rate, cancellationToken);
            lock (cacheLock)
            {
                cache = (key, analysis);
            }
            return analysis;
        }

        private static SectionsInfo Sections(AudioAnalysis analysis, double from, double to, double? bpm, double first, int beatsPerBar)
        {
            var rows = new List<object[]>();
            if (bpm is double value && value > 0)
            {
                var bar = beatsPerBar * 60 / value;
                var index = (int)Math.Floor((from - first) / bar);
                for (var start = first + index * bar; start < to && rows.Count < 2000; index++, start += bar)
                {
                    var end = start + bar;
                    var count = analysis.Onsets.Count(o => o.Time >= start && o.Time < end && o.Strength >= 0.3);
                    rows.Add([index, Math.Round(Math.Max(0, start), 3), AudioAnalyzer.Loudness(analysis, Math.Max(0, start), end), Math.Round((double)count / beatsPerBar, 2)]);
                }
                return new SectionsInfo { Unit = "bar", Columns = ["bar", "time", "loudness", "onsetsPerBeat"], Rows = [.. rows] };
            }
            // テンポがわからないときは 2 秒ごと
            const double span = 2;
            for (var start = Math.Floor(from / span) * span; start < to && rows.Count < 2000; start += span)
            {
                var count = analysis.Onsets.Count(o => o.Time >= start && o.Time < start + span && o.Strength >= 0.3);
                rows.Add([Math.Round(start, 3), AudioAnalyzer.Loudness(analysis, start, start + span), Math.Round(count / span, 2)]);
            }
            return new SectionsInfo { Unit = "2s", Columns = ["time", "loudness", "onsetsPerSecond"], Rows = [.. rows] };
        }

        private static string BandName(OnsetBand band)
        {
            return band switch
            {
                OnsetBand.Low => "low",
                OnsetBand.Mid => "mid",
                _ => "high",
            };
        }
    }

    internal enum AudioPart
    {
        [JsonStringEnumMemberName("tempo")]
        Tempo,
        [JsonStringEnumMemberName("sections")]
        Sections,
        [JsonStringEnumMemberName("onsets")]
        Onsets,
    }

    internal enum AudioGrid
    {
        [JsonStringEnumMemberName("analysis")]
        Analysis,
        [JsonStringEnumMemberName("layer")]
        Layer,
    }

    internal enum AudioBand
    {
        [JsonStringEnumMemberName("low")]
        Low,
        [JsonStringEnumMemberName("mid")]
        Mid,
        [JsonStringEnumMemberName("high")]
        High,
    }

    internal sealed class AudioAnalyzeArgs : IMcpPathArgs
    {
        public IEnumerable<McpPathRequest> GetPaths()
        {
            yield return new("path", Path, McpPathKind.Read);
        }

        [Description("What to return: tempo, sections, onsets. Default: tempo and sections.")]
        public AudioPart[] Include { get; set; }

        [Description("Audio or movie file to analyze instead of the project's movie.")]
        public string Path { get; set; }

        [Description("Start of the range in seconds for sections and onsets.")]
        public double? From { get; set; }

        [Description("End of the range in seconds for sections and onsets.")]
        public double? To { get; set; }

        [Description("onsets: weakest strength to return (0-1, default 0.2). Lower it for quiet parts.")]
        public double? MinStrength { get; set; }

        [Description("onsets: only these bands.")]
        public AudioBand[] Bands { get; set; }

        [Description("onsets: how many to return (default 300, max 3000). Use from/to for the rest.")]
        public int? Limit { get; set; }

        [Description("Grid for beat numbers and bars: analysis (default; the estimated tempo) or layer (the layer's bpm and firstBeat).")]
        public AudioGrid Grid { get; set; }

        [Description("Layer for layerGrid and grid layer: index (0 = top) or id like \"L3\". Omit for the selected layer.")]
        public LayerRef Layer { get; set; }
    }

    internal sealed class BpmCandidate
    {
        public double Bpm { get; init; }

        [Description("How well this tempo fits compared with bpm (1 = as well; from the autocorrelation of the onsets, preferring 70-280 BPM).")]
        public double Score { get; init; }
    }

    internal sealed class TempoInfo
    {
        [Description("Estimated BPM (a whole or half number when it fits as well). Half or double tempo is also possible: see candidates.")]
        public double Bpm { get; init; }

        [Description("Time in seconds of the first beat of a bar (0 or later, less than one bar). Give it to layers_update firstBeat.")]
        public double FirstBeat { get; init; }

        [Description("The same as firstBeat in the editor's BPM offset unit.")]
        public double BpmOffset { get; init; }

        public int BeatsPerBar { get; init; }

        [Description("Share of strong onsets within 25 ms of the 8th-note grid (0-1; above 0.6 fits well).")]
        public double Alignment { get; init; }

        [Description("false when the onsets drift from the grid by more than 15 ms somewhere (tempo change or wrong BPM).")]
        public bool Stable { get; init; }

        [Description("[time, ms]: median offset of the onsets from the grid for every 8 bars.")]
        public double[][] Drift { get; init; }

        [Description("How sure the choice of the first beat of the bar is (0-1).")]
        public double DownbeatConfidence { get; init; }

        [Description("Other tempos that fit, best first.")]
        public BpmCandidate[] Candidates { get; init; }
    }

    internal sealed class LayerGridInfo
    {
        public LayerSummary Layer { get; init; }

        public double Bpm { get; init; }

        [Description("Time in seconds of beat 0 of the layer's grid.")]
        public double FirstBeat { get; init; }

        [Description("Share of strong onsets within 25 ms of the layer's 8th-note grid (0-1).")]
        public double Alignment { get; init; }

        public bool Stable { get; init; }

        [Description("[time, ms]: median offset of the onsets from the layer's grid for every 8 bars.")]
        public double[][] Drift { get; init; }
    }

    internal sealed class SectionsInfo
    {
        [Description("bar, or 2s when the tempo is unknown.")]
        public string Unit { get; init; }

        public string[] Columns { get; init; }

        [Description("bar (number on the grid; 0 starts at firstBeat), time (seconds), loudness (0-1, 1 = the loud parts of the song, 0 = 40 dB quieter), onsetsPerBeat (strong onsets).")]
        public object[][] Rows { get; init; }
    }

    internal sealed class OnsetsInfo
    {
        public string[] Columns { get; init; }

        [Description("time (seconds), beat (number on the grid), strength (0-1), band (low, mid, high).")]
        public object[][] Rows { get; init; }

        [Description("Number of onsets in the range with at least minStrength.")]
        public int Total { get; init; }

        public bool? Truncated { get; init; }
    }

    internal sealed class AudioAnalyzeResult
    {
        [Description("The analyzed file.")]
        public string File { get; init; }

        [Description("Length of the audio in seconds.")]
        public double Duration { get; init; }

        [Description("Where the sound starts and ends (within 30 dB of the loud parts).")]
        public double MusicStart { get; init; }

        public double MusicEnd { get; init; }

        public TempoInfo Tempo { get; init; }

        [Description("How well the layer's current grid fits the music.")]
        public LayerGridInfo LayerGrid { get; init; }

        [Description("The grid of beat numbers and bars.")]
        public AudioGrid? Grid { get; init; }

        public SectionsInfo Sections { get; init; }

        public OnsetsInfo Onsets { get; init; }

        [Description("Notes about the result.")]
        public string[] Messages { get; init; }
    }
}
