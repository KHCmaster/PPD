using PPDEditor.Models;
using PPDEditor.ViewModels;
using PPDEditor.ViewModels.Dialogs;
using PPDEditorCommon.Dialog.Model;
using PPDEditorCommon.Dialog.ViewModel;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json.Serialization;
using static PPDEditor.Mcp.Tools.ToolSupport;

namespace PPDEditor.Mcp.Tools
{
    /// <summary>
    /// プロジェクトとファイルのツールです（project_*、files_*）。
    /// </summary>
    /// <remarks>
    /// メニューと同じ処理（MainWindowViewModel のコマンド）を実行し、ダイアログとファイルの選択には InteractionScope で答える。
    /// </remarks>
    internal static class ProjectTools
    {
        const string ProjectTemplatesPath = "ProjectTemplates";

        public static void Register(ToolRegistry registry)
        {
            registry.Add<NoArgs, ProjectInfoResult>("project_get_info", Toolsets.Core, "Get project information", ToolFlags.ReadOnly,
                "Get the project: files, difficulties, movie (size, length, trimming), song information (data.ini), layers, counts of resources and scripts, " +
                "the chart style (noteType of the first event) and the mark types the timeline shows (timelineTypes; the template hides the others, e.g. arrows in AC charts).",
                (call, args) => GetInfo());
            registry.Add<ProjectNewArgs, ProjectResult>("project_new", Toolsets.Project, "Create a project", ToolFlags.NoProject,
                "Create a new project like File > New: folder/name.ppdproj and the folder name, from a template (editor_get_state include templates) " +
                "and a movie file. The new project is opened.",
                (call, args) => New(call, args));
            registry.Add<ProjectOpenArgs, ProjectResult>("project_open", Toolsets.Core, "Open a project", ToolFlags.Destructive | ToolFlags.NoProject,
                "Open a project file (.ppdproj). A project of an old version is converted only with convertOldVersion (a backup is made, as in the UI).",
                (call, args) => Open(call, args));
            registry.Add<ProjectSaveArgs, ProjectResult>("project_save", Toolsets.Core, "Save the project", ToolFlags.Destructive | ToolFlags.NoProject,
                "Save the project (overwrite). path saves the current chart as a new project there; this is only possible when no project is open " +
                "(e.g. after files_open of a chart without a project). Only save when the user asks.",
                (call, args) => Save(args));
            registry.Add<ProjectDifficultyArgs, ProjectResult>("project_set_difficulty", Toolsets.Core, "Change the difficulty", ToolFlags.None,
                "Switch the difficulty being edited. Each difficulty has its own layers, events, sounds and scripts. A difficulty the project does not have yet starts empty " +
                "and is created when saved.",
                (call, args) => SetDifficulty(call, args));
            registry.Add<ProjectCopyDifficultyArgs, ProjectResult>("project_copy_difficulty", Toolsets.Project, "Copy the difficulty", ToolFlags.Destructive,
                "Save the current difficulty as another difficulty of the project (its chart, events, sounds and scripts). " +
                "An existing difficulty is overwritten only with overwrite.",
                (call, args) => CopyDifficulty(call, args));
            registry.Add<ProjectMergeArgs, ProjectMergeResult>("project_merge", Toolsets.Project, "Merge projects", ToolFlags.Destructive | ToolFlags.NoProject,
                "Create a project from difficulties of other projects (File > Merge). Each source puts one difficulty of a project into one difficulty of the new project. " +
                "Song information, lyrics, sounds, resources and the movie come from the source of baseInfo. Old source projects are converted in place (with a backup).",
                (call, args) => Merge(args));
            registry.Add<ProjectCheckArgs, ProjectCheckResult>("project_check", Toolsets.Project, "Check before publishing", ToolFlags.ReadOnly,
                "Run the publish checks on the saved chart files: identical charts across difficulties and marks of one type closer than 1/60 s. Save first to check the latest changes.",
                (call, args) => Check(args));
            registry.Add<ProjectPublishArgs, ProjectPublishResult>("project_publish", Toolsets.Project, "Publish the project", ToolFlags.Destructive,
                "Publish the chart as a folder the game can play (File > Publish). The project is saved first (ifUnsaved). " +
                "Fails if project_check finds problems, unless force. An existing output folder is replaced only with overwrite.",
                (call, args) => Publish(call, args));
            registry.Add<ProjectPublishModArgs, ProjectPublishResult>("project_publish_mod", Toolsets.Project, "Publish a MOD", ToolFlags.Destructive,
                "Publish the enabled scripts and resources of the project as a MOD file (.mod). Needs at least one enabled script.",
                (call, args) => PublishMod(call, args));
            registry.Add<FilesOpenArgs, FilesResult>("files_open", Toolsets.Project, "Read a file", ToolFlags.Destructive | ToolFlags.NoProject,
                "Read one file like File > Open: ppd (adds its marks to the selected layer), movie, lyrics (kasi.txt), evd (replaces the events), ini (data.ini). " +
                "These changes have no undo.",
                (call, args) => OpenFile(call, args));
            registry.Add<FilesSaveArgs, FilesResult>("files_save", Toolsets.Project, "Write a file", ToolFlags.Destructive | ToolFlags.NoProject,
                "Write one file like File > Save: ppd (the chart of all visible layers), lyrics (kasi.txt), soundset, scd (sound changes), evd (events), ini (data.ini). " +
                "An existing file is replaced only with overwrite.",
                (call, args) => SaveFile(call, args));
        }

