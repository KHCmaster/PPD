using System;
using System.IO;
using System.Threading;

namespace PPDEditor.Mcp
{
    /// <summary>
    /// MCP のログ（%LOCALAPPDATA%\PPDEditor\Logs\mcp.log）です。設定で有効にしたときだけ書きます。
    /// </summary>
    /// <remarks>
    /// 書くのはメソッド、ツールの名前、かかった時間、エラーのコードだけで、引数の中身（歌詞やパス）は書かない。
    /// </remarks>
    internal static class McpLog
    {
        static readonly Lock gate = new();

        /// <summary>
        /// 書くかどうかです。
        /// </summary>
        public static bool Enabled { get; set; }

        public static string FilePath
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PPDEditor", "Logs", "mcp.log"); }
        }

        public static void Write(string text)
        {
            if (!Enabled)
            {
                return;
            }
            try
            {
                lock (gate)
                {
                    var path = FilePath;
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {text}{Environment.NewLine}");
                }
            }
            catch (IOException)
            {
                // ログを書けなくても、処理は続ける
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
