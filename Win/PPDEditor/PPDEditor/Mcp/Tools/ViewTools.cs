using PPDEditor.ViewModels;
using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using static PPDEditor.Mcp.Tools.ToolSupport;

namespace PPDEditor.Mcp.Tools
{
    /// <summary>
    /// 表示のツールです（view_set）。ドック、ツールバー、グリッド、タイムラインの行を変えます。
    /// </summary>
    internal static partial class ViewTools
    {
        public static void Register(ToolRegistry registry)
        {
            registry.Add<ViewSetArgs, ViewInfo>("view_set", Toolsets.App, "Change the view", ToolFlags.Idempotent | ToolFlags.NoProject,
                "Change the view: show or hide docks, fix docks, hide the menu, load a view layout, change the language, " +
                "toolbar options (speed scale, BPM-fixed input, draw toggle, mark focus and its farness, hold extent), the game-screen grid, " +
                "and the timeline rows (order and hidden types, used when limited). Omitted values stay. Returns the whole view state.",
                (call, args) => Set(args));
        }

        /// <summary>
        /// 表示の状態です（editor_get_state でも返す）。
        /// </summary>
        public static ViewInfo GetView()
        {
            var editor = Editor;
            var main = WindowUtility.MainForm;
            var grid = editor.Grid;
            var rows = WindowUtility.TimeLineForm?.RowManager;
            return new ViewInfo
            {
                Docks = main == null ? [] : [.. Enum.GetValues<DockName>().Where(d => main.IsDockShown(ToDockKind(d)))],
                DocksFixed = editor.FixDockPanel,
                MenuHidden = editor.IsMenuHidden,
                Language = PPDStaticSetting.langFileISO,
                Languages = [.. editor.Languages.Select(l => LanguageCode(l.Path)).Where(c => c != null)],
                Layouts = [.. editor.ViewLayouts.Select(l => Path.GetFileNameWithoutExtension(l.Path))],
                SpeedScale = editor.SpeedScaleAsFloat,
                BpmFixed = editor.Bpmfixed,
                DrawToggle = editor.DrawToggle,
                MarkFocus = editor.MarkFocus,
                Farness = Math.Round(editor.Farness, 3),
                ShowHoldExtent = editor.ShowHoldExtent,
                Grid = new GridInfo
                {
                    Shown = editor.DisplayGrid,
                    Size = (GridSizeName)(int)editor.GridSize,
                    Width = grid.Width,
                    Height = grid.Height,
                    OffsetX = grid.OffsetX,
                    OffsetY = grid.OffsetY,
                    Color = ColorText(grid.GridColor),
                },
                TimelineRows = rows == null ? null : new TimelineRowsInfo
                {
                    Limited = rows.IsLimited,
                    Order = [.. rows.RowOrders.Select(r => (MarkType)r)],
                    Hidden = [.. Enumerable.Range(0, 10).Where(t => !rows.RowVisibilities[t]).Select(t => (MarkType)t)],
                },
            };
        }

        private static string LanguageCode(string path)
        {
            var match = LanguageFileRegex().Match(Path.GetFileName(path ?? ""));
            return match.Success ? match.Groups["ISO"].Value : null;
        }