        #region project_get_info

        private static ProjectInfoResult GetInfo()
        {
            var editor = Editor;
            var ini = WindowUtility.IniFileWriter.ViewModel;
            var trimming = editor.MovieTrimmingData;
            return new ProjectInfoResult
            {
                Path = editor.CurrentProjectFilePath,
                Folder = editor.CurrentProjectDir,
                Name = editor.CurrentProjectName,
                Difficulty = ToDifficulty(editor.CurrentDifficulty),
                AvailableDifficulties = Difficulties(editor.AvailableDifficulty),
                Unsaved = MainWindowViewModel.HasUnsavedChanges,
                UnsavedParts = MainWindowViewModel.UnsavedParts,
                Movie = editor.MovieInitialized ? new MovieInfo
                {
                    File = editor.MovieFileName,
                    Length = editor.MovieLength,
                    Width = editor.MovieWidth,
                    Height = editor.MovieHeight,
                    Trimming = trimming == null ? null : new TrimmingInfo { Left = trimming.Left, Right = trimming.Right, Top = trimming.Top, Bottom = trimming.Bottom },
                } : null,
                Ini = ini.Rows.ToDictionary(r => r.IniKey, r => r.Value ?? ""),
                Layers = [.. Layers.DisplayLayers.Select(Refs.Summary)],
                EnabledResources = WindowUtility.ResourceManager.GetEnabledList().Length,
                EnabledScripts = WindowUtility.ScriptManager.GetEnabledScriptList().Length,
                NoteType = WindowUtility.EventManager.ViewModel.GetEvent(0) is { } first ? (EventNoteType)(int)first.NoteType : null,
                TimelineTypes = [.. WindowUtility.TimeLineForm.RowManager.OrderedVisibleRows.Select(t => (MarkType)t)],
            };
        }

        #endregion

        #region project_new

        /// <summary>
        /// プロジェクトのテンプレートです（ProjectTemplates の xml）。
        /// </summary>
        internal static List<TemplateInfo> LoadTemplates()
        {
            var templates = new List<TemplateInfo>();
            if (!Directory.Exists(ProjectTemplatesPath))
            {
                return templates;
            }
            foreach (var path in Directory.GetFiles(ProjectTemplatesPath, "*.xml").OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    var template = new TemplateInfo();
                    template.Load(path, Utility.Language);
                    templates.Add(template);
                }
                catch (Exception e) when (e is IOException or InvalidOperationException or System.Xml.XmlException or FormatException)
                {
                    // 読めないテンプレートは出さない（UI では知らせる）
                }
            }
            return templates;
        }

        internal static TemplateDto[] ListTemplates()
        {
            return [.. LoadTemplates().Select(t => new TemplateDto { Name = t.Name, Type = t.Type, Description = t.Description })];
        }

