using PPDEditor.Automation;
using PPDEditor.Command.PPDSheet;
using PPDEditor.ViewModels;
using PPDEditor.ViewModels.Docks;
using System;
using System.Globalization;

namespace PPDEditor.Mcp.Tools
{
    /// <summary>
    /// ツールで共通に使うものです（UI のスレッドで使う）。
    /// </summary>
    internal static class ToolSupport
    {
        public static MainWindowViewModel Editor
        {
            get { return WindowUtility.Editor; }
        }

        public static LayerManagerViewModel Layers
        {
            get { return WindowUtility.LayerManager.ViewModel; }
        }

        /// <summary>
        /// 今の呼び出しの元に戻す単位です（UI のスレッドで実行している間だけある）。
        /// </summary>
        public static McpOperation Operation(ToolCall call)
        {
            return call.Operation ?? throw new InvalidOperationException("The tool is not running on the UI thread.");
        }

        /// <summary>
        /// 譜面を変えたことを知らせます（保存していない変更の印）。
        /// </summary>
        public static void MarkChartChanged()
        {
            WindowUtility.TimeLineForm?.ContentChanged();
        }

        public static void RefreshTimeline()
        {
            WindowUtility.Seekmain?.DrawAndRefresh();
        }

        /// <summary>
        /// プロパティのドックを、選んでいるマークに合わせます。
        /// </summary>
        public static void UpdatePropertyDock()
        {
            if (WindowUtility.Seekmain != null)
            {
                Controls.Seekmain.UpdateInfo();
            }
        }

        public static double Tolerance(double? value)
        {
            return value is double tolerance && tolerance >= 0 ? tolerance : Refs.DefaultTolerance;
        }

        public static GridDivision ToGrid(DisplayLineMode mode)
        {
            return (GridDivision)(int)mode;
        }

        public static DisplayLineMode ToLineMode(GridDivision grid)
        {
            return (DisplayLineMode)(int)grid;
        }

        /// <summary>
        /// 1 小節の拍の数（2 から 5）です。
        /// </summary>
        public static int BeatsPerBar(DisplayBeatType type)
        {
            return (int)type + 2;
        }

        public static DisplayBeatType ToBeatType(int beatsPerBar)
        {
            if (beatsPerBar < 2 || beatsPerBar > 5)
            {
                throw McpToolException.InvalidArgument(string.Format(Text("McpOutOfRange"), "beatsPerBar", 2, 5));
            }
            return (DisplayBeatType)(beatsPerBar - 2);
        }

        public static string ColorText(System.Drawing.Color color)
        {
            return string.Format(CultureInfo.InvariantCulture, "#{0:X2}{1:X2}{2:X2}", color.R, color.G, color.B);
        }

        /// <summary>
        /// 「#RRGGBB」の色を読みます。
        /// </summary>
        public static System.Drawing.Color ParseColor(string text)
        {
            var value = text?.Trim().TrimStart('#') ?? "";
            if (value.Length != 6 || !int.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb))
            {
                throw McpToolException.InvalidArgument(string.Format(Text("McpInvalidColor"), text));
            }
            return System.Drawing.Color.FromArgb((rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF);
        }

        /// <summary>
        /// 時間を秒にします（拍のときは、レイヤーの BPM と BPM のずれで変換する）。
        /// </summary>
        public static double ToSeconds(double value, TimeMode mode, PPDSheet sheet)
        {
            if (mode == TimeMode.Seconds)
            {
                return value;
            }
            CheckBpm(sheet);
            return TimingService.BeatsToSeconds(value, sheet.BPM, sheet.BPMStart);
        }

        /// <summary>
        /// 時間の長さを秒にします（拍のときは、BPM で変換する。ずれは使わない）。
        /// </summary>
        public static double ToSecondsSpan(double value, TimeMode mode, PPDSheet sheet)
        {
            if (mode == TimeMode.Seconds)
            {
                return value;
            }
            CheckBpm(sheet);
            return value * 60 / sheet.BPM;
        }

        /// <summary>
        /// 時間を、レイヤーのグリッドのいちばん近い線に合わせます。
        /// </summary>
        public static float Snap(float time, PPDSheet sheet)
        {
            CheckBpm(sheet);
            return TimingService.SnapToGrid(time, sheet.BPM, sheet.BPMStart, sheet.DisplayMode);
        }

        private static void CheckBpm(PPDSheet sheet)
        {
            if (!(sheet.BPM > 0))
            {
                throw McpToolException.InvalidArgument(string.Format(Text("McpInvalidBpm"), sheet.BPM));
            }
        }

        public static string Text(string key)
        {
            return McpToolException.Text(key);
        }

        /// <summary>
        /// 引数が足りないときのエラーです。
        /// </summary>
        public static McpToolException Required(string name)
        {
            return McpToolException.InvalidArgument(string.Format(Text("McpRequired"), name));
        }

        public static AvailableDifficulty ToAvailable(Difficulty difficulty)
        {
            return (AvailableDifficulty)(1 << (int)difficulty);
        }

        public static Difficulty ToDifficulty(AvailableDifficulty difficulty)
        {
            for (int i = 0; i <= (int)Difficulty.Extreme; i++)
            {
                if (difficulty == (AvailableDifficulty)(1 << i))
                {
                    return (Difficulty)i;
                }
            }
            return Difficulty.Base;
        }

        /// <summary>
        /// 難易度の組み合わせを、並びにします。
        /// </summary>
        public static Difficulty[] Difficulties(AvailableDifficulty difficulties)
        {
            var list = new System.Collections.Generic.List<Difficulty>();
            for (int i = 0; i <= (int)Difficulty.Extreme; i++)
            {
                if (difficulties.HasFlag((AvailableDifficulty)(1 << i)))
                {
                    list.Add((Difficulty)i);
                }
            }
            return [.. list];
        }

        public static AvailableDifficulty Combine(Difficulty[] difficulties)
        {
            var result = AvailableDifficulty.None;
            foreach (var difficulty in difficulties ?? [])
            {
                result |= ToAvailable(difficulty);
            }
            return result;
        }

        public static DockKind ToDockKind(DockName dock)
        {
            return (DockKind)(int)dock;
        }

        public static DockName ToDockName(DockKind kind)
        {
            return (DockName)(int)kind;
        }

        /// <summary>
        /// パスを絶対パスにします。空、相対パス（エディターとクライアントで基準が違う）、ネットワークとデバイスのパスは invalid_argument。
        /// 許可した場所の外で、ツールを実行する前に確かめていないものは access_denied（<see cref="McpFileAccess"/>）。
        /// </summary>
        public static string FullPath(string path, string name)
        {
            var fullPath = McpFileAccess.Normalize(path, name);
            McpFileAccess.Ensure(fullPath);
            return fullPath;
        }

        /// <summary>
        /// ファイルがあることを確かめます。
        /// </summary>
        public static string ExistingFile(string path, string name)
        {
            var fullPath = FullPath(path, name);
            if (!System.IO.File.Exists(fullPath))
            {
                throw McpToolException.NotFound(fullPath, new { path = fullPath });
            }
            return fullPath;
        }
    }
}