        private static ViewInfo Set(ViewSetArgs args)
        {
            var editor = Editor;
            var main = WindowUtility.MainForm;
            // 先に値を確かめる（途中で失敗して一部だけ変わらないように）
            var language = args.Language == null ? null
                : editor.Languages.FirstOrDefault(l => string.Equals(LanguageCode(l.Path), args.Language, StringComparison.OrdinalIgnoreCase))
                    ?? throw McpToolException.NotFound(args.Language, new { languages = editor.Languages.Select(l => LanguageCode(l.Path)).ToArray() });
            var layout = args.Layout == null ? null
                : editor.ViewLayouts.FirstOrDefault(l => string.Equals(Path.GetFileNameWithoutExtension(l.Path), args.Layout, StringComparison.OrdinalIgnoreCase))
                    ?? throw McpToolException.NotFound(args.Layout, new { layouts = editor.ViewLayouts.Select(l => Path.GetFileNameWithoutExtension(l.Path)).ToArray() });
            int? speedIndex = null;
            if (args.SpeedScale is double scale)
            {
                var index = (int)Math.Round((scale - 0.5) / 0.25);
                if (index < 0 || index > 6 || Math.Abs(0.5 + index * 0.25 - scale) > 0.001)
                {
                    throw McpToolException.InvalidArgument(string.Format(Text("McpOutOfRange"), "speedScale (step 0.25)", 0.5, 2));
                }
                speedIndex = index;
            }
            if (args.Farness is double farness && (farness < 0 || farness > 1))
            {
                throw McpToolException.InvalidArgument(string.Format(Text("McpOutOfRange"), "farness", 0, 1));
            }
            var gridColor = args.Grid?.Color == null ? (System.Drawing.Color?)null : ParseColor(args.Grid.Color);
            if (args.Grid != null && (args.Grid.Width is <= 0 || args.Grid.Height is <= 0))
            {
                throw McpToolException.InvalidArgument(string.Format(Text("McpOutOfRange"), "grid width/height", 1, 800));
            }
            int[] order = null;
            if (args.TimelineRows?.Order != null)
            {
                order = [.. args.TimelineRows.Order.Select(t => (int)t)];
                if (order.Length != 10 || order.Distinct().Count() != 10)
                {
                    throw McpToolException.InvalidArgument(Text("McpRowOrder"));
                }
            }

            if (main != null)
            {
                foreach (var dock in args.ShowDocks ?? [])
                {
                    SetDockShown(editor, main, dock, true);
                }
                foreach (var dock in args.HideDocks ?? [])
                {
                    SetDockShown(editor, main, dock, false);
                }
            }
            if (args.DocksFixed is bool fixedDocks)
            {
                editor.FixDockPanel = fixedDocks;
            }
            if (args.MenuHidden is bool menuHidden)
            {
                editor.IsMenuHidden = menuHidden;
            }
            if (layout != null)
            {
                editor.LoadViewLayoutCommand.Execute(layout);
            }
            if (language != null)
            {
                editor.SelectLanguageCommand.Execute(language);
            }
            if (speedIndex != null)
            {
                editor.SpeedScale = speedIndex.Value;
            }
            if (args.BpmFixed is bool bpmFixed)
            {
                editor.Bpmfixed = bpmFixed;
            }
            if (args.DrawToggle is bool drawToggle)
            {
                editor.DrawToggle = drawToggle;
            }
            if (args.MarkFocus is bool markFocus)
            {
                editor.MarkFocus = markFocus;
            }
            if (args.Farness is double newFarness)
            {
                editor.Farness = (float)newFarness;
            }
            if (args.ShowHoldExtent is bool holdExtent)
            {
                editor.ShowHoldExtent = holdExtent;
            }
            if (args.Grid != null)
            {
                SetGrid(editor, args.Grid, gridColor);
            }
            if (args.TimelineRows != null)
            {
                var rows = WindowUtility.TimeLineForm.RowManager;
                if (order != null)
                {
                    rows.RowOrders = order;
                }
                if (args.TimelineRows.Hidden != null)
                {
                    var visible = new bool[10];
                    for (int i = 0; i < visible.Length; i++)
                    {
                        visible[i] = !args.TimelineRows.Hidden.Contains((MarkType)i);
                    }
                    if (!visible.Any(v => v))
                    {
                        throw McpToolException.InvalidArgument(Text("McpRowOrder"));
                    }
                    rows.RowVisibilities = visible;
                }
                if (args.TimelineRows.Limited is bool limited)
                {
                    editor.IsTimeLineRowLimited = limited;
                }
                WindowUtility.TimeLineForm.InvalidateAll();
            }
            RefreshTimeline();
            return GetView();
        }

        private static void SetDockShown(MainWindowViewModel editor, Forms.EditorForm main, DockName dock, bool shown)
        {
            var kind = ToDockKind(dock);
            if (main.IsDockShown(kind) != shown)
            {
                editor.ToggleDockCommand.Execute(editor.Docks.First(d => d.Kind == kind));
            }
        }

        private static void SetGrid(MainWindowViewModel editor, GridArgs args, System.Drawing.Color? color)
        {
            var custom = args.Width != null || args.Height != null || args.OffsetX != null || args.OffsetY != null || color != null;
            if (args.Size is GridSizeName size && size != GridSizeName.Custom && size != GridSizeName.None)
            {
                editor.SetGridSizeCommand.Execute((GridSizeChoice)(int)size);
            }
            if (custom || args.Size == GridSizeName.Custom)
            {
                var grid = editor.Grid;
                grid.Width = args.Width ?? grid.Width;
                grid.Height = args.Height ?? grid.Height;
                grid.OffsetX = args.OffsetX ?? grid.OffsetX;
                grid.OffsetY = args.OffsetY ?? grid.OffsetY;
                grid.GridColor = color ?? grid.GridColor;
                editor.GridSize = GridSizeChoice.Custom;
                editor.DisplayGrid = true;
            }
            if (args.Shown is bool shown)
            {
                editor.DisplayGrid = shown;
            }
        }

