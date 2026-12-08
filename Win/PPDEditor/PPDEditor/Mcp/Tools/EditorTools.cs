using ModelContextProtocol.Server;
using PPDEditor.Automation;
using PPDEditor.ViewModels;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using static PPDEditor.Mcp.Tools.ToolSupport;

namespace PPDEditor.Mcp.Tools
{
    /// <summary>
    /// エディター全体のツールです（editor_*）。
    /// </summary>
    internal static class EditorTools
    {
        const string ProtocolVersionKey = "io.modelcontextprotocol/protocolVersion";
        static readonly TimeSpan FrameTimeout = TimeSpan.FromSeconds(2);
        static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);

        public static void Register(ToolRegistry registry)
        {
            registry.Add<EditorStateArgs, EditorStateResult>("editor_get_state", Toolsets.Core, "Get the editor state", ToolFlags.ReadOnly | ToolFlags.NoProject,
                "Get the editor state in one call: project (path, difficulty, unsaved parts), time, playback, layers, selection, copy buffer, busy, test play, " +
                "running command, view (docks and toolbar) and MCP (protocol version, toolsets). include adds recent projects and project templates. Call this first.",
                (call, args) => GetState(call, args));
            registry.AddAsync<ScreenshotArgs, ScreenshotResult>("editor_screenshot", Toolsets.Core, "Take a screenshot", ToolFlags.ReadOnly | ToolFlags.NoProject,
                "Capture the game screen (target game, 800x450), the whole window, the timeline or a dock as an image. " +
                "Images use much context: prefer game or timeline, a small maxWidth, and jpeg for the window. saveTo also writes the image to a new file.",
                ScreenshotAsync);
            registry.AddAsync<WaitArgs, WaitResult>("editor_wait", Toolsets.Core, "Wait for the editor", ToolFlags.ReadOnly | ToolFlags.NoProject,
                "Wait until a condition holds: command_finished, game_exited (test play closed), playback_stopped, or time_reached (playback reached time). " +
                "Fails with timeout after timeout seconds (default 30, max 300).",
                WaitAsync);
            registry.AddAsync<ExitArgs, ExitResult>("editor_exit", Toolsets.App, "Close the editor", ToolFlags.Destructive | ToolFlags.NoProject,
                "Close the editor. With unsaved changes, ifUnsaved decides (save or discard); without it the user is asked if the client supports it, " +
                "otherwise the call fails with unsaved_changes. A running test play or command is stopped only with killGame or killCommand.",
                ExitAsync);
        }

        #region editor_get_state

        private static EditorStateResult GetState(ToolCall call, EditorStateArgs args)
        {
            var editor = Editor;
            var loaded = editor.IsProjectLoaded;
            var manager = Layers;
            var selectedLayer = manager.SelectedLayer;
            var include = args.Include ?? [];
            var game = editor.MyGame;
            return new EditorStateResult
            {
                Project = new ProjectState
                {
                    Loaded = loaded,
                    Path = loaded ? editor.CurrentProjectFilePath : null,
                    Folder = loaded ? editor.CurrentProjectDir : null,
                    Name = loaded ? editor.CurrentProjectName : null,
                    Difficulty = ToDifficulty(editor.CurrentDifficulty),
                    AvailableDifficulties = Difficulties(editor.AvailableDifficulty),
                    Unsaved = MainWindowViewModel.HasUnsavedChanges,
                    UnsavedParts = MainWindowViewModel.UnsavedParts,
                },
                Time = new TimeState
                {
                    Current = WindowUtility.Seekmain?.Currenttime ?? 0,
                    MovieLength = game != null ? editor.MovieLength : 0,
                    MovieLoaded = game != null && editor.MovieInitialized,
                    MovieFile = game != null && editor.MovieInitialized ? editor.MovieFileName : null,
                },
                Playback = new PlaybackState
                {
                    Playing = game?.Playing ?? false,
                    Recording = game?.Recording ?? false,
                },
                Layers = new LayersState
                {
                    Count = manager.DisplayLayers.Count,
                    Selected = selectedLayer == null ? null : Refs.Summary(selectedLayer),
                },
                Selection = selectedLayer == null ? null : SelectionTools.Get(selectedLayer),
                CopyBuffer = new CopyBufferState { Count = WindowUtility.Seekmain?.CopyBuffer?.Length ?? 0 },
                Busy = GetBusy(call),
                Game = new RunningState { Running = editor.IsProcessRunning },
                Command = new RunningState { Running = editor.IsCommandRunning },
                View = ViewTools.GetView(),
                Mcp = new McpState
                {
                    ProtocolVersion = GetProtocolVersion(call),
                    SdkVersion = SdkVersion,
                    ServerVersion = McpServerFactory.ServerVersion,
                    Toolsets = call.Session.Toolsets.Count == 0 ? Toolsets.All : [.. call.Session.Toolsets],
                    Client = call.Server?.ClientInfo is { } client ? client.Name + " " + client.Version : null,
                },
                RecentProjects = include.Contains(StateInclude.RecentProjects) ? [.. editor.RecentProjects.Select(p => p.Path)] : null,
                Templates = include.Contains(StateInclude.Templates) ? ProjectTools.ListTemplates() : null,
            };
        }

