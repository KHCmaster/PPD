using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace PPDEditor.Mcp
{
    /// <summary>
    /// ツールの引数のパスを、どう使うかです。
    /// </summary>
    internal enum McpPathKind
    {
        /// <summary>ファイルを読む。</summary>
        Read,
        /// <summary>ファイルに書く。</summary>
        WriteFile,
        /// <summary>フォルダーの中に書く（フォルダーの下すべて）。</summary>
        WriteFolder,
        /// <summary>プロジェクトのファイル（.ppdproj）と、隣の同じ名前のフォルダーに書く。</summary>
        WriteProject,
    }

    /// <summary>
    /// ツールの引数にあるパスです。
    /// </summary>
    /// <param name="Name">引数の名前（エラーに出す）。</param>
    /// <param name="Path">パス（null や空のときは調べない）。</param>
    internal sealed record McpPathRequest(string Name, string Path, McpPathKind Kind);

    /// <summary>
    /// ファイルのパスを受け取るツールの引数です。ツールを実行する前に、ここで返したパスを調べて、必要ならユーザーに確かめる。
    /// </summary>
    internal interface IMcpPathArgs
    {
        IEnumerable<McpPathRequest> GetPaths();
    }

    /// <summary>
    /// 読み書きしてよい場所です。
    /// </summary>
    /// <param name="Path">絶対パス。</param>
    /// <param name="Subtree">フォルダーの下すべてか（false はそのパスだけ）。</param>
    /// <param name="Write">書いてもよいか（false は読むだけ）。</param>
    internal sealed record McpAccessRule(string Path, bool Subtree, bool Write);

    /// <summary>
    /// ユーザーに確かめる内容です。
    /// </summary>
    /// <param name="Folder">「フォルダーを常に許可」で許すフォルダー（ドライブのルートなど、勧めないときは null）。</param>
    internal sealed record McpFileAccessRequest(string Tool, string Path, McpPathKind Kind, string Folder);

    internal enum McpFileAccessAnswer
    {
        Deny,
        Allow,
        AllowFolder,
    }

    /// <summary>
    /// MCP のツールが読み書きするファイルの場所を調べます。
    /// </summary>
    /// <remarks>
    /// パスは絶対パスに限り、ネットワークのパス（\\server\share）とデバイスのパス（\\.\、\\?\）は受け付けない。
    /// 許可した場所（開いているプロジェクト、エディターのフォルダー、設定のフォルダー、この起動の間に許したもの）の外は、ユーザーに確かめる。
    /// エディターの設定ファイルには、確かめる設定によらず書かせない（確認を切る設定や、許すフォルダーを書き換えられないように）。
    /// </remarks>
    internal sealed class McpFileAccess
    {
        static readonly TimeSpan DefaultConfirmTimeout = TimeSpan.FromSeconds(60);

        readonly Lock gate = new();
        readonly List<McpAccessRule> grants = [];

        /// <summary>
        /// 動いている MCP のサーバーが使うものです（サーバーが動いていないときとテストでは null で、場所を調べない）。
        /// </summary>
        public static McpFileAccess Current { get; set; }

        /// <summary>
        /// 許可した場所を返します（どのスレッドから呼んでもよい）。
        /// </summary>
        public Func<IReadOnlyList<McpAccessRule>> GetRules { get; init; } = EditorRules;

        /// <summary>
        /// エディターのフォルダーです（設定ファイルを守るのに使う）。
        /// </summary>
        public Func<string> GetAppDir { get; init; } = () => Utility.AppDir;

        /// <summary>
        /// 確かめる設定かです。
        /// </summary>
        public Func<bool> IsConfirmEnabled { get; init; } = () => PPDStaticSetting.McpConfirmFileAccess;

        /// <summary>
        /// ユーザーに確かめます（null のときは確かめずに許す）。
        /// </summary>
        public Func<McpFileAccessRequest, CancellationToken, Task<McpFileAccessAnswer>> Confirm { get; init; }

        /// <summary>
        /// 「フォルダーを常に許可」で、設定にフォルダーを足します。
        /// </summary>
        public Action<string> AddAllowedFolder { get; init; }

        /// <summary>
        /// 確かめるのを待つ時間です（過ぎたら拒否）。
        /// </summary>
        public TimeSpan ConfirmTimeout { get; init; } = DefaultConfirmTimeout;

        /// <summary>
        /// この起動の間に許したものを忘れます（サーバーを止めたとき）。
        /// </summary>
        public void ClearGrants()
        {
            lock (gate)
            {
                grants.Clear();
            }
        }

        #region パス

        /// <summary>
        /// ツールの引数のパスを絶対パスにします。相対パス、ネットワークのパス、デバイスのパスは invalid_argument。
        /// </summary>
        public static string Normalize(string path, string name)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw McpToolException.InvalidArgument(string.Format(McpToolException.Text("McpRequired"), name));
            }
            if (path.Length >= 2 && IsSeparator(path[0]) && IsSeparator(path[1]))
            {
                throw NetworkPath(path);
            }
            if (!Path.IsPathFullyQualified(path))
            {
                throw McpToolException.InvalidArgument(string.Format(McpToolException.Text("McpAbsolutePathRequired"), path), new { path });
            }
            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(path);
            }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
            {
                throw McpToolException.InvalidArgument(string.Format(McpToolException.Text("McpInvalidPath"), path));
            }
            if (fullPath.StartsWith(@"\\", StringComparison.Ordinal))
            {
                throw NetworkPath(path);
            }
            return fullPath;
        }

        private static bool IsSeparator(char c)
        {
            return c == '\\' || c == '/';
        }

        private static McpToolException NetworkPath(string path)
        {
            return McpToolException.InvalidArgument(string.Format(McpToolException.Text("McpNetworkPath"), path), new { path });
        }

        /// <summary>
        /// path が root（subtree のときはその下も）に入るかです。どちらも絶対パス。
        /// </summary>
        public static bool IsUnder(string path, string root, bool subtree)
        {
            var trimmedPath = Path.TrimEndingDirectorySeparator(path);
            var trimmedRoot = Path.TrimEndingDirectorySeparator(root);
            if (string.Equals(trimmedPath, trimmedRoot, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            if (!subtree)
            {
                return false;
            }
            var prefix = trimmedRoot.EndsWith(Path.DirectorySeparatorChar) ? trimmedRoot : trimmedRoot + Path.DirectorySeparatorChar;
            return trimmedPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// 書かせないファイル（エディターの設定）かです。
        /// </summary>
        public static bool IsProtected(string fullPath, string appDir)
        {
            var directory = Path.GetDirectoryName(fullPath);
            if (directory == null || !string.Equals(Path.TrimEndingDirectorySeparator(directory), Path.TrimEndingDirectorySeparator(Path.GetFullPath(appDir)), StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            // 「PPDEditor.ini.」のような末尾の点と空白は、Windows が取り除くので同じファイルになる
            var name = Path.GetFileName(fullPath).TrimEnd('.', ' ');
            return string.Equals(name, Models.EditorSettingsStore.IniFileName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, Models.EditorSettingsStore.ShortcutFileName, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// 読み書きする場所です（プロジェクトは、ファイルと隣のフォルダー）。
        /// </summary>
        private static IEnumerable<(string Path, bool Subtree)> Targets(McpPathRequest request)
        {
            yield return (request.Path, request.Kind == McpPathKind.WriteFolder);
            if (request.Kind == McpPathKind.WriteProject)
            {
                yield return (ProjectFolder(request.Path), true);
            }
        }

        /// <summary>
        /// プロジェクトのファイルの隣にある、同じ名前のフォルダーです。
        /// </summary>
        public static string ProjectFolder(string projectFile)
        {
            return Path.Combine(Path.GetDirectoryName(projectFile) ?? "", Path.GetFileNameWithoutExtension(projectFile));
        }

        /// <summary>
        /// 「フォルダーを常に許可」で勧めるフォルダーです（ドライブのルートは勧めない）。
        /// </summary>
        public static string FolderToAllow(McpPathRequest request)
        {
            var folder = request.Kind == McpPathKind.WriteFolder ? request.Path : Path.GetDirectoryName(request.Path);
            if (string.IsNullOrEmpty(folder) || string.Equals(Path.TrimEndingDirectorySeparator(folder), Path.TrimEndingDirectorySeparator(Path.GetPathRoot(folder) ?? ""), StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            return Path.TrimEndingDirectorySeparator(folder);
        }

        #endregion

        #region 許可した場所

        /// <summary>
        /// エディターで許可している場所です。開いているプロジェクト（ファイルとフォルダー）と設定のフォルダーは読み書きでき、
        /// エディターのフォルダーは読むだけ（Projects、publish、publish_mod は書ける）。
        /// </summary>
        public static IReadOnlyList<McpAccessRule> EditorRules()
        {
            var rules = new List<McpAccessRule>();
            var appDir = Path.GetFullPath(Utility.AppDir);
            rules.Add(new McpAccessRule(appDir, true, false));
            foreach (var folder in new[] { "Projects", "publish", "publish_mod" })
            {
                rules.Add(new McpAccessRule(Path.Combine(appDir, folder), true, true));
            }
            var editor = WindowUtility.Editor;
            if (editor != null && editor.IsProjectLoaded)
            {
                TryAdd(rules, editor.CurrentProjectFilePath, false);
                TryAdd(rules, editor.CurrentProjectDir, true);
            }
            foreach (var folder in PPDStaticSetting.McpAllowedFolders)
            {
                TryAdd(rules, folder, true);
            }
            return rules;
        }

        private static void TryAdd(List<McpAccessRule> rules, string path, bool subtree)
        {
            try
            {
                if (Path.IsPathFullyQualified(path))
                {
                    rules.Add(new McpAccessRule(Path.GetFullPath(path), subtree, true));
                }
            }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
            {
            }
        }

        private bool IsAllowed(string fullPath, bool subtree, bool write, IReadOnlyList<McpAccessRule> rules)
        {
            McpAccessRule[] granted;
            lock (gate)
            {
                granted = [.. grants];
            }
            // フォルダーの下に書くときは、フォルダーの下すべてを許したもの（Subtree）だけを使う
            return rules.Concat(granted).Any(rule => (rule.Write || !write)
                && (subtree ? rule.Subtree && IsUnder(fullPath, rule.Path, true) : IsUnder(fullPath, rule.Path, rule.Subtree)));
        }

        private void Grant(McpPathRequest request)
        {
            lock (gate)
            {
                foreach (var (path, subtree) in Targets(request))
                {
                    grants.Add(new McpAccessRule(path, subtree, request.Kind != McpPathKind.Read));
                }
            }
        }

        #endregion

        #region 調べる

        /// <summary>
        /// ツールを実行する前に、引数のパスを調べます。許可した場所の外はユーザーに確かめ、拒否されたら access_denied。
        /// </summary>
        public static Task CheckAsync(ToolCall call, object args)
        {
            if (args is not IMcpPathArgs pathArgs)
            {
                return Task.CompletedTask;
            }
            var requests = pathArgs.GetPaths().Where(r => !string.IsNullOrWhiteSpace(r.Path)).Select(r => r with { Path = Normalize(r.Path, r.Name) }).ToArray();
            var access = Current;
            if (access == null || requests.Length == 0)
            {
                return Task.CompletedTask;
            }
            return access.CheckAsync(call.Tool.Name, requests, call.CancellationToken);
        }

        /// <summary>
        /// パス（Normalize したもの）を調べます。
        /// </summary>
        public async Task CheckAsync(string tool, IReadOnlyList<McpPathRequest> requests, CancellationToken cancellationToken)
        {
            foreach (var request in requests)
            {
                var write = request.Kind != McpPathKind.Read;
                if (write && Targets(request).Any(t => IsProtected(t.Path, GetAppDir())))
                {
                    throw new McpToolException(ErrorCodes.AccessDenied, string.Format(McpToolException.Text("McpProtectedFile"), request.Path), new { path = request.Path });
                }
                if (!IsConfirmEnabled())
                {
                    continue;
                }
                var rules = GetRules();
                if (Targets(request).All(t => IsAllowed(t.Path, t.Subtree, write, rules)))
                {
                    continue;
                }
                var answer = await AskAsync(new McpFileAccessRequest(tool, request.Path, request.Kind, FolderToAllow(request)), cancellationToken).ConfigureAwait(false);
                McpLog.Write($"file access {tool} {request.Kind} {answer}");
                switch (answer)
                {
                    case McpFileAccessAnswer.Allow:
                        Grant(request);
                        break;
                    case McpFileAccessAnswer.AllowFolder:
                        {
                            var folder = FolderToAllow(request);
                            if (folder != null)
                            {
                                AddAllowedFolder?.Invoke(folder);
                                lock (gate)
                                {
                                    grants.Add(new McpAccessRule(folder, true, true));
                                }
                            }
                            // フォルダーの外にあるもの（プロジェクトの隣のフォルダーなど）も、今回は許す
                            Grant(request);
                            break;
                        }
                    default:
                        throw new McpToolException(ErrorCodes.AccessDenied, string.Format(McpToolException.Text("McpFileAccessDenied"), request.Path), new { path = request.Path });
                }
            }
        }

        private async Task<McpFileAccessAnswer> AskAsync(McpFileAccessRequest request, CancellationToken cancellationToken)
        {
            var confirm = Confirm;
            if (confirm == null)
            {
                return McpFileAccessAnswer.Allow;
            }
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(ConfirmTimeout);
            try
            {
                return await confirm(request, timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // 時間切れは拒否
                return McpFileAccessAnswer.Deny;
            }
        }

        /// <summary>
        /// ツールの中で使うパスが、許可した場所か、確かめて許したものかを調べます（CheckAsync で調べなかったパスを通さないため）。
        /// </summary>
        public static void Ensure(string fullPath)
        {
            var access = Current;
            if (access == null || !access.IsConfirmEnabled())
            {
                return;
            }
            if (!access.IsAllowed(fullPath, false, false, access.GetRules()))
            {
                throw new McpToolException(ErrorCodes.AccessDenied, string.Format(McpToolException.Text("McpFileAccessNotAllowed"), fullPath), new { path = fullPath });
            }
        }

        #endregion
    }
}