        [GeneratedRegex("^lang_\\w+_(?<ISO>\\w+)\\.ini$", RegexOptions.IgnoreCase)]
        private static partial Regex LanguageFileRegex();
    }

    internal enum GridSizeName
    {
        [JsonStringEnumMemberName("none")]
        None,
        [JsonStringEnumMemberName("px10")]
        Px10,
        [JsonStringEnumMemberName("px20")]
        Px20,
        [JsonStringEnumMemberName("px50")]
        Px50,
        [JsonStringEnumMemberName("custom")]
        Custom,
    }

    internal sealed class GridInfo
    {
        [Description("Grid shown on the game screen.")]
        public bool Shown { get; init; }

        public GridSizeName Size { get; init; }

        public int Width { get; init; }

        public int Height { get; init; }

        public int OffsetX { get; init; }

        public int OffsetY { get; init; }

        [Description("#RRGGBB.")]
        public string Color { get; init; }
    }

    internal sealed class TimelineRowsInfo
    {
        [Description("True if the timeline uses order and hidden (toolbar: limit rows).")]
        public bool Limited { get; init; }

        [Description("Row order, top first.")]
        public MarkType[] Order { get; init; }

        public MarkType[] Hidden { get; init; }
    }

    internal sealed class ViewInfo
    {
        [Description("Docks that are shown.")]
        public DockName[] Docks { get; init; }

        public bool DocksFixed { get; init; }

        public bool MenuHidden { get; init; }

        [Description("Language code (e.g. jp, en).")]
        public string Language { get; init; }

        public string[] Languages { get; init; }

        [Description("View layouts for view_set layout.")]
        public string[] Layouts { get; init; }

        [Description("Scroll speed scale of the game screen (0.5-2).")]
        public double SpeedScale { get; init; }

        [Description("Toolbar: snap recorded key presses to the BPM grid.")]
        public bool BpmFixed { get; init; }

        [Description("Toolbar: edit the selected mark on the game screen.")]
        public bool DrawToggle { get; init; }

        [Description("Toolbar: keep the selected mark in view while editing.")]
        public bool MarkFocus { get; init; }

        [Description("Mark focus position (0-1).")]
        public double Farness { get; init; }

        public bool ShowHoldExtent { get; init; }

        public GridInfo Grid { get; init; }

        public TimelineRowsInfo TimelineRows { get; init; }
    }

    internal sealed class GridArgs
    {
        public bool? Shown { get; set; }

        [Description("px10, px20, px50 or custom (with width, height, offsets, color).")]
        public GridSizeName? Size { get; set; }

        public int? Width { get; set; }

        public int? Height { get; set; }

        public int? OffsetX { get; set; }

        public int? OffsetY { get; set; }

        [Description("#RRGGBB.")]
        public string Color { get; set; }
    }

    internal sealed class TimelineRowsArgs
    {
        [Description("Use order and hidden in the timeline.")]
        public bool? Limited { get; set; }

        [Description("All 10 types, top row first.")]
        public MarkType[] Order { get; set; }

        [Description("Types to hide (at least one type stays).")]
        public MarkType[] Hidden { get; set; }
    }

    internal sealed class ViewSetArgs
    {
        public DockName[] ShowDocks { get; set; }

        public DockName[] HideDocks { get; set; }

        [Description("Fix docks so they cannot be moved.")]
        public bool? DocksFixed { get; set; }

        public bool? MenuHidden { get; set; }

        [Description("View layout name (ViewInfo layouts).")]
        public string Layout { get; set; }

        [Description("Language code (ViewInfo languages).")]
        public string Language { get; set; }

        [Description("0.5, 0.75, 1, 1.25, 1.5, 1.75 or 2.")]
        public double? SpeedScale { get; set; }

        public bool? BpmFixed { get; set; }

        public bool? DrawToggle { get; set; }

        public bool? MarkFocus { get; set; }

        [Description("0-1.")]
        public double? Farness { get; set; }

        public bool? ShowHoldExtent { get; set; }

        public GridArgs Grid { get; set; }

        public TimelineRowsArgs TimelineRows { get; set; }
    }
}
