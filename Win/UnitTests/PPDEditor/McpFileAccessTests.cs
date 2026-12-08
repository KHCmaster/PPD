using PPDEditor.Mcp;
using PPDEditor.Mcp.Tools;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace UnitTests.PPDEditor
{
    /// <summary>
    /// MCP のツールが読み書きするファイルの場所を調べるテストです（McpFileAccess）。
    /// </summary>
    /// <remarks>
    /// McpFileAccess.Current（プロセスで 1 つ）は使わず、インスタンスを作って調べる。
    /// </remarks>
    public class McpFileAccessTests
    {
        const string Tool = "test_tool";

        static readonly McpAccessRule[] rules =
        [
            new(@"C:\Editor", true, false),
            new(@"C:\Editor\Projects", true, true),
            new(@"C:\Songs\song.ppdproj", false, true),
            new(@"C:\Songs\song", true, true),
        ];

        /// <summary>
        /// 確かめたことを覚えて、決めた答えを返すものです。
        /// </summary>
        sealed class FakeConfirm(McpFileAccessAnswer answer)
        {
            public List<McpFileAccessRequest> Requests { get; } = [];

            public Task<McpFileAccessAnswer> Ask(McpFileAccessRequest request, CancellationToken cancellationToken)
            {
                Requests.Add(request);
                return Task.FromResult(answer);
            }
        }

        private static McpFileAccess Create(FakeConfirm confirm, bool enabled = true, List<string> allowedFolders = null)
        {
            return new McpFileAccess
            {
                GetRules = () => rules,
                IsConfirmEnabled = () => enabled,
                Confirm = confirm.Ask,
                AddAllowedFolder = folder => allowedFolders?.Add(folder),
                GetAppDir = () => @"C:\Editor",
            };
        }

        // テストのメソッドは public なので、internal の列挙は名前で受け取る
        private static Task Check(McpFileAccess access, string path, string kind)
        {
            return Check(access, path, Enum.Parse<McpPathKind>(kind));
        }

        private static Task Check(McpFileAccess access, string path, McpPathKind kind)
        {
            return access.CheckAsync(Tool, [new McpPathRequest("path", McpFileAccess.Normalize(path, "path"), kind)], CancellationToken.None);
        }

        #region パス

        [Theory]
        [InlineData("relative.json")]
        [InlineData(@"C:relative.json")]
        [InlineData(@"\root-relative.json")]
        public void Normalize_NotAbsolute_IsInvalidArgument(string path)
        {
            var error = Assert.Throws<McpToolException>(() => McpFileAccess.Normalize(path, "path"));
            Assert.Equal(ErrorCodes.InvalidArgument, error.Code);
        }

        [Theory]
        [InlineData(@"\\server\share\a.ppd")]
        [InlineData("//server/share/a.ppd")]
        [InlineData(@"/\server\share\a.ppd")]
        [InlineData(@"\\?\C:\a.ppd")]
        [InlineData(@"\\.\pipe\a")]
        [InlineData(@"\\?\UNC\server\share\a.ppd")]
        public void Normalize_NetworkOrDevicePath_IsInvalidArgument(string path)
        {
            // ネットワークのパスを開くと、Windows の認証の情報が相手に渡ることがある
            var error = Assert.Throws<McpToolException>(() => McpFileAccess.Normalize(path, "path"));
            Assert.Equal(ErrorCodes.InvalidArgument, error.Code);
            Assert.Contains(path, error.Message);
        }

        [Fact]
        public void Normalize_ResolvesDotDot()
        {
            Assert.Equal(@"C:\Windows\a.png", McpFileAccess.Normalize(@"C:\Editor\Projects\..\..\Windows\a.png", "saveTo"));
        }

        [Fact]
        public void Normalize_Empty_IsRequired()
        {
            var error = Assert.Throws<McpToolException>(() => McpFileAccess.Normalize(" ", "path"));
            Assert.Equal(ErrorCodes.InvalidArgument, error.Code);
        }

        [Theory]
        [InlineData(@"C:\proj", @"C:\proj", false, true)]
        [InlineData(@"C:\proj\", @"C:\PROJ", false, true)]
        [InlineData(@"C:\proj\a.ppd", @"C:\proj", false, false)]
        [InlineData(@"C:\proj\a.ppd", @"C:\proj", true, true)]
        [InlineData(@"C:\proj\sub\a.ppd", @"C:\proj\", true, true)]
        [InlineData(@"C:\projX\a.ppd", @"C:\proj", true, false)]
        [InlineData(@"C:\a.ppd", @"C:\", true, true)]
        [InlineData(@"D:\a.ppd", @"C:\", true, false)]
        public void IsUnder_ComparesWholeFolderNames(string path, string root, bool subtree, bool expected)
        {
            Assert.Equal(expected, McpFileAccess.IsUnder(path, root, subtree));
        }

        [Theory]
        [InlineData(@"C:\Editor\PPDEditor.ini", true)]
        [InlineData(@"C:\Editor\ppdeditor.INI", true)]
        [InlineData(@"C:\Editor\PPDEditor.ini. ", true)]
        [InlineData(@"C:\Editor\PPDEditor_keybind.ini", true)]
        [InlineData(@"C:\Editor\Projects\PPDEditor.ini", false)]
        [InlineData(@"C:\Other\PPDEditor.ini", false)]
        [InlineData(@"C:\Editor\data.ini", false)]
        public void IsProtected_OnlyEditorSettings(string path, bool expected)
        {
            Assert.Equal(expected, McpFileAccess.IsProtected(path, @"C:\Editor"));
        }

        [Fact]
        public void FolderToAllow_IsParentOrFolder_ButNotDriveRoot()
        {
            Assert.Equal(@"C:\Downloads", McpFileAccess.FolderToAllow(new("path", @"C:\Downloads\a.mp4", McpPathKind.Read)));
            Assert.Equal(@"C:\Out", McpFileAccess.FolderToAllow(new("folder", @"C:\Out\", McpPathKind.WriteFolder)));
            Assert.Null(McpFileAccess.FolderToAllow(new("path", @"C:\a.mp4", McpPathKind.Read)));
            Assert.Null(McpFileAccess.FolderToAllow(new("folder", @"C:\", McpPathKind.WriteFolder)));
        }

        #endregion

        #region 確かめる

        [Theory]
        [InlineData(@"C:\Editor\sound.wav", "Read")]
        [InlineData(@"C:\Editor\Projects\new", "WriteFolder")]
        [InlineData(@"C:\Editor\Projects\a.json", "WriteFile")]
        [InlineData(@"C:\Songs\song.ppdproj", "WriteProject")]
        [InlineData(@"C:\Songs\song\kasi.txt", "WriteFile")]
        public async Task Check_InAllowedPlace_DoesNotAsk(string path, string kind)
        {
            var confirm = new FakeConfirm(McpFileAccessAnswer.Deny);

            await Check(Create(confirm), path, kind);

            Assert.Empty(confirm.Requests);
        }

        [Theory]
        [InlineData(@"C:\Editor\a.json", "WriteFile")]
        [InlineData(@"C:\Editor", "WriteFolder")]
        [InlineData(@"C:\Songs\other.ppdproj", "WriteProject")]
        [InlineData(@"C:\Users\me\.ssh\id_rsa", "Read")]
        public async Task Check_Outside_DeniedIsAccessDenied(string path, string kind)
        {
            var confirm = new FakeConfirm(McpFileAccessAnswer.Deny);

            var error = await Assert.ThrowsAsync<McpToolException>(() => Check(Create(confirm), path, kind));

            Assert.Equal(ErrorCodes.AccessDenied, error.Code);
            var request = Assert.Single(confirm.Requests);
            Assert.Equal((Tool, path, Enum.Parse<McpPathKind>(kind)), (request.Tool, request.Path, request.Kind));
        }

        [Fact]
        public async Task Check_Allowed_IsRememberedForThatPathOnly()
        {
            var confirm = new FakeConfirm(McpFileAccessAnswer.Allow);
            var access = Create(confirm);

            await Check(access, @"C:\Downloads\a.mp4", McpPathKind.Read);
            await Check(access, @"C:\Downloads\a.mp4", McpPathKind.Read);
            Assert.Single(confirm.Requests);

            // ほかのファイルと、同じファイルへの書き込みは、また確かめる
            await Check(access, @"C:\Downloads\b.mp4", McpPathKind.Read);
            await Check(access, @"C:\Downloads\a.mp4", McpPathKind.WriteFile);
            Assert.Equal(3, confirm.Requests.Count);

            // 書き込みを許したら、読むのも許す
            await Check(access, @"C:\Downloads\a.mp4", McpPathKind.Read);
            Assert.Equal(3, confirm.Requests.Count);

            access.ClearGrants();
            await Check(access, @"C:\Downloads\a.mp4", McpPathKind.Read);
            Assert.Equal(4, confirm.Requests.Count);
        }

        [Fact]
        public async Task Check_AllowedFolder_CoversItsFiles()
        {
            var confirm = new FakeConfirm(McpFileAccessAnswer.Allow);
            var access = Create(confirm);

            await Check(access, @"C:\Out", McpPathKind.WriteFolder);
            await Check(access, @"C:\Out\song\data.ini", McpPathKind.WriteFile);
            Assert.Single(confirm.Requests);

            // ファイルを 1 つ許しても、そのフォルダーには書けない
            await Check(access, @"C:\Other\a.ppd", McpPathKind.WriteFile);
            await Check(access, @"C:\Other\a.ppd", McpPathKind.WriteFolder);
            Assert.Equal(3, confirm.Requests.Count);
        }

        [Fact]
        public async Task Check_Project_CoversFileAndFolderNextToIt()
        {
            var confirm = new FakeConfirm(McpFileAccessAnswer.Allow);
            var access = Create(confirm);

            await Check(access, @"D:\Charts\new.ppdproj", McpPathKind.WriteProject);
            await Check(access, @"D:\Charts\new\Resource\a.png", McpPathKind.WriteFile);
            Assert.Single(confirm.Requests);

            await Check(access, @"D:\Charts\other.txt", McpPathKind.Read);
            Assert.Equal(2, confirm.Requests.Count);
        }

        [Fact]
        public async Task Check_AllowFolder_AddsParentToSettings()
        {
            var confirm = new FakeConfirm(McpFileAccessAnswer.AllowFolder);
            var folders = new List<string>();
            var access = Create(confirm, allowedFolders: folders);

            await Check(access, @"C:\Downloads\a.mp4", McpPathKind.Read);
            await Check(access, @"C:\Downloads\sub\b.wav", McpPathKind.WriteFile);

            Assert.Single(confirm.Requests);
            Assert.Equal(@"C:\Downloads", confirm.Requests[0].Folder);
            Assert.Equal([@"C:\Downloads"], folders);
        }

        [Fact]
        public async Task Check_ProtectedFile_IsDeniedEvenWithoutConfirmation()
        {
            var confirm = new FakeConfirm(McpFileAccessAnswer.Allow);
            var settings = @"C:\Editor\PPDEditor.ini";

            // 確かめない設定でも、設定ファイルには書かせない（確認を切る設定を書き換えられないように）
            var error = await Assert.ThrowsAsync<McpToolException>(() => Check(Create(confirm, enabled: false), settings, McpPathKind.WriteFile));
            Assert.Equal(ErrorCodes.AccessDenied, error.Code);
            Assert.Empty(confirm.Requests);

            // 読むのはよい
            await Check(Create(confirm, enabled: false), settings, McpPathKind.Read);
        }

        [Fact]
        public async Task Check_ConfirmationOff_AllowsAnything()
        {
            var confirm = new FakeConfirm(McpFileAccessAnswer.Deny);

            await Check(Create(confirm, enabled: false), @"C:\Users\me\a.txt", McpPathKind.WriteFile);

            Assert.Empty(confirm.Requests);
        }

        [Fact]
        public async Task Check_NoAnswerInTime_IsDenied()
        {
            var access = new McpFileAccess
            {
                GetRules = () => rules,
                IsConfirmEnabled = () => true,
                Confirm = async (request, cancellationToken) =>
                {
                    await Task.Delay(Timeout.Infinite, cancellationToken);
                    return McpFileAccessAnswer.Allow;
                },
                ConfirmTimeout = TimeSpan.FromMilliseconds(50),
            };

            var error = await Assert.ThrowsAsync<McpToolException>(() => Check(access, @"C:\Users\me\a.txt", McpPathKind.Read));

            Assert.Equal(ErrorCodes.AccessDenied, error.Code);
        }

        [Fact]
        public async Task Check_CallCanceled_IsCanceled()
        {
            using var cancellation = new CancellationTokenSource();
            var access = new McpFileAccess
            {
                GetRules = () => rules,
                IsConfirmEnabled = () => true,
                Confirm = async (request, cancellationToken) =>
                {
                    cancellation.Cancel();
                    await Task.Delay(Timeout.Infinite, cancellationToken);
                    return McpFileAccessAnswer.Allow;
                },
            };

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                access.CheckAsync(Tool, [new McpPathRequest("path", @"C:\Users\me\a.txt", McpPathKind.Read)], cancellation.Token));
        }

        #endregion

        #region ツールの引数

        [Fact]
        public void FilesSave_ChecksCorrectedPath()
        {
            // UI と同じく拡張子を直すので、確かめるのも直したパス
            var args = new FilesSaveArgs { Kind = FileKind.Ppd, Path = @"C:\Out\chart.txt" };

            var request = Assert.Single(args.GetPaths());

            Assert.Equal((@"C:\Out\chart.ppd", McpPathKind.WriteFile), (request.Path, request.Kind));
        }

        [Theory]
        [InlineData(false, @"C:\Out\a.png", true)]
        [InlineData(false, @"C:\Out\a.PNG", true)]
        [InlineData(false, @"C:\Out\a.jpg", false)]
        [InlineData(false, @"C:\Out\a.bat", false)]
        [InlineData(false, @"C:\Out\a.png.cmd", false)]
        [InlineData(true, @"C:\Out\a.jpeg", true)]
        [InlineData(true, @"C:\Out\a.jpg", true)]
        public void Screenshot_SaveToMustBeImage(bool jpeg, string saveTo, bool valid)
        {
            var args = new ScreenshotArgs { Format = jpeg ? ImageFileFormat.Jpeg : ImageFileFormat.Png, SaveTo = saveTo };

            if (valid)
            {
                Assert.Equal(McpPathKind.WriteFile, Assert.Single(args.GetPaths()).Kind);
            }
            else
            {
                Assert.Equal(ErrorCodes.InvalidArgument, Assert.Throws<McpToolException>(() => args.GetPaths().ToArray()).Code);
            }
        }

        [Theory]
        [InlineData(@"C:\Out\layer.json", true)]
        [InlineData(@"C:\Out\layer.JSON", true)]
        [InlineData(@"C:\Out\layer.ps1", false)]
        [InlineData(@"C:\Out\layer", false)]
        public void LayersExport_MustBeJson(string path, bool valid)
        {
            var args = new LayersExportArgs { Path = path };

            if (valid)
            {
                Assert.Single(args.GetPaths());
            }
            else
            {
                Assert.Equal(ErrorCodes.InvalidArgument, Assert.Throws<McpToolException>(() => args.GetPaths().ToArray()).Code);
            }
        }

        [Fact]
        public void ProjectMerge_ChecksSourcesAndDest()
        {
            var args = new ProjectMergeArgs
            {
                Sources = [new MergeSource { Project = @"C:\A\a.ppdproj" }, new MergeSource { Project = @"C:\B\b.ppdproj" }],
                Dest = @"C:\C\c.ppdproj",
            };

            var requests = args.GetPaths().ToArray();

            Assert.Equal([@"C:\A\a.ppdproj", @"C:\B\b.ppdproj", @"C:\C\c.ppdproj"], requests.Select(r => r.Path));
            Assert.All(requests, r => Assert.Equal(McpPathKind.WriteProject, r.Kind));
        }

        [Fact]
        public void Tools_WithFilePathArguments_DeclareThem()
        {
            // 新しいツールでパスを調べ忘れないように、ファイルのパスらしい引数があるツールは IMcpPathArgs にする
            string[] names = ["Path", "Paths", "Folder", "SaveTo", "Dest", "MoviePath", "Sources"];
            // パスでないもの（スクリプトの木の中の場所、リソースの名前、Commands からの相対パス）
            Type[] notFiles = [typeof(ResourcesUpdateArgs), typeof(ScriptPathArgs), typeof(ScriptWriteArgs), typeof(ScriptManageArgs), typeof(CommandRunArgs), typeof(ScriptValidateArgs)];
            var registry = McpTools.CreateRegistry();

            var missing = registry.Tools
                .Select(t => t.ArgsType)
                .Distinct()
                .Where(t => !notFiles.Contains(t) && !typeof(IMcpPathArgs).IsAssignableFrom(t))
                .Where(t => t.GetProperties().Any(p => names.Contains(p.Name) && (p.PropertyType == typeof(string) || p.PropertyType == typeof(string[]) || p.PropertyType == typeof(MergeSource[]))))
                .Select(t => t.Name)
                .ToArray();

            Assert.Empty(missing);
        }

        #endregion
    }
}
