using PPDConfiguration;
using PPDEditor.Forms;
using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using WindowState = System.Windows.WindowState;

namespace PPDEditor
{
    partial class PPDStaticSetting
    {
        static readonly Regex rgb = RgbRegex();
        static readonly Regex argb = ArgbRegex();

        public static WindowState LastWindowState = WindowState.Normal;
        public static Size LastWindowSize = new(800, 600);
        public static Point LastWindowLocation = new(0, 0);
        public static string AuthorName = "";
        public static float MovieLatency;
        public static string langFileISO = "";
        public static bool HideToggleRectangle;
        public static bool HideToggleArrow;
        public static bool FixDockPanel;
        public static bool EnableToChangeMarkTypeAndTime;
        public static float MemoFontSize;
        public static bool ApplyToIniMovieTrimming;
        public static Color CustomCanvasBackColor;
        public static int CanvasSizeIndex;
        public static int CanvasColorIndex;
        public static int[] Moves = new int[8];
        public static int[] Angles = new int[8];

        /// <summary>
        /// MCP のサーバーを動かすかどうか（既定は動かさない）。
        /// </summary>
        public static bool EnableMcpServer;

        /// <summary>
        /// MCP の新しい接続を、ユーザーに確かめるかどうか（既定は確かめる）。
        /// </summary>
        public static bool McpConfirmConnections = true;

        /// <summary>
        /// MCP のツールが、許可した場所（開いているプロジェクト、エディターのフォルダー、<see cref="McpAllowedFolders"/>）の外のファイルを
        /// 読み書きするときに、ユーザーに確かめるかどうか（既定は確かめる）。
        /// </summary>
        public static bool McpConfirmFileAccess = true;

        /// <summary>
        /// MCP のツールが、確かめずに読み書きできるフォルダー（絶対パス）。
        /// </summary>
        public static string[] McpAllowedFolders = [];

        /// <summary>
        /// MCP のログ（%LOCALAPPDATA%\PPDEditor\Logs\mcp.log）を書くかどうか。
        /// </summary>
        public static bool McpLog;

        static PPDStaticSetting()
        {
            var path = Path.Combine(Utility.AppDir, Models.EditorSettingsStore.IniFileName);
            if (!File.Exists(path))
            {
                return;
            }
            Load(File.ReadAllText(path));
        }

