using PPDEditor.ViewModels;
using PPDFramework;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text.Json.Serialization;
using static PPDEditor.Mcp.Tools.ToolSupport;

namespace PPDEditor.Mcp.Tools
{
    /// <summary>
    /// 再生、動画、テストプレイのツールです（playback_*、movie_set_trimming、game_*）。
    /// </summary>
    internal static class PlaybackTools
    {
        public static void Register(ToolRegistry registry)
        {
            registry.Add<PlaybackControlArgs, PlaybackResult>("playback_control", Toolsets.Core, "Control playback", ToolFlags.NoProject,
                "Play, pause or stop the movie (stop goes back to 0), toggle play/pause, or start/stop recording key presses as marks on the selected layer.",
                (call, args) => Control(args));
            registry.Add<PlaybackSeekArgs, PlaybackResult>("playback_seek", Toolsets.Core, "Seek", ToolFlags.NoProject,
                "Move the timeline and the movie to time (seconds), near a mark (as when selecting it), or by delta seconds. Give exactly one.",
                (call, args) => Seek(args));
            registry.Add<TrimmingArgs, TrimmingResult>("movie_set_trimming", Toolsets.Project, "Trim the movie", ToolFlags.Idempotent | ToolFlags.NoProject,
                "Cut the edges of the movie (Movie > Cut). Values between -1 and 1 are ratios of the size, others are pixels. " +
                "applyToIni also writes them to the song information (data.ini).",
                (call, args) => SetTrimming(call, args));
            registry.Add<GameStartArgs, GameResult>("game_start", Toolsets.App, "Start a test play", ToolFlags.Destructive | ToolFlags.OpenWorld,
                "Start PPD.exe to test-play the chart, from the current time or the beginning, optionally with auto play. As in the UI, the project is saved (overwritten) first. " +
                "viaMenu starts the game at the song selection of the project folder.",
                (call, args) => Start(args));
            registry.Add<NoArgs, GameResult>("game_stop", Toolsets.App, "Stop the test play", ToolFlags.Destructive | ToolFlags.NoProject,
                "Close the PPD.exe started by game_start.",
                (call, args) => Stop(call));
            registry.Add<GameOptionsArgs, GameOptionsResult>("game_set_options", Toolsets.App, "Set test play options", ToolFlags.Idempotent | ToolFlags.NoProject,
                "Set the options of game_start: connect (online), disableExpansion, and the MODs to use (full names from availableMods). " +
                "Omitted values stay. The options are saved with the project.",
                (call, args) => SetOptions(args));
        }

        #region playback

        private static PlaybackResult Control(PlaybackControlArgs args)
        {
            var editor = Editor;
            if (!editor.MovieInitialized)
            {
                throw McpToolException.InvalidArgument(Text("McpNoMovie"));
            }
            var game = editor.MyGame;
            switch (args.Action)
            {
                case PlaybackAction.Play:
                    if (game.Recording)
                    {
                        editor.RecordKeyCommand.Execute(null);
                    }
                    editor.Play();
                    break;
                case PlaybackAction.Pause:
                    editor.Pause();
                    break;
                case PlaybackAction.Stop:
                    editor.Stop();
                    break;
                case PlaybackAction.Toggle:
                    editor.PlayOrPause();
                    break;
                case PlaybackAction.RecordStart:
                    if (Layers.SelectedLayer == null)
                    {
                        throw McpToolException.NotFound(Text("McpWhatLayer"));
                    }
                    if (!game.Recording)
                    {
                        editor.RecordKeyCommand.Execute(null);
                    }
                    break;
                case PlaybackAction.RecordStop:
                    if (game.Recording)
                    {
                        editor.RecordKeyCommand.Execute(null);
                    }
                    break;
            }
            return State();
        }