        private static BusyState GetBusy(ToolCall call)
        {
            var reason = call.Services.Dispatcher.State.GetBusyReason();
            return new BusyState { Value = reason != null, Reason = reason };
        }

        private static string GetProtocolVersion(ToolCall call)
        {
            var meta = call.Params?.Meta;
            if (meta != null && meta.TryGetPropertyValue(ProtocolVersionKey, out var node) && node is System.Text.Json.Nodes.JsonValue value
                && value.TryGetValue(out string version))
            {
                return version;
            }
            return call.Server?.NegotiatedProtocolVersion;
        }

        private static string SdkVersion
        {
            get
            {
                var assembly = typeof(McpServer).Assembly;
                var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                    ?? assembly.GetName().Version?.ToString() ?? "";
                var plus = version.IndexOf('+');
                return plus >= 0 ? version[..plus] : version;
            }
        }

        #endregion

        #region editor_screenshot

        private static async Task<ScreenshotResult> ScreenshotAsync(ToolCall call, ScreenshotArgs args)
        {
            var dispatcher = call.Services.Dispatcher;
            var maxWidth = Math.Clamp(args.MaxWidth ?? (args.Target == ScreenshotTarget.Game ? 800 : 1280), 64, 4096);
            args.CheckSaveTo();
            var saveTo = args.SaveTo == null ? null : FullPath(args.SaveTo, "saveTo");
            if (saveTo != null && File.Exists(saveTo))
            {
                throw McpToolException.InvalidArgument(string.Format(Text("McpFileExists"), saveTo), new { path = saveTo });
            }
            if (args.Target == ScreenshotTarget.Dock && args.Dock == null)
            {
                throw Required("dock");
            }
            Bitmap captured;
            if (args.Target == ScreenshotTarget.Game)
            {
                var frame = await dispatcher.RunAsync(call.Tool.Name, false, RequestFrame, call.CancellationToken).ConfigureAwait(false);
                var finished = await Task.WhenAny(frame, Task.Delay(FrameTimeout, call.CancellationToken)).ConfigureAwait(false);
                if (finished != frame)
                {
                    call.CancellationToken.ThrowIfCancellationRequested();
                    throw EditorDispatcher.NotRendering();
                }
                captured = await frame.ConfigureAwait(false);
            }
            else
            {
                captured = await dispatcher.RunAsync(call.Tool.Name, false, () => CaptureWindow(args), call.CancellationToken).ConfigureAwait(false);
            }
            var time = await dispatcher.ReadAsync(() => WindowUtility.Seekmain?.Currenttime ?? 0).ConfigureAwait(false);
            using (captured)
            {
                using var scaled = Scale(captured, maxWidth);
                var jpeg = args.Format == ImageFileFormat.Jpeg;
                var bytes = Encode(scaled, jpeg);
                if (saveTo != null)
                {
                    try
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(saveTo));
                        // 撮る間にできたファイルも上書きしない
                        using var file = new FileStream(saveTo, FileMode.CreateNew, FileAccess.Write);
                        await file.WriteAsync(bytes, call.CancellationToken).ConfigureAwait(false);
                    }
                    catch (IOException) when (File.Exists(saveTo))
                    {
                        throw McpToolException.InvalidArgument(string.Format(Text("McpFileExists"), saveTo), new { path = saveTo });
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        throw new McpToolException(ErrorCodes.IoError, e.Message, new { path = saveTo });
                    }
                }
                return new ScreenshotResult
                {
                    Target = args.Target,
                    Dock = args.Target == ScreenshotTarget.Dock ? args.Dock : null,
                    Width = scaled.Width,
                    Height = scaled.Height,
                    Format = jpeg ? ImageFileFormat.Jpeg : ImageFileFormat.Png,
                    Time = time,
                    SavedTo = saveTo,
                    ImageData = bytes,
                    ImageMimeType = jpeg ? "image/jpeg" : "image/png",
                };
            }
        }

        /// <summary>
        /// 次のフレームを描いたときに、バックバッファーを写します（UI のスレッド）。
        /// </summary>
        private static Task<Bitmap> RequestFrame()
        {
            var game = Editor.MyGame ?? throw EditorDispatcher.NotRendering();
            var completion = new TaskCompletionSource<Bitmap>(TaskCreationOptions.RunContinuationsAsynchronously);
            game.OnNextFrameDrawn(device =>
            {
                try
                {
                    var bitmap = new Bitmap(device.Width, device.Height, PixelFormat.Format32bppRgb);
                    var data = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
                    try
                    {
                        device.CopyBackBuffer(data.Scan0, data.Stride);
                    }
                    finally
                    {
                        bitmap.UnlockBits(data);
                    }
                    if (!completion.TrySetResult(bitmap))
                    {
                        bitmap.Dispose();
                    }
                }
                catch (Exception e)
                {
                    completion.TrySetException(e);
                }
            });
            return completion.Task;
        }

        /// <summary>
        /// ウィンドウを PrintWindow で写し、要素のところを切り抜きます（UI のスレッド）。DirectX の部分も写る。
        /// </summary>
        private static Bitmap CaptureWindow(ScreenshotArgs args)
        {
            var main = WindowUtility.MainForm ?? throw EditorDispatcher.NotRendering();
            FrameworkElement element = args.Target switch
            {
                ScreenshotTarget.Timeline => main.GetDockContent(DockKind.TimeLine),
                ScreenshotTarget.Dock => main.GetDockContent(ToDockKind(args.Dock.Value)),
                _ => main.Content as FrameworkElement,
            };
            if (element == null || !element.IsVisible || element.ActualWidth < 1 || element.ActualHeight < 1)
            {
                throw new McpToolException(ErrorCodes.NotRendering, Text("McpDockHidden"), new { target = args.Target, dock = args.Dock });
            }
            var window = Window.GetWindow(element) ?? main;
            var handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero || NativeMethods.IsIconic(handle) || !NativeMethods.IsWindowVisible(handle)
                || !NativeMethods.GetWindowRect(handle, out var rect))
            {
                throw EditorDispatcher.NotRendering();
            }
            var width = rect.Right - rect.Left;
            var height = rect.Bottom - rect.Top;
            if (width <= 0 || height <= 0)
            {
                throw EditorDispatcher.NotRendering();
            }
            using var full = new Bitmap(width, height, PixelFormat.Format32bppRgb);
            using (var graphics = Graphics.FromImage(full))
            {
                var hdc = graphics.GetHdc();
                try
                {
                    if (!NativeMethods.PrintWindow(handle, hdc, NativeMethods.PW_RENDERFULLCONTENT))
                    {
                        throw EditorDispatcher.NotRendering();
                    }
                }
                finally
                {
                    graphics.ReleaseHdc(hdc);
                }
            }
            // 画面の拡大（150% など）があるので、物理ピクセルで切り抜く
            var source = PresentationSource.FromVisual(element) ?? throw EditorDispatcher.NotRendering();
            var transform = source.CompositionTarget.TransformToDevice;
            var topLeft = element.PointToScreen(new System.Windows.Point(0, 0));
            var crop = Rectangle.Intersect(
                new Rectangle((int)Math.Round(topLeft.X) - rect.Left, (int)Math.Round(topLeft.Y) - rect.Top,
                    (int)Math.Round(element.ActualWidth * transform.M11), (int)Math.Round(element.ActualHeight * transform.M22)),
                new Rectangle(0, 0, width, height));
            if (crop.Width <= 0 || crop.Height <= 0)
            {
                throw EditorDispatcher.NotRendering();
            }
            return full.Clone(crop, PixelFormat.Format32bppRgb);
        }

        private static Bitmap Scale(Bitmap bitmap, int maxWidth)
        {
            if (bitmap.Width <= maxWidth)
            {
                return new Bitmap(bitmap);
            }
            var height = Math.Max(1, (int)Math.Round(bitmap.Height * (double)maxWidth / bitmap.Width));
            var scaled = new Bitmap(maxWidth, height, PixelFormat.Format32bppRgb);
            using var graphics = Graphics.FromImage(scaled);
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            graphics.DrawImage(bitmap, new Rectangle(0, 0, maxWidth, height));
            return scaled;
        }

        private static byte[] Encode(Bitmap bitmap, bool jpeg)
        {
            using var stream = new MemoryStream();
            if (jpeg)
            {
                var encoder = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
                using var parameters = new EncoderParameters(1);
                parameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 85L);
                bitmap.Save(stream, encoder, parameters);
            }
            else
            {
                bitmap.Save(stream, ImageFormat.Png);
            }
            return stream.ToArray();
        }

        #endregion

        #region editor_wait

        private static async Task<WaitResult> WaitAsync(ToolCall call, WaitArgs args)
        {
            if (args.Until == WaitCondition.TimeReached && args.Time == null)
            {
                throw Required("time");
            }
            var timeout = TimeSpan.FromSeconds(Math.Clamp(args.Timeout ?? 30, 0, 300));
            var dispatcher = call.Services.Dispatcher;
            var started = DateTime.UtcNow;
            while (true)
            {
                var (met, time) = await dispatcher.ReadAsync(() => Check(args)).ConfigureAwait(false);
                var waited = DateTime.UtcNow - started;
                if (met)
                {
                    return new WaitResult { Until = args.Until, WaitedSeconds = Math.Round(waited.TotalSeconds, 2), Time = time };
                }
                if (waited >= timeout)
                {
                    throw new McpToolException(ErrorCodes.Timeout, string.Format(Text("McpWaitTimeout"), timeout.TotalSeconds),
                        new { until = args.Until, time });
                }
                try
                {
                    await Task.Delay(PollInterval, call.CancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw EditorDispatcher.Canceled();
                }
            }
        }

        private static (bool Met, double Time) Check(WaitArgs args)
        {
            var editor = Editor;
            var game = editor?.MyGame;
            var time = game != null && editor.MovieInitialized ? editor.MoviePosition : WindowUtility.Seekmain?.Currenttime ?? 0;
            var met = args.Until switch
            {
                WaitCondition.CommandFinished => editor == null || !editor.IsCommandRunning,
                WaitCondition.GameExited => editor == null || !editor.IsProcessRunning,
                WaitCondition.PlaybackStopped => game == null || !game.Playing && !game.Recording,
                _ => time >= args.Time.Value,
            };
            return (met, time);
        }

        #endregion

        #region editor_exit

        private static async Task<ExitResult> ExitAsync(ToolCall call, ExitArgs args)
        {
            var services = call.Services;
            // コマンドの実行中でも終われるように、ビジーの判定は自分でする
            var result = await services.Dispatcher.RunAsync(call.Tool.Name, false, () =>
            {
                if (services.Dispatcher.State.HasModalWindow())
                {
                    throw McpToolException.Busy(BusyReasons.ModalDialog);
                }
                var editor = Editor ?? throw McpToolException.Busy(BusyReasons.Starting);
                if (editor.IsCommandRunning && args.KillCommand != true)
                {
                    throw McpToolException.Busy(BusyReasons.CommandRunning);
                }
                if (editor.IsProcessRunning && args.KillGame != true)
                {
                    throw McpToolException.Busy(BusyReasons.GameRunning);
                }
                var answer = UnsavedGuard.Resolve(call, args.IfUnsaved, args);
                using var scope = new InteractionScope { OnConfirm = (text, caption) => true };
                var killedCommand = editor.IsCommandRunning && editor.StopRunningCommand();
                var killedGame = editor.IsProcessRunning && editor.StopGame();
                var saved = false;
                if (answer == SaveAnswer.Save)
                {
                    if (!editor.OverwriteProjectQuietly())
                    {
                        throw McpToolException.InvalidArgument(Text("McpSaveNeedsPath"));
                    }
                    saved = true;
                }
                // 結果を返してから閉じる
                var timer = new DispatcherTimer(DispatcherPriority.Background, services.Dispatcher.Dispatcher) { Interval = TimeSpan.FromMilliseconds(500) };
                timer.Tick += (sender, e) =>
                {
                    timer.Stop();
                    editor.CloseWithoutAsking();
                };
                timer.Start();
                return new ExitResult
                {
                    Closing = true,
                    Saved = saved,
                    Discarded = answer == SaveAnswer.Discard,
                    KilledGame = killedGame,
                    KilledCommand = killedCommand,
                };
            }, call.CancellationToken).ConfigureAwait(false);
            return result;
        }

        #endregion
    }

    internal enum StateInclude
    {
        [JsonStringEnumMemberName("recent_projects")]
        RecentProjects,
        [JsonStringEnumMemberName("templates")]
        Templates,
    }

    internal sealed class EditorStateArgs
    {
        [Description("Extra lists to include: recent_projects, templates (project templates for project_new).")]
        public StateInclude[] Include { get; set; }
    }

    internal sealed class ProjectState
    {
        public bool Loaded { get; init; }

        [Description("Project file (.ppdproj).")]
        public string Path { get; init; }

        [Description("Project folder with the chart files.")]
        public string Folder { get; init; }

        public string Name { get; init; }

        [Description("Difficulty being edited.")]
        public Difficulty Difficulty { get; init; }

        [Description("Difficulties the project has.")]
        public Difficulty[] AvailableDifficulties { get; init; }

        [Description("True if something is not saved.")]
        public bool Unsaved { get; init; }

        [Description("Unsaved parts: marks, sounds, ini, lyrics, resources, scripts, events.")]
        public string[] UnsavedParts { get; init; }
    }

    internal sealed class TimeState
    {
        [Description("Current time of the timeline in seconds.")]
        public double Current { get; init; }

        [Description("Length of the movie in seconds.")]
        public double MovieLength { get; init; }

        public bool MovieLoaded { get; init; }

        public string MovieFile { get; init; }
    }

    internal sealed class PlaybackState
    {
        public bool Playing { get; init; }

        [Description("Recording key presses as marks.")]
        public bool Recording { get; init; }
    }

    internal sealed class LayersState
    {
        public int Count { get; init; }

        public LayerSummary Selected { get; init; }
    }

    internal sealed class CopyBufferState
    {
        [Description("Marks in the copy buffer (marks_clipboard).")]
        public int Count { get; init; }
    }

    internal sealed class BusyState
    {
        [Description("True if editing tools would fail with editor_busy now.")]
        public bool Value { get; init; }

        [Description("modal_dialog, command_running, dragging or starting.")]
        public string Reason { get; init; }
    }

    internal sealed class RunningState
    {
        public bool Running { get; init; }
    }

    internal sealed class McpState
    {
        [Description("MCP protocol version of this request.")]
        public string ProtocolVersion { get; init; }

        [Description("Version of the MCP C# SDK.")]
        public string SdkVersion { get; init; }

        [Description("Version of PPDEditor.")]
        public string ServerVersion { get; init; }

        [Description("Toolsets this connection exposes.")]
        public string[] Toolsets { get; init; }

        public string Client { get; init; }
    }

    internal sealed class EditorStateResult
    {
        public ProjectState Project { get; init; }

        public TimeState Time { get; init; }

        public PlaybackState Playback { get; init; }

        public LayersState Layers { get; init; }

        [Description("Selection on the selected layer.")]
        public SelectionInfo Selection { get; init; }

        public CopyBufferState CopyBuffer { get; init; }

        public BusyState Busy { get; init; }

        [Description("Test play (PPD.exe started by game_start).")]
        public RunningState Game { get; init; }

        [Description("Command (FlowScript) run by commands_run or the Commands menu.")]
        public RunningState Command { get; init; }

        public ViewInfo View { get; init; }

        public McpState Mcp { get; init; }

        [Description("Recent project files (include recent_projects).")]
        public string[] RecentProjects { get; init; }

        [Description("Project templates (include templates).")]
        public TemplateDto[] Templates { get; init; }
    }

    internal enum ScreenshotTarget
    {
        [JsonStringEnumMemberName("game")]
        Game,
        [JsonStringEnumMemberName("window")]
        Window,
        [JsonStringEnumMemberName("timeline")]
        Timeline,
        [JsonStringEnumMemberName("dock")]
        Dock,
    }

    internal enum ImageFileFormat
    {
        [JsonStringEnumMemberName("png")]
        Png,
        [JsonStringEnumMemberName("jpeg")]
        Jpeg,
    }

    internal sealed class ScreenshotArgs : IMcpPathArgs
    {
        public IEnumerable<McpPathRequest> GetPaths()
        {
            CheckSaveTo();
            yield return new("saveTo", SaveTo, McpPathKind.WriteFile);
        }

        /// <summary>
        /// saveTo の拡張子が形式に合うことを確かめます（読み取りだけのツールなので、画像のほかのファイルを書かせない）。
        /// </summary>
        public void CheckSaveTo()
        {
            if (string.IsNullOrWhiteSpace(SaveTo))
            {
                return;
            }
            string[] extensions = Format == ImageFileFormat.Jpeg ? [".jpg", ".jpeg"] : [".png"];
            var trimmed = SaveTo.TrimEnd('.', ' ');
            if (!extensions.Any(e => trimmed.EndsWith(e, StringComparison.OrdinalIgnoreCase)))
            {
                throw McpToolException.InvalidArgument(string.Format(McpToolException.Text("McpExtensionRequired"), string.Join(", ", extensions), SaveTo), new { saveTo = SaveTo });
            }
        }

        [Description("What to capture (default game).")]
        public ScreenshotTarget Target { get; set; }

        [Description("target dock: which dock.")]
        public DockName? Dock { get; set; }

        [Description("Scale down to this width in pixels (default 800 for game, 1280 otherwise).")]
        public int? MaxWidth { get; set; }

        [Description("png (default) or jpeg.")]
        public ImageFileFormat Format { get; set; }

        [Description("Also write the image to this new file (absolute path; .png, or .jpg for jpeg). An existing file is not replaced.")]
        public string SaveTo { get; set; }
    }

    internal sealed class ScreenshotResult : IImageResult
    {
        public ScreenshotTarget Target { get; init; }

        public DockName? Dock { get; init; }

        public int Width { get; init; }

        public int Height { get; init; }

        public ImageFileFormat Format { get; init; }

        [Description("Timeline time in seconds when captured.")]
        public double Time { get; init; }

        public string SavedTo { get; init; }

        [JsonIgnore]
        public byte[] ImageData { get; init; }

        [JsonIgnore]
        public string ImageMimeType { get; init; }
    }

    internal enum WaitCondition
    {
        [JsonStringEnumMemberName("command_finished")]
        CommandFinished,
        [JsonStringEnumMemberName("game_exited")]
        GameExited,
        [JsonStringEnumMemberName("playback_stopped")]
        PlaybackStopped,
        [JsonStringEnumMemberName("time_reached")]
        TimeReached,
    }

    internal sealed class WaitArgs
    {
        [JsonRequired]
        public WaitCondition Until { get; set; }

        [Description("until time_reached: time in seconds.")]
        public double? Time { get; set; }

        [Description("Seconds to wait (default 30, max 300).")]
        public double? Timeout { get; set; }
    }

    internal sealed class WaitResult
    {
        public WaitCondition Until { get; init; }

        public double WaitedSeconds { get; init; }

        [Description("Playback time in seconds.")]
        public double Time { get; init; }
    }

    internal sealed class ExitArgs
    {
        [Description("With unsaved changes: save, discard or error. Omit to ask the user (if the client supports it).")]
        public UnsavedMode? IfUnsaved { get; set; }

        [Description("Close the running test play (PPD.exe).")]
        public bool? KillGame { get; set; }

        [Description("Stop the running command.")]
        public bool? KillCommand { get; set; }
    }

    internal sealed class ExitResult
    {
        [Description("The editor closes right after this result.")]
        public bool Closing { get; init; }

        public bool Saved { get; init; }

        public bool Discarded { get; init; }

        public bool KilledGame { get; init; }

        public bool KilledCommand { get; init; }
    }
}