        /// <summary>
        /// 設定のファイル（PPDEditor.ini）の内容を読み込みます。
        /// </summary>
        internal static void Load(string text)
        {
            var setting = new SettingReader(text);
            if (setting.ReadString("Maximised") == "1")
            {
                LastWindowState = WindowState.Maximized;
            }
            var size = (setting.ReadString("Size")).Split(',');
            if (size.Length == 2)
            {
                LastWindowSize = new Size(int.Parse(size[0], CultureInfo.InvariantCulture), int.Parse(size[1], CultureInfo.InvariantCulture));
            }
            else
            {
                LastWindowSize = new Size(800, 600);
            }
            var location = (setting.ReadString("Location")).Split(',');
            if (location.Length == 2)
            {
                LastWindowLocation = new Point(int.Parse(location[0], CultureInfo.InvariantCulture), int.Parse(location[1], CultureInfo.InvariantCulture));
            }
            else
            {
                LastWindowLocation = new Point(0, 0);
            }
            AuthorName = setting.ReadString("AuthorName");
            // 保存するときと同じく、言語の設定によらない形式で読む
            MovieLatency = ReadFloat(setting, "MovieLatency", 0);
            langFileISO = setting.ReadString("Language");
            if (langFileISO == "")
            {
                langFileISO = "jp";
            }
            HideToggleRectangle = ReadBoolean(setting, "HideToggleRectangle");
            HideToggleArrow = ReadBoolean(setting, "HideToggleArrow");
            FixDockPanel = ReadBoolean(setting, "FixDockPanel");
            EnableToChangeMarkTypeAndTime = ReadBoolean(setting, "EnableToChangeMarkTypeAndTime");
            ApplyToIniMovieTrimming = ReadBoolean(setting, "ApplyToIniMovieTrimming");
            CustomCanvasBackColor = GetColorFromString(setting.ReadString("CustomCanvasBackColor"), Color.White);
            CanvasSizeIndex = ReadInt(setting, "CanvasSizeIndex", 0);
            CanvasColorIndex = ReadInt(setting, "CanvasColorIndex", 0);
            MemoFontSize = ReadFloat(setting, "MemoFontSize", 10);
            Moves[0] = ReadInt(setting, String.Format("Move{0}", 0), 1);
            Moves[1] = ReadInt(setting, String.Format("Move{0}", 1), 10);
            Moves[2] = ReadInt(setting, String.Format("Move{0}", 2), 5);
            Angles[0] = ReadInt(setting, String.Format("Angle{0}", 0), 0);
            Angles[1] = ReadInt(setting, String.Format("Angle{0}", 1), 10);
            Angles[2] = ReadInt(setting, String.Format("Angle{0}", 2), 15);
            for (int i = 3; i < Moves.Length; i++)
            {
                Moves[i] = ReadInt(setting, String.Format("Move{0}", i), 1);
                Angles[i] = ReadInt(setting, String.Format("Angle{0}", i), 10);
            }
            EnableMcpServer = ReadBoolean(setting, "EnableMcpServer");
            McpConfirmConnections = setting.ReadString("McpConfirmConnections") != "0";
            McpConfirmFileAccess = setting.ReadString("McpConfirmFileAccess") != "0";
            McpAllowedFolders = ParseFolders(setting.ReadString("McpAllowedFolders"));
            McpLog = ReadBoolean(setting, "McpLog");
        }

        /// <summary>
        /// フォルダーの一覧（「|」か改行で区切る）を読みます。絶対パスでないものは飛ばす。
        /// </summary>
        internal static string[] ParseFolders(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return [];
            }
            var folders = new System.Collections.Generic.List<string>();
            foreach (var folder in text.Split(['|', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (Path.IsPathFullyQualified(folder) && !folders.Exists(f => string.Equals(f, folder, StringComparison.OrdinalIgnoreCase)))
                {
                    folders.Add(folder);
                }
            }
            return [.. folders];
        }

        private static int ReadInt(SettingReader setting, string key, int error)
        {
            var val = setting.ReadString(key);
            if (!int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out int ret))
            {
                return error;
            }

            return ret;
        }

        private static float ReadFloat(SettingReader setting, string key, float error)
        {
            var val = setting.ReadString(key);
            if (!float.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out float ret))
            {
                return error;
            }

            return ret;

        }

        private static bool ReadBoolean(SettingReader setting, string key)
        {
            return setting.ReadString(key) == "1";
        }

        private static Color GetColorFromString(string data, Color ErrorColor)
        {
            Color ret = ErrorColor;
            var m = argb.Match(data);
            if (!m.Success)
            {
                m = rgb.Match(data);
            }
            if (m.Success)
            {
                if (m.Groups.Count == 4)
                {
                    ret = Color.FromArgb(int.Parse(m.Groups[1].Captures[0].Value), int.Parse(m.Groups[2].Captures[0].Value), int.Parse(m.Groups[3].Captures[0].Value));
                }
                else if (m.Groups.Count == 5)
                {
                    ret = Color.FromArgb(int.Parse(m.Groups[1].Captures[0].Value), int.Parse(m.Groups[2].Captures[0].Value), int.Parse(m.Groups[3].Captures[0].Value), int.Parse(m.Groups[4].Captures[0].Value));
                }
            }
            return ret;
        }

        [GeneratedRegex("(\\d+)\\s*,\\s*(\\d+)\\s*,\\s*(\\d+)")]
        private static partial Regex RgbRegex();
        [GeneratedRegex("(\\d+)\\s*,\\s*(\\d+)\\s*,\\s*(\\d+)\\s*,\\s*(\\d+)")]
        private static partial Regex ArgbRegex();
    }
}