        private static PlaybackResult Seek(PlaybackSeekArgs args)
        {
            var count = (args.Time != null ? 1 : 0) + (args.Mark != null ? 1 : 0) + (args.Delta != null ? 1 : 0);
            if (count != 1)
            {
                throw McpToolException.InvalidArgument(string.Format(Text("McpOneOf"), "time, mark, delta"));
            }
            var editor = Editor;
            var seekmain = WindowUtility.Seekmain;
            if (args.Mark != null)
            {
                var (layer, mark) = Refs.Mark(Layers.SelectedLayer ?? throw McpToolException.NotFound(Text("McpWhatLayer")), args.Mark, Tolerance(args.TimeTolerance));
                SelectionTools.SeekNear(layer.PPDData, mark);
                return State();
            }
            var time = args.Time ?? seekmain.Currenttime + args.Delta.Value;
            if (editor.MovieInitialized && editor.MovieLength > 0)
            {
                time = Math.Min(time, editor.MovieLength);
            }
            time = Math.Max(0, time);
            seekmain.Currenttime = time;
            editor.SeekMovie(time);
            return State();
        }

        private static PlaybackResult State()
        {
            var editor = Editor;
            var game = editor.MyGame;
            return new PlaybackResult
            {
                Playing = game?.Playing ?? false,
                Recording = game?.Recording ?? false,
                Time = WindowUtility.Seekmain.Currenttime,
                MovieLength = editor.MovieLength,
            };
        }

        #endregion

        #region movie_set_trimming

        private static TrimmingResult SetTrimming(ToolCall call, TrimmingArgs args)
        {
            var editor = Editor;
            if (!editor.MovieInitialized)
            {
                throw McpToolException.InvalidArgument(Text("McpNoMovie"));
            }
            var previous = editor.MovieTrimmingData ?? new MovieTrimmingData();
            var trimming = new MovieTrimmingData(args.Top ?? previous.Top, args.Left ?? previous.Left, args.Right ?? previous.Right, args.Bottom ?? previous.Bottom);
            var applyToIni = args.ApplyToIni ?? PPDStaticSetting.ApplyToIniMovieTrimming;
            var ini = WindowUtility.IniFileWriter.ViewModel;
            var iniKeys = new[] { "moviecutleft", "moviecutright", "moviecuttop", "moviecutbottom" };
            var previousIni = iniKeys.Select(k => ini.FindRow(k).Value).ToArray();
            var restore = new MovieTrimmingData(previous.Top, previous.Left, previous.Right, previous.Bottom);
            var operation = Operation(call);
            if (applyToIni)
            {
                operation.AddJournal(new DockJournalEntry("ini", ini, () =>
                {
                    editor.MovieTrimmingData = restore;
                    for (int i = 0; i < iniKeys.Length; i++)
                    {
                        ini.FindRow(iniKeys[i]).Value = previousIni[i];
                    }
                }, 256));
            }
            else
            {
                operation.AddJournal(new CheckedJournalEntry("movie", () => SameTrimming(editor.MovieTrimmingData, trimming), () => editor.MovieTrimmingData = restore));
            }
            editor.SetTrimming(trimming, applyToIni);
            return new TrimmingResult
            {
                Left = trimming.Left,
                Right = trimming.Right,
                Top = trimming.Top,
                Bottom = trimming.Bottom,
                AppliedToIni = applyToIni,
            };
        }

        private static bool SameTrimming(MovieTrimmingData a, MovieTrimmingData b)
        {
            return a != null && b != null && a.Left == b.Left && a.Right == b.Right && a.Top == b.Top && a.Bottom == b.Bottom;
        }

        #endregion

        #region game

        private static GameResult Start(GameStartArgs args)
        {
            var editor = Editor;
            if (editor.IsProcessRunning)
            {
                throw McpToolException.Busy(BusyReasons.GameRunning);
            }
            if (args.ViaMenu == true)
            {
                editor.StartGameFromMenuCommand.Execute(null);
            }
            else
            {
                var mode = (args.From == GameStartPoint.Current ? "Current" : "Beginning") + (args.Auto == true ? "Auto" : "");
                editor.StartGameCommand.Execute(mode);
            }
            if (!editor.IsProcessRunning)
            {
                throw new McpToolException(ErrorCodes.IoError, Text("McpGameNotStarted"));
            }
            return new GameResult { Running = true };
        }

        private static GameResult Stop(ToolCall call)
        {
            var editor = Editor;
            if (!editor.IsProcessRunning)
            {
                return new GameResult { Running = false };
            }
            Operation(call).Interaction.OnConfirm = (text, caption) => true;
            editor.StopGame();
            return new GameResult { Running = editor.IsProcessRunning, Stopped = true };
        }

