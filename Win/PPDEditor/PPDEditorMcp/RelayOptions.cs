using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace PPDEditorMcp
{
    /// <summary>
    /// 中継の引数です。
    /// </summary>
    internal sealed class RelayOptions
    {
        public const string Usage = """
            Usage: PPDEditorMcp [--pid <PID>] [--project <path.ppdproj>] [--launch] [--toolsets <name,...>]

              --pid <PID>             Connect to the PPDEditor with this process ID.
              --project <path>        Connect to the PPDEditor that has this project open.
              --launch                Start PPDEditor with -mcp when no editor is running.
              --toolsets <name,...>   Expose only these toolsets (core, chart, project, scripting, app, jobs).
            """;

        /// <summary>
        /// 接続するエディターのプロセスの ID です。
        /// </summary>
        public int? Pid { get; private set; }

        /// <summary>
        /// 接続するエディターが開いているプロジェクトのパスです。
        /// </summary>
        public string Project { get; private set; }

        /// <summary>
        /// エディターが起動していなければ起動するかです。
        /// </summary>
        public bool Launch { get; private set; }

        /// <summary>
        /// 公開する toolset です（空のときはすべて）。
        /// </summary>
        public IReadOnlyList<string> Toolsets { get; private set; } = [];

        public bool ShowHelp { get; private set; }

        /// <summary>
        /// 引数を読みます。
        /// </summary>
        /// <exception cref="ArgumentException">引数が正しくないとき。</exception>
        public static RelayOptions Parse(IReadOnlyList<string> args)
        {
            var options = new RelayOptions();
            for (int i = 0; i < args.Count; i++)
            {
                var arg = args[i];
                switch (arg)
                {
                    case "--pid":
                        if (!int.TryParse(Value(args, ref i, arg), NumberStyles.None, CultureInfo.InvariantCulture, out var pid) || pid <= 0)
                        {
                            throw new ArgumentException($"--pid needs a process ID: {args[i]}");
                        }
                        options.Pid = pid;
                        break;
                    case "--project":
                        options.Project = Value(args, ref i, arg);
                        break;
                    case "--launch":
                        options.Launch = true;
                        break;
                    case "--toolsets":
                        options.Toolsets = [.. Value(args, ref i, arg).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.Ordinal)];
                        break;
                    case "-h":
                    case "--help":
                        options.ShowHelp = true;
                        break;
                    default:
                        throw new ArgumentException($"Unknown argument: {arg}");
                }
            }
            return options;
        }

        private static string Value(IReadOnlyList<string> args, ref int index, string name)
        {
            if (index + 1 >= args.Count)
            {
                throw new ArgumentException($"{name} needs a value.");
            }
            index++;
            return args[index];
        }
    }
}
