using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace PPDEditorMcp
{
    /// <summary>
    /// 起動しているエディターの情報（%LOCALAPPDATA%\PPDEditor\Mcp\instances\&lt;PID&gt;.json）です。
    /// </summary>
    internal sealed record EditorInstance(int Pid, string Pipe, string Project, DateTime LastActive);

    /// <summary>
    /// 接続するエディターを探します。
    /// </summary>
    internal static class EditorInstances
    {
        public static string Directory
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PPDEditor", "Mcp", "instances"); }
        }

        /// <summary>
        /// フォルダーにあるインスタンスのファイルを読みます（読めないものは飛ばす）。
        /// </summary>
        public static List<EditorInstance> Load(string directory)
        {
            var list = new List<EditorInstance>();
            if (!System.IO.Directory.Exists(directory))
            {
                return list;
            }
            foreach (var path in System.IO.Directory.GetFiles(directory, "*.json"))
            {
                try
                {
                    var instance = Parse(File.ReadAllText(path));
                    if (instance != null)
                    {
                        list.Add(instance);
                    }
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
            return list;
        }

        /// <summary>
        /// インスタンスのファイルの中身を読みます（正しくないときは null）。
        /// </summary>
        public static EditorInstance Parse(string json)
        {
            try
            {
                using var document = JsonDocument.Parse(json);
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object
                    || !root.TryGetProperty("pid", out var pid) || !pid.TryGetInt32(out var id)
                    || !root.TryGetProperty("pipe", out var pipe) || pipe.ValueKind != JsonValueKind.String)
                {
                    return null;
                }
                var project = root.TryGetProperty("project", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : "";
                var lastActive = root.TryGetProperty("lastActive", out var a) && a.ValueKind == JsonValueKind.String && a.TryGetDateTime(out var time)
                    ? time.ToUniversalTime()
                    : DateTime.MinValue;
                return new EditorInstance(id, pipe.GetString(), project, lastActive);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        /// <summary>
        /// 接続するエディターを選びます。--pid、--project の順で使い、どちらもなければ最後にアクティブになったものを選ぶ。
        /// </summary>
        /// <param name="isAlive">プロセスが動いているか（残ったファイルを除く）。</param>
        public static EditorInstance Select(IEnumerable<EditorInstance> instances, RelayOptions options, Func<int, bool> isAlive)
        {
            var alive = instances.Where(i => isAlive(i.Pid)).ToArray();
            if (options.Pid != null)
            {
                return alive.FirstOrDefault(i => i.Pid == options.Pid.Value);
            }
            if (!string.IsNullOrEmpty(options.Project))
            {
                var project = FullPath(options.Project);
                return alive.Where(i => string.Equals(FullPath(i.Project), project, StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(i => i.LastActive).FirstOrDefault();
            }
            return alive.OrderByDescending(i => i.LastActive).FirstOrDefault();
        }

        private static string FullPath(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return "";
            }
            try
            {
                return Path.GetFullPath(path);
            }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return path;
            }
        }

        /// <summary>
        /// PPDEditor のプロセスが動いているかです。
        /// </summary>
        public static bool IsEditorAlive(int pid)
        {
            try
            {
                using var process = Process.GetProcessById(pid);
                return !process.HasExited && string.Equals(process.ProcessName, "PPDEditor", StringComparison.OrdinalIgnoreCase);
            }
            catch (ArgumentException)
            {
                return false;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }
    }
}