        private static GameOptionsResult SetOptions(GameOptionsArgs args)
        {
            var editor = Editor;
            if (args.Connect is bool connect)
            {
                editor.Connect = connect;
            }
            if (args.DisableExpansion is bool disableExpansion)
            {
                editor.DisableExpansion = disableExpansion;
            }
            var available = AllMods(editor.Mods).Where(m => m.IsMod).Select(m => m.FullName).ToArray();
            if (args.Mods != null)
            {
                string[] unknown = [.. args.Mods.Where(m => !available.Contains(m, StringComparer.Ordinal))];
                if (unknown.Length > 0)
                {
                    throw McpToolException.NotFound(string.Join(", ", unknown), new { unknown, available });
                }
                editor.ModList = string.Join(",", args.Mods);
            }
            return new GameOptionsResult
            {
                Connect = editor.Connect,
                DisableExpansion = editor.DisableExpansion,
                Mods = string.IsNullOrEmpty(editor.ModList) ? [] : editor.ModList.Split(','),
                AvailableMods = available,
            };
        }

        private static IEnumerable<ModMenuItem> AllMods(IEnumerable<ModMenuItem> items)
        {
            foreach (var item in items)
            {
                yield return item;
                foreach (var child in AllMods(item.Children))
                {
                    yield return child;
                }
            }
        }

        #endregion
    }

    internal enum PlaybackAction
    {
        [JsonStringEnumMemberName("play")]
        Play,
        [JsonStringEnumMemberName("pause")]
        Pause,
        [JsonStringEnumMemberName("stop")]
        Stop,
        [JsonStringEnumMemberName("toggle")]
        Toggle,
        [JsonStringEnumMemberName("record_start")]
        RecordStart,
        [JsonStringEnumMemberName("record_stop")]
        RecordStop,
    }

    internal sealed class PlaybackControlArgs
    {
        [JsonRequired]
        public PlaybackAction Action { get; set; }
    }

    internal sealed class PlaybackSeekArgs
    {
        [Description("Time in seconds.")]
        public double? Time { get; set; }

        [Description("Seek near this mark (the layer defaults to the selected one).")]
        public MarkRef Mark { get; set; }

        [Description("Seconds to move from the current time.")]
        public double? Delta { get; set; }

        [Description("Seconds within which a mark time matches when it is not exact (default 0.0005).")]
        public double? TimeTolerance { get; set; }
    }

    internal sealed class PlaybackResult
    {
        public bool Playing { get; init; }

        public bool Recording { get; init; }

        [Description("Current time in seconds.")]
        public double Time { get; init; }

        public double MovieLength { get; init; }
    }

    internal sealed class TrimmingArgs
    {
        [Description("Left cut: ratio (-1 to 1) or pixels. Omit to keep.")]
        public float? Left { get; set; }

        public float? Right { get; set; }

        public float? Top { get; set; }

        public float? Bottom { get; set; }

        [Description("Also write to data.ini (default: the last choice in the UI).")]
        public bool? ApplyToIni { get; set; }
    }

    internal sealed class TrimmingResult : EditResult
    {
        public float Left { get; init; }

        public float Right { get; init; }

        public float Top { get; init; }

        public float Bottom { get; init; }

        public bool AppliedToIni { get; init; }
    }

    internal enum GameStartPoint
    {
        [JsonStringEnumMemberName("current")]
        Current,
        [JsonStringEnumMemberName("beginning")]
        Beginning,
    }

    internal sealed class GameStartArgs
    {
        [Description("current (default): from the current time. beginning: from the start time in data.ini.")]
        public GameStartPoint From { get; set; }

        [Description("Auto play.")]
        public bool? Auto { get; set; }

        [Description("Start at the song selection of the project folder instead.")]
        public bool? ViaMenu { get; set; }
    }

    internal sealed class GameResult : MessagesResult
    {
        [Description("True while PPD.exe runs.")]
        public bool Running { get; init; }

        public bool Stopped { get; init; }
    }

    internal sealed class GameOptionsArgs
    {
        public bool? Connect { get; set; }

        public bool? DisableExpansion { get; set; }

        [Description("MODs to use (full names). An empty list uses none.")]
        public string[] Mods { get; set; }
    }

    internal sealed class GameOptionsResult
    {
        public bool Connect { get; init; }

        public bool DisableExpansion { get; init; }

        public string[] Mods { get; init; }

        public string[] AvailableMods { get; init; }
    }
}