        private static ProjectResult New(ToolCall call, ProjectNewArgs args)
        {
            if (string.IsNullOrWhiteSpace(args.Name))
            {
                throw Required("name");
            }
            if (args.Name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                throw McpToolException.InvalidArgument(string.Format(Text("McpInvalidPath"), args.Name));
            }
            var folder = args.Folder == null ? Path.Combine(Path.GetDirectoryName(Assembly.GetEntryAssembly().Location), "Projects") : FullPath(args.Folder, "folder");
            if (args.Folder == null)
            {
                ProjectFiles.EnsureDirectory(folder);
            }
            if (!Directory.Exists(folder))
            {
                throw McpToolException.NotFound(folder, new { folder });
            }
            var projectPath = Path.Combine(folder, Path.ChangeExtension(args.Name, ".ppdproj"));
            if (Directory.Exists(Path.Combine(folder, args.Name)) || File.Exists(projectPath))
            {
                throw McpToolException.InvalidArgument(string.Format(Text("McpAlreadyExists"), projectPath), new { path = projectPath });
            }
            var movie = ExistingFile(args.MoviePath, "moviePath");
            var templates = LoadTemplates();
            var template = args.Template == null ? templates.FirstOrDefault()
                : templates.FirstOrDefault(t => string.Equals(t.Name, args.Template, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(t.Type + "\\" + t.Name, args.Template, StringComparison.OrdinalIgnoreCase));
            if (template == null)
            {
                throw McpToolException.NotFound(args.Template ?? "template", new { templates = templates.Select(t => t.Name).ToArray() });
            }
            UnsavedGuard.Apply(call, args.IfUnsaved, args);
            var interaction = Operation(call).Interaction;
            interaction.OnDialog = viewModel =>
            {
                if (viewModel is not NewProjectWindowViewModel dialog)
                {
                    return null;
                }
                dialog.FolderPath = folder;
                dialog.Name = args.Name;
                dialog.MoviePath = movie;
                dialog.SelectedItem = new ListViewModel<TemplateInfo> { Value = template };
                return true;
            };
            Editor.NewProjectCommand.Execute(null);
            return CheckOpened(projectPath);
        }

        #endregion

        #region project_open, project_save, project_set_difficulty

        private static ProjectResult Open(ToolCall call, ProjectOpenArgs args)
        {
            var path = ExistingFile(args.Path, "path");
            if (!path.EndsWith(".ppdproj", StringComparison.OrdinalIgnoreCase))
            {
                throw McpToolException.InvalidArgument(string.Format(Text("McpNotProjectFile"), path));
            }
            var version = ProjectFiles.GetVersion(path);
            if (version != ProjectFiles.LatestVersion && args.ConvertOldVersion != true)
            {
                throw McpToolException.InvalidArgument(Text("McpOldProject"), new { version, latest = ProjectFiles.LatestVersion });
            }
            UnsavedGuard.Apply(call, args.IfUnsaved, args);
            // 古い形式を変換するかの確認には、convertOldVersion で答える
            Operation(call).Interaction.OnConfirm = (text, caption) => args.ConvertOldVersion == true;
            Editor.OpenProjectFrom(path);
            return CheckOpened(path);
        }

        private static ProjectResult Save(ProjectSaveArgs args)
        {
            var editor = Editor;
            if (args.Path == null)
            {
                if (!editor.IsProjectLoaded || !editor.OverwriteProjectQuietly())
                {
                    throw McpToolException.InvalidArgument(Text("McpSaveNeedsPath"));
                }
                return Result(editor.CurrentProjectFilePath);
            }
            var path = FullPath(args.Path, "path");
            if (!path.EndsWith(".ppdproj", StringComparison.OrdinalIgnoreCase))
            {
                path += ".ppdproj";
            }
            if (editor.IsProjectLoaded)
            {
                if (!string.Equals(path, Path.GetFullPath(editor.CurrentProjectFilePath), StringComparison.OrdinalIgnoreCase))
                {
                    throw McpToolException.InvalidArgument(Text("McpSaveAsLoaded"));
                }
                editor.OverwriteProjectQuietly();
                return Result(path);
            }
            if (!Directory.Exists(Path.GetDirectoryName(path)))
            {
                throw McpToolException.NotFound(Path.GetDirectoryName(path), new { path });
            }
            if (!editor.MovieInitialized)
            {
                throw McpToolException.InvalidArgument(Text("McpNoMovie"));
            }
            editor.SaveProjectTo(path);
            return Result(editor.CurrentProjectFilePath);
        }

        private static ProjectResult SetDifficulty(ToolCall call, ProjectDifficultyArgs args)
        {
            var editor = Editor;
            var target = ToAvailable(args.Difficulty);
            if (editor.CurrentDifficulty != target)
            {
                UnsavedGuard.Apply(call, args.IfUnsaved, args);
                editor.ChangeDifficultyCommand.Execute(target);
                if (editor.CurrentDifficulty != target)
                {
                    throw EditorDispatcher.Canceled();
                }
            }
            return Result(editor.CurrentProjectFilePath);
        }

        private static ProjectResult CheckOpened(string path)
        {
            var editor = Editor;
            if (!editor.IsProjectLoaded || !string.Equals(Path.GetFullPath(editor.CurrentProjectFilePath), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
            {
                throw EditorDispatcher.Canceled();
            }
            return Result(path);
        }

        private static ProjectResult Result(string path)
        {
            var editor = Editor;
            return new ProjectResult
            {
                Path = path,
                Folder = editor.CurrentProjectDir,
                Difficulty = ToDifficulty(editor.CurrentDifficulty),
                AvailableDifficulties = Difficulties(editor.AvailableDifficulty),
                Unsaved = MainWindowViewModel.HasUnsavedChanges,
            };
        }

        #endregion

        #region project_copy_difficulty, project_merge

        private static ProjectResult CopyDifficulty(ToolCall call, ProjectCopyDifficultyArgs args)
        {
            var editor = Editor;
            var dest = ToAvailable(args.Dest);
            if (dest == editor.CurrentDifficulty)
            {
                throw McpToolException.InvalidArgument(Text("McpSameDifficulty"));
            }
            var exists = editor.AvailableDifficulty.HasFlag(dest);
            if (exists && args.Overwrite != true)
            {
                throw McpToolException.InvalidArgument(string.Format(Text("McpDifficultyExists"), args.Dest));
            }
            UnsavedGuard.Apply(call, args.IfUnsaved, args);
            var interaction = Operation(call).Interaction;
            var answered = false;
            interaction.OnDialog = viewModel =>
            {
                if (viewModel is not CopyDifficultyViewModel dialog)
                {
                    return null;
                }
                dialog.DestDifficulty = dest;
                answered = true;
                return true;
            };
            interaction.OnConfirm = (text, caption) => args.Overwrite == true;
            editor.CopyDifficultyCommand.Execute(null);
            if (!answered || !editor.AvailableDifficulty.HasFlag(dest))
            {
                throw EditorDispatcher.Canceled();
            }
            return Result(editor.CurrentProjectFilePath);
        }

        private static ProjectMergeResult Merge(ProjectMergeArgs args)
        {
            if (args.Sources == null || args.Sources.Length == 0)
            {
                throw Required("sources");
            }
            var dest = FullPath(args.Dest, "dest");
            if (!dest.EndsWith(".ppdproj", StringComparison.OrdinalIgnoreCase))
            {
                dest += ".ppdproj";
            }
            var destDir = ProjectFiles.GetProjectDir(dest);
            if ((File.Exists(dest) || Directory.Exists(destDir)) && args.Overwrite != true)
            {
                throw McpToolException.InvalidArgument(string.Format(Text("McpAlreadyExists"), dest), new { path = dest });
            }
            if (!Directory.Exists(Path.GetDirectoryName(dest)))
            {
                throw McpToolException.NotFound(Path.GetDirectoryName(dest), new { path = dest });
            }
            var infos = new Dictionary<AvailableDifficulty, MergeInfo>();
            foreach (var source in args.Sources)
            {
                var path = ExistingFile(source.Project, "sources.project");
                var into = ToAvailable(source.Into);
                if (infos.ContainsKey(into))
                {
                    throw McpToolException.InvalidArgument(string.Format(Text("McpDuplicateDifficulty"), source.Into));
                }
                var version = ProjectFiles.GetVersion(path);
                var available = version == 1 ? AvailableDifficulty.Base : ProjectFiles.GetAvailableDifficulty(ProjectFiles.GetProjectDir(path));
                var from = source.From ?? ToDifficulty(available == AvailableDifficulty.None ? AvailableDifficulty.Base : FirstOf(available));
                if (!available.HasFlag(ToAvailable(from)))
                {
                    throw McpToolException.NotFound(string.Format(Text("McpDifficultyMissing"), from, path), new { project = path, difficulty = from });
                }
                infos[into] = new MergeInfo(path, version, ToAvailable(from));
            }
            var merged = infos.Keys.Aggregate(AvailableDifficulty.None, (a, b) => a | b);
            var baseInfo = args.BaseInfo ?? args.Sources[0].Into;
            if (!merged.HasFlag(ToAvailable(baseInfo)))
            {
                throw McpToolException.InvalidArgument(string.Format(Text("McpBaseInfoMissing"), baseInfo));
            }
            ProjectFiles.Merge(merged, d => infos[d], ToAvailable(baseInfo), dest);
            return new ProjectMergeResult { Path = dest, Difficulties = Difficulties(merged) };
        }

        private static AvailableDifficulty FirstOf(AvailableDifficulty difficulties)
        {
            return ProjectFiles.DifficultyArray.FirstOrDefault(d => d != AvailableDifficulty.None && difficulties.HasFlag(d));
        }

        #endregion

        #region project_check, project_publish, project_publish_mod

        private static ProjectCheckResult Check(ProjectCheckArgs args)
        {
            var editor = Editor;
            var (difficulties, missing) = SavedDifficulties(args.Difficulties == null ? editor.AvailableDifficulty & ~AvailableDifficulty.Base : Combine(args.Difficulties));
            var problems = RunChecks(difficulties);
            return new ProjectCheckResult
            {
                Checked = Difficulties(difficulties),
                Missing = Difficulties(missing),
                Problems = [.. problems],
                Unsaved = MainWindowViewModel.HasUnsavedChanges,
            };
        }

        /// <summary>
        /// 保存した譜面のファイルがある難易度と、ない難易度に分けます。
        /// </summary>
        private static (AvailableDifficulty Saved, AvailableDifficulty Missing) SavedDifficulties(AvailableDifficulty difficulties)
        {
            var dir = Editor.CurrentProjectDir;
            var saved = AvailableDifficulty.None;
            var missing = AvailableDifficulty.None;
            foreach (var difficulty in ProjectFiles.DifficultyArray.Where(d => d != AvailableDifficulty.None && difficulties.HasFlag(d)))
            {
                if (File.Exists(Path.Combine(dir, difficulty + ".ppd")))
                {
                    saved |= difficulty;
                }
                else
                {
                    missing |= difficulty;
                }
            }
            return (saved, missing);
        }

        private static List<string> RunChecks(AvailableDifficulty difficulties)
        {
            var dir = Editor.CurrentProjectDir;
            var problems = PublishChecker.CheckSameScore(dir, difficulties);
            problems.AddRange(PublishChecker.CheckNearTime(dir, difficulties));
            return problems;
        }

        private static ProjectPublishResult Publish(ToolCall call, ProjectPublishArgs args)
        {
            var editor = Editor;
            if (args.Difficulties == null || args.Difficulties.Length == 0)
            {
                throw Required("difficulties");
            }
            if (args.Difficulties.Contains(Difficulty.Base))
            {
                throw McpToolException.InvalidArgument(Text("McpPublishBase"));
            }
            var difficulties = Combine(args.Difficulties);
            var folder = args.Folder == null ? Path.GetFullPath("publish") : FullPath(args.Folder, "folder");
            var folderName = string.IsNullOrWhiteSpace(args.FolderName) ? editor.CurrentProjectName : args.FolderName;
            if (folderName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                throw McpToolException.InvalidArgument(string.Format(Text("McpInvalidPath"), folderName));
            }
            var destDir = Path.Combine(folder, folderName);
            if (Directory.Exists(destDir) && args.Overwrite != true)
            {
                throw McpToolException.InvalidArgument(string.Format(Text("McpAlreadyExists"), destDir), new { path = destDir });
            }
            // UI と同じく、先に保存してから（保存した譜面を）調べる
            var answer = UnsavedGuard.Apply(call, args.IfUnsaved, args);
            if (answer == Automation.SaveAnswer.Save)
            {
                editor.OverwriteProjectQuietly();
            }
            else if (answer == Automation.SaveAnswer.Discard)
            {
                call.Messages.Add(Text("McpPublishedSaved"));
            }
            var (saved, missing) = SavedDifficulties(difficulties);
            if (missing != AvailableDifficulty.None)
            {
                throw McpToolException.NotFound(string.Join(", ", Difficulties(missing)), new { missing = Difficulties(missing) });
            }
            if (args.Force != true)
            {
                var problems = RunChecks(saved);
                if (problems.Count > 0)
                {
                    throw McpToolException.InvalidArgument(Text("McpPublishProblems"), new { problems });
                }
            }
            var interaction = Operation(call).Interaction;
            // 先に保存したので、保存するかの問い合わせには「保存しない」で答える
            interaction.OnAskSave = (text, caption) => Automation.SaveAnswer.Discard;
            var answered = false;
            interaction.OnDialog = viewModel =>
            {
                if (viewModel is not PublishViewModel dialog)
                {
                    return null;
                }
                dialog.Easy = difficulties.HasFlag(AvailableDifficulty.Easy);
                dialog.Normal = difficulties.HasFlag(AvailableDifficulty.Normal);
                dialog.Hard = difficulties.HasFlag(AvailableDifficulty.Hard);
                dialog.Extreme = difficulties.HasFlag(AvailableDifficulty.Extreme);
                dialog.PublishFolderPath = folder;
                dialog.PublishFolderName = folderName;
                answered = true;
                return true;
            };
            editor.PublishCommand.Execute(null);
            if (!answered || !Directory.Exists(destDir))
            {
                throw EditorDispatcher.Canceled();
            }
            return new ProjectPublishResult { Path = destDir, Difficulties = Difficulties(difficulties) };
        }

        private static ProjectPublishResult PublishMod(ToolCall call, ProjectPublishModArgs args)
        {
            if (WindowUtility.ScriptManager.GetEnabledScriptList().Length < 1)
            {
                throw McpToolException.InvalidArgument(Text("McpModNeedsScript"));
            }
            if (string.IsNullOrWhiteSpace(args.FileName) || args.FileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                throw McpToolException.InvalidArgument(string.Format(Text("McpInvalidPath"), args.FileName));
            }
            if (string.IsNullOrWhiteSpace(args.DisplayName))
            {
                throw Required("displayName");
            }
            string folder = null;
            var answered = false;
            var interaction = Operation(call).Interaction;
            interaction.OnDialog = viewModel =>
            {
                if (viewModel is not ModPublishViewModel dialog)
                {
                    return null;
                }
                folder = args.Folder == null ? dialog.PublishFolder : FullPath(args.Folder, "folder");
                var path = Path.ChangeExtension(Path.Combine(folder, args.FileName), "mod");
                if (File.Exists(path) && args.Overwrite != true)
                {
                    throw McpToolException.InvalidArgument(string.Format(Text("McpAlreadyExists"), path), new { path });
                }
                ProjectFiles.EnsureDirectory(folder);
                dialog.PublishFolder = folder;
                dialog.ModFileName = args.FileName;
                dialog.ModDisplayName = args.DisplayName;
                dialog.ModAuthorName = args.Author ?? PPDStaticSetting.AuthorName ?? "";
                dialog.ModVersion = args.Version ?? "1.0";
                answered = true;
                return true;
            };
            Editor.PublishModCommand.Execute(null);
            var modPath = folder == null ? null : Path.ChangeExtension(Path.Combine(folder, args.FileName), "mod");
            if (!answered || !File.Exists(modPath))
            {
                throw EditorDispatcher.Canceled();
            }
            return new ProjectPublishResult { Path = modPath };
        }

        #endregion

        #region files_open, files_save

        private static FilesResult OpenFile(ToolCall call, FilesOpenArgs args)
        {
            var editor = Editor;
            var path = ExistingFile(args.Path, "path");
            if (args.Kind == FileKind.Ppd && Layers.SelectedLayer == null)
            {
                throw McpToolException.NotFound(Text("McpWhatLayer"));
            }
            var interaction = Operation(call).Interaction;
            var asked = false;
            interaction.OnOpenFile = filter =>
            {
                asked = true;
                return path;
            };
            var command = args.Kind switch
            {
                FileKind.Ppd => editor.OpenPpdCommand,
                FileKind.Movie => editor.OpenMovieCommand,
                FileKind.Lyrics => editor.OpenKasiCommand,
                FileKind.Evd => editor.OpenEvdCommand,
                FileKind.Ini => editor.OpenDataIniCommand,
                _ => throw McpToolException.InvalidArgument(string.Format(Text("McpUnsupportedKind"), args.Kind)),
            };
            command.Execute(null);
            if (!asked)
            {
                throw EditorDispatcher.Canceled();
            }
            if (args.Kind == FileKind.Ppd)
            {
                MarkChartChanged();
            }
            return new FilesResult { Kind = args.Kind, Path = path };
        }

        private static FilesResult SaveFile(ToolCall call, FilesSaveArgs args)
        {
            var editor = Editor;
            var command = args.Kind switch
            {
                FileKind.Ppd => editor.SavePpdAsCommand,
                FileKind.Lyrics => editor.SaveKasiAsCommand,
                FileKind.SoundSet => editor.SaveSoundSetAsCommand,
                FileKind.Scd => editor.SaveScdAsCommand,
                FileKind.Evd => editor.SaveEvdAsCommand,
                FileKind.Ini => editor.SaveDataIniAsCommand,
                _ => throw McpToolException.InvalidArgument(string.Format(Text("McpUnsupportedKind"), args.Kind)),
            };
            // UI と同じく、拡張子が違うときは直す（ツールの前に調べたのも、直したパス）
            var path = FullPath(args.CorrectedPath, "path");
            if (File.Exists(path) && args.Overwrite != true)
            {
                throw McpToolException.InvalidArgument(string.Format(Text("McpAlreadyExists"), path), new { path });
            }
            if (!Directory.Exists(Path.GetDirectoryName(path)))
            {
                throw McpToolException.NotFound(Path.GetDirectoryName(path), new { path });
            }
            var asked = false;
            Operation(call).Interaction.OnSaveFile = (filter, fileName) =>
            {
                asked = true;
                return path;
            };
            command.Execute(null);
            if (!asked)
            {
                throw EditorDispatcher.Canceled();
            }
            return new FilesResult { Kind = args.Kind, Path = path };
        }

        #endregion
    }

    internal sealed class TemplateDto
    {
        [Description("Template name for project_new.")]
        public string Name { get; init; }

        [Description("Category.")]
        public string Type { get; init; }

        public string Description { get; init; }
    }

    internal sealed class MovieInfo
    {
        public string File { get; init; }

        [Description("Length in seconds.")]
        public double Length { get; init; }

        public int Width { get; init; }

        public int Height { get; init; }

        public TrimmingInfo Trimming { get; init; }
    }

    internal sealed class TrimmingInfo
    {
        public float Left { get; init; }

        public float Right { get; init; }

        public float Top { get; init; }

        public float Bottom { get; init; }
    }

    internal sealed class ProjectInfoResult
    {
        public string Path { get; init; }

        public string Folder { get; init; }

        public string Name { get; init; }

        public Difficulty Difficulty { get; init; }

        public Difficulty[] AvailableDifficulties { get; init; }

        public bool Unsaved { get; init; }

        public string[] UnsavedParts { get; init; }

        public MovieInfo Movie { get; init; }

        [Description("Song information (data.ini keys and values, as in ini_get).")]
        public Dictionary<string, string> Ini { get; init; }

        [Description("Layers, top first.")]
        public LayerSummary[] Layers { get; init; }

        public int EnabledResources { get; init; }

        public int EnabledScripts { get; init; }

        [Description("Chart style from the first event: normal, ac or acft (events_set changes it).")]
        public EventNoteType? NoteType { get; init; }

        [Description("Mark types the timeline shows, top row first. Use these types; the others are hidden in this project.")]
        public MarkType[] TimelineTypes { get; init; }
    }

    internal sealed class ProjectResult : MessagesResult
    {
        [Description("Project file.")]
        public string Path { get; init; }

        public string Folder { get; init; }

        public Difficulty Difficulty { get; init; }

        public Difficulty[] AvailableDifficulties { get; init; }

        public bool Unsaved { get; init; }
    }

    internal sealed class ProjectNewArgs : IMcpPathArgs
    {
        public IEnumerable<McpPathRequest> GetPaths()
        {
            yield return new("folder", Folder, McpPathKind.WriteFolder);
            yield return new("moviePath", MoviePath, McpPathKind.Read);
        }

        [JsonRequired]
        [Description("Project name (file and folder name).")]
        public string Name { get; set; }

        [Description("Folder to create the project in (default: the Projects folder of the editor).")]
        public string Folder { get; set; }

        [JsonRequired]
        [Description("Movie or audio file of the song.")]
        public string MoviePath { get; set; }

        [Description("Template name (default: the first template).")]
        public string Template { get; set; }

        [Description("With unsaved changes: save, discard or error. Omit to ask the user (if the client supports it).")]
        public UnsavedMode? IfUnsaved { get; set; }
    }

    internal sealed class ProjectOpenArgs : IMcpPathArgs
    {
        // 開いたプロジェクトは保存できるので、書く場所として調べる
        public IEnumerable<McpPathRequest> GetPaths()
        {
            yield return new("path", Path, McpPathKind.WriteProject);
        }

        [JsonRequired]
        [Description("Project file (.ppdproj).")]
        public string Path { get; set; }

        [Description("With unsaved changes: save, discard or error. Omit to ask the user (if the client supports it).")]
        public UnsavedMode? IfUnsaved { get; set; }

        [Description("Convert a project of an old version (a backup is made).")]
        public bool? ConvertOldVersion { get; set; }
    }

    internal sealed class ProjectSaveArgs : IMcpPathArgs
    {
        public IEnumerable<McpPathRequest> GetPaths()
        {
            yield return new("path", Path, McpPathKind.WriteProject);
        }

        [Description("New project file (.ppdproj). Only when no project is open.")]
        public string Path { get; set; }
    }

    internal sealed class ProjectDifficultyArgs
    {
        [JsonRequired]
        public Difficulty Difficulty { get; set; }

        [Description("With unsaved changes: save, discard or error. Omit to ask the user (if the client supports it).")]
        public UnsavedMode? IfUnsaved { get; set; }
    }

    internal sealed class ProjectCopyDifficultyArgs
    {
        [JsonRequired]
        [Description("Difficulty to save the current one as.")]
        public Difficulty Dest { get; set; }

        [Description("Replace dest if the project has it.")]
        public bool? Overwrite { get; set; }

        [Description("With unsaved changes: save, discard or error. Omit to ask the user (if the client supports it).")]
        public UnsavedMode? IfUnsaved { get; set; }
    }

    internal sealed class MergeSource
    {
        [JsonRequired]
        [Description("Difficulty of the new project to fill.")]
        public Difficulty Into { get; set; }

        [JsonRequired]
        [Description("Source project file (.ppdproj).")]
        public string Project { get; set; }

        [Description("Difficulty of the source project (default: its first difficulty).")]
        public Difficulty? From { get; set; }
    }

    internal sealed class ProjectMergeArgs : IMcpPathArgs
    {
        // 古い形式の元のプロジェクトはその場で変換するので、元も書く場所として調べる
        public IEnumerable<McpPathRequest> GetPaths()
        {
            foreach (var source in Sources ?? [])
            {
                yield return new("sources.project", source?.Project, McpPathKind.WriteProject);
            }
            yield return new("dest", Dest, McpPathKind.WriteProject);
        }

        [JsonRequired]
        public MergeSource[] Sources { get; set; }

        [Description("Difficulty (an into of sources) whose project gives the song information, lyrics, sounds, resources and movie. Default: the first source.")]
        public Difficulty? BaseInfo { get; set; }

        [JsonRequired]
        [Description("Project file (.ppdproj) to create.")]
        public string Dest { get; set; }

        [Description("Replace an existing project at dest.")]
        public bool? Overwrite { get; set; }
    }

    internal sealed class ProjectMergeResult
    {
        public string Path { get; init; }

        public Difficulty[] Difficulties { get; init; }
    }

    internal sealed class ProjectCheckArgs
    {
        [Description("Difficulties to check (default: all except Base).")]
        public Difficulty[] Difficulties { get; set; }
    }

    internal sealed class ProjectCheckResult
    {
        public Difficulty[] Checked { get; init; }

        [Description("Difficulties without a saved chart file.")]
        public Difficulty[] Missing { get; init; }

        [Description("Problems found. Empty when the chart can be published.")]
        public string[] Problems { get; init; }

        [Description("True if there are unsaved changes the check did not see.")]
        public bool Unsaved { get; init; }
    }

    internal sealed class ProjectPublishArgs : IMcpPathArgs
    {
        public IEnumerable<McpPathRequest> GetPaths()
        {
            yield return new("folder", Folder, McpPathKind.WriteFolder);
        }

        [JsonRequired]
        [Description("Difficulties to publish (Easy, Normal, Hard, Extreme).")]
        public Difficulty[] Difficulties { get; set; }

        [Description("Output folder (default: the publish folder of the editor).")]
        public string Folder { get; set; }

        [Description("Name of the song folder to create (default: the project name).")]
        public string FolderName { get; set; }

        [Description("Replace an existing song folder.")]
        public bool? Overwrite { get; set; }

        [Description("Publish even if project_check finds problems.")]
        public bool? Force { get; set; }

        [Description("With unsaved changes: save, discard (publish the saved files) or error. Omit to ask the user (if the client supports it).")]
        public UnsavedMode? IfUnsaved { get; set; }
    }

    internal sealed class ProjectPublishResult : MessagesResult
    {
        [Description("Created folder or file.")]
        public string Path { get; init; }

        public Difficulty[] Difficulties { get; init; }
    }

    internal sealed class ProjectPublishModArgs : IMcpPathArgs
    {
        public IEnumerable<McpPathRequest> GetPaths()
        {
            yield return new("folder", Folder, McpPathKind.WriteFolder);
        }

        [JsonRequired]
        [Description("File name of the MOD (.mod is added).")]
        public string FileName { get; set; }

        [JsonRequired]
        [Description("Name shown in the game.")]
        public string DisplayName { get; set; }

        [Description("Author (default: the author name in the settings).")]
        public string Author { get; set; }

        [Description("Version (default 1.0).")]
        public string Version { get; set; }

        [Description("Output folder (default: the one the dialog suggests).")]
        public string Folder { get; set; }

        [Description("Replace an existing file.")]
        public bool? Overwrite { get; set; }
    }

    internal enum FileKind
    {
        [JsonStringEnumMemberName("ppd")]
        Ppd,
        [JsonStringEnumMemberName("movie")]
        Movie,
        [JsonStringEnumMemberName("lyrics")]
        Lyrics,
        [JsonStringEnumMemberName("evd")]
        Evd,
        [JsonStringEnumMemberName("ini")]
        Ini,
        [JsonStringEnumMemberName("soundset")]
        SoundSet,
        [JsonStringEnumMemberName("scd")]
        Scd,
    }

    internal sealed class FilesOpenArgs : IMcpPathArgs
    {
        public IEnumerable<McpPathRequest> GetPaths()
        {
            yield return new("path", Path, McpPathKind.Read);
        }

        [JsonRequired]
        [Description("ppd, movie, lyrics, evd or ini.")]
        public FileKind Kind { get; set; }

        [JsonRequired]
        public string Path { get; set; }
    }

    internal sealed class FilesSaveArgs : IMcpPathArgs
    {
        public IEnumerable<McpPathRequest> GetPaths()
        {
            yield return new("path", CorrectedPath, McpPathKind.WriteFile);
        }

        /// <summary>
        /// 書くファイルの拡張子です（書けない種類のときは null）。
        /// </summary>
        [JsonIgnore]
        public string Extension
        {
            get
            {
                return Kind switch
                {
                    FileKind.Ppd => ".ppd",
                    FileKind.Lyrics => ".txt",
                    FileKind.SoundSet => ".txt",
                    FileKind.Scd => ".scd",
                    FileKind.Evd => ".evd",
                    FileKind.Ini => ".ini",
                    _ => null,
                };
            }
        }

        /// <summary>
        /// 拡張子を直したパスです（UI と同じく、拡張子が違うときは直す）。
        /// </summary>
        [JsonIgnore]
        public string CorrectedPath
        {
            get
            {
                if (string.IsNullOrWhiteSpace(Path) || Extension == null || Path.EndsWith(Extension, StringComparison.Ordinal))
                {
                    return Path;
                }
                return System.IO.Path.ChangeExtension(Path, Extension);
            }
        }

        [JsonRequired]
        [Description("ppd, lyrics, soundset, scd, evd or ini.")]
        public FileKind Kind { get; set; }

        [JsonRequired]
        [Description("File to write. The extension is corrected as in the UI.")]
        public string Path { get; set; }

        [Description("Replace an existing file.")]
        public bool? Overwrite { get; set; }
    }

    internal sealed class FilesResult : MessagesResult
    {
        public FileKind Kind { get; init; }

        public string Path { get; init; }
    }
}
