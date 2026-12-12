using FlowScriptEngine;
using PPDConfiguration;
using PPDEditor.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json.Serialization;

namespace PPDEditor.Mcp.FlowScript
{
    /// <summary>
    /// スクリプトの種類です。種類によって使えるノードが違う。
    /// </summary>
    internal enum ScriptKind
    {
        /// <summary>エディターのコマンド（Commands）。</summary>
        [JsonStringEnumMemberName("command")]
        Command,

        /// <summary>譜面のスクリプト（Scripts、ゲームで動く）。</summary>
        [JsonStringEnumMemberName("chart")]
        Chart,

        /// <summary>MOD のスクリプト。</summary>
        [JsonStringEnumMemberName("mod")]
        Mod,

        /// <summary>種類で絞らない（Functions など）。</summary>
        [JsonStringEnumMemberName("any")]
        Any,
    }

    /// <summary>
    /// ノードの入力と出力（フローか値）の説明です。
    /// </summary>
    internal sealed class FlowMemberInfo
    {
        public required string Name { get; init; }

        public string Description { get; init; }

        /// <summary>古い名前（ファイルに書かれていても読める）。</summary>
        public string[] Aliases { get; init; } = [];

        /// <summary>値のときの型（フローのときは null）。</summary>
        public Type Type { get; init; }

        public string TypeName { get; init; }
    }

    /// <summary>
    /// ノードの種類の説明です。
    /// </summary>
    internal sealed class FlowNodeInfo
    {
        public required Type Type { get; init; }

        /// <summary>ノードの名前（Repeat.Foreach など）。同じ名前のノードが複数あることがある。</summary>
        public required string Name { get; init; }

        public string FullName
        {
            get { return Type.FullName; }
        }

        /// <summary>ツールで使う名前です。名前が重ならなければ Name、重なれば FullName。</summary>
        public string Id { get; internal set; }

        public string Description { get; init; }

        public string Warning { get; init; }

        /// <summary>このノードを使える種類（Any は含めない）。</summary>
        public required ScriptKind[] Kinds { get; init; }

        /// <summary>フローの入力（メソッド）。</summary>
        public required FlowMemberInfo[] FlowIn { get; init; }

        /// <summary>フローの出力（イベント）。</summary>
        public required FlowMemberInfo[] FlowOut { get; init; }

        /// <summary>値の入力（public な set を持つプロパティ）。</summary>
        public required FlowMemberInfo[] ValuesIn { get; init; }

        /// <summary>値の出力（public な get を持つプロパティ）。</summary>
        public required FlowMemberInfo[] ValuesOut { get; init; }

        public bool IsAvailable(ScriptKind kind)
        {
            return kind == ScriptKind.Any || Kinds.Contains(kind);
        }

        public FlowMemberInfo FindFlowIn(string name) => Find(FlowIn, name);

        public FlowMemberInfo FindFlowOut(string name) => Find(FlowOut, name);

        public FlowMemberInfo FindValueIn(string name) => Find(ValuesIn, name);

        public FlowMemberInfo FindValueOut(string name) => Find(ValuesOut, name);

        private static FlowMemberInfo Find(FlowMemberInfo[] members, string name)
        {
            return members.FirstOrDefault(m => m.Name == name) ?? members.FirstOrDefault(m => m.Aliases.Contains(name));
        }
    }

    /// <summary>
    /// スクリプトで使えるノードの一覧です（FlowScript のライブラリから作る）。
    /// </summary>
    internal sealed class FlowNodeCatalog
    {
        static readonly object editorLock = new();
        static FlowNodeCatalog editor;

        readonly Dictionary<string, FlowNodeInfo> byFullName;
        readonly ILookup<string, FlowNodeInfo> byName;
        readonly Dictionary<string, string> typeAliases;

        public IReadOnlyList<FlowNodeInfo> Nodes { get; }

        private FlowNodeCatalog(List<FlowNodeInfo> nodes, Dictionary<string, string> typeAliases)
        {
            this.typeAliases = typeAliases;
            byName = nodes.ToLookup(n => n.Name, StringComparer.Ordinal);
            foreach (var node in nodes)
            {
                node.Id = byName[node.Name].Count() == 1 ? node.Name : node.FullName;
            }
            Nodes = [.. nodes.OrderBy(n => n.Id, StringComparer.Ordinal)];
            byFullName = nodes.ToDictionary(n => n.FullName, StringComparer.Ordinal);
        }

        /// <summary>
        /// エディターのノードの一覧です（初めて使うときに作る）。
        /// </summary>
        public static FlowNodeCatalog Editor
        {
            get
            {
                lock (editorLock)
                {
                    if (editor == null)
                    {
                        // ノードの型の変換や値の読み方は、ライブラリを読み込んだときに登録される
                        FlowNodeFilters.Register();
                        var directory = Path.Combine(Utility.AppDir, "dlls");
                        var assemblies = new List<Assembly>();
                        if (Directory.Exists(directory))
                        {
                            // エディターと同じく、FlowScriptEngineConsole のほかの DLL を読む（読み込み済みのものは同じものが返る）
                            foreach (var file in Directory.GetFiles(directory, "*.dll"))
                            {
                                if (Path.GetFileNameWithoutExtension(file).Equals("FlowScriptEngineConsole", StringComparison.OrdinalIgnoreCase))
                                {
                                    continue;
                                }
                                try
                                {
                                    assemblies.Add(Assembly.LoadFrom(file));
                                }
                                catch (Exception e) when (e is BadImageFormatException or FileLoadException)
                                {
                                }
                            }
                        }
                        editor = Create(assemblies, ReadEnglishTexts(Path.Combine(Utility.AppDir, "Lang", "lang_FlowScript_en.ini")));
                    }
                    return editor;
                }
            }
        }

        /// <summary>
        /// 英語の説明を読みます（ないときは、ライブラリの説明を使う）。
        /// </summary>
        public static IReadOnlyDictionary<string, string> ReadEnglishTexts(string path)
        {
            if (!File.Exists(path))
            {
                return new Dictionary<string, string>();
            }
            return new SettingReader(File.ReadAllText(path)).Dictionary;
        }

        /// <summary>
        /// ライブラリからノードの一覧を作ります。ライブラリは FlowSourceEnumerator で読み込み済み（型の変換などが登録済み）であること。
        /// </summary>
        public static FlowNodeCatalog Create(IEnumerable<Assembly> assemblies, IReadOnlyDictionary<string, string> texts)
        {
            var nodes = new List<FlowNodeInfo>();
            var aliases = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var assembly in assemblies.Distinct())
            {
                Type[] types;
                try
                {
                    types = assembly.GetTypes();
                }
                catch (ReflectionTypeLoadException e)
                {
                    types = [.. e.Types.Where(t => t != null)];
                }
                foreach (var type in types.Where(t => t.IsClass && t.IsPublic && !t.IsAbstract))
                {
                    if (type.IsSubclassOf(typeof(TypeAliasBase)) && Activator.CreateInstance(type) is TypeAliasBase alias)
                    {
                        foreach (var pair in alias.EnumerateAlias())
                        {
                            aliases.TryAdd(pair.Key.FullName, pair.Value);
                        }
                    }
                }
                foreach (var type in types.Where(t => t.IsClass && t.IsPublic && !t.IsAbstract && t.IsSubclassOf(typeof(FlowSourceObjectBase))))
                {
                    if (type.GetCustomAttributes(false).OfType<IgnoreAttribute>().Any() || type.GetConstructor(Type.EmptyTypes) == null)
                    {
                        continue;
                    }
                    FlowSourceObjectBase source;
                    try
                    {
                        source = (FlowSourceObjectBase)Activator.CreateInstance(type);
                    }
                    catch (Exception e) when (e is TargetInvocationException or MemberAccessException or NotSupportedException)
                    {
                        continue;
                    }
                    nodes.Add(CreateInfo(type, source, texts, aliases));
                }
            }
            return new FlowNodeCatalog(nodes, aliases);
        }

        private static FlowNodeInfo CreateInfo(Type type, FlowSourceObjectBase source, IReadOnlyDictionary<string, string> texts, Dictionary<string, string> aliases)
        {
            string Text(string key, string fallback)
            {
                return !string.IsNullOrEmpty(key) && texts.TryGetValue(key, out var text) && !string.IsNullOrWhiteSpace(text) ? text.Trim() : fallback?.Trim();
            }
            FlowMemberInfo Member<T>(string name, CustomMemberInfo<T> info, Type valueType) where T : MemberInfo
            {
                return new FlowMemberInfo
                {
                    Name = name,
                    Description = Text(info.ToolTipTextKey, info.ToolTipText),
                    Aliases = info.ReplacedNames ?? [],
                    Type = valueType,
                    TypeName = valueType == null ? null : TypeName(valueType, aliases),
                };
            }
            return new FlowNodeInfo
            {
                Type = type,
                Name = source.Name,
                Description = Text(source.ToolTipTextKey, source.ToolTipText),
                Warning = Text(source.WarningKey, source.Warning),
                Kinds = KindsOf(type, source.Name),
                FlowIn = [.. source.InMethodNames.Select((n, i) => Member(n, source.InMethods[i], null))],
                FlowOut = [.. source.OutMethodNames.Select((n, i) => Member(n, source.OutMethods[i], null))],
                ValuesIn = [.. source.InPropertyNames.Select((n, i) => Member(n, source.InProperties[i], source.InProperties[i].MemberInfo.PropertyType))],
                ValuesOut = [.. source.OutPropertyNames.Select((n, i) => Member(n, source.OutProperties[i], source.OutProperties[i].MemberInfo.PropertyType))],
            };
        }

        // エディターの絞り込み（FlowNodeFilters）と同じ決め方にする
        private static ScriptKind[] KindsOf(Type type, string name)
        {
            static bool In(string[] libraries, string fullName) => libraries.Any(l => fullName.StartsWith(l + ".", StringComparison.Ordinal));
            var kinds = new List<ScriptKind>();
            if (In(FlowNodeFilters.CommandLibraries, type.FullName))
            {
                kinds.Add(ScriptKind.Command);
            }
            if (In(FlowNodeFilters.GameLibraries, type.FullName))
            {
                if (!name.StartsWith(FlowNodeFilters.ModNodePrefix, StringComparison.Ordinal))
                {
                    kinds.Add(ScriptKind.Chart);
                }
                kinds.Add(ScriptKind.Mod);
            }
            return [.. kinds];
        }

        /// <summary>
        /// 型の名前を、エディターで表示する短い名前にします（Int32、Vector2、Enumerable など）。
        /// </summary>
        public string TypeName(Type type)
        {
            return TypeName(type, typeAliases);
        }

        private static string TypeName(Type type, Dictionary<string, string> aliases)
        {
            if (type.FullName != null && aliases.TryGetValue(type.FullName, out var alias))
            {
                return alias;
            }
            if (type.IsArray)
            {
                return TypeName(type.GetElementType(), aliases) + "[]";
            }
            if (type.IsGenericType)
            {
                var name = type.Name;
                var tick = name.IndexOf('`');
                if (tick >= 0)
                {
                    name = name[..tick];
                }
                return name + "<" + string.Join(", ", type.GetGenericArguments().Select(t => TypeName(t, aliases))) + ">";
            }
            return type.Name;
        }

        public FlowNodeInfo FindByFullName(string fullName)
        {
            return fullName != null && byFullName.TryGetValue(fullName, out var node) ? node : null;
        }

        /// <summary>
        /// ノードの名前（Id、Name、FullName）から探します。同じ名前のノードが複数あるときは、すべてを返す。
        /// </summary>
        public FlowNodeInfo[] Resolve(string type, ScriptKind kind)
        {
            if (string.IsNullOrWhiteSpace(type))
            {
                return [];
            }
            type = type.Trim();
            if (byFullName.TryGetValue(type, out var exact))
            {
                return [exact];
            }
            var named = byName[type].ToArray();
            if (named.Length > 1)
            {
                // 種類で使えるものが 1 つだけなら、それにする
                var available = named.Where(n => n.IsAvailable(kind)).ToArray();
                if (available.Length > 0)
                {
                    return available;
                }
            }
            return named;
        }

        /// <summary>
        /// 名前が近いノードを探します（見つからなかったときの候補）。
        /// </summary>
        public string[] Suggest(string type, ScriptKind kind, int count = 5)
        {
            if (string.IsNullOrWhiteSpace(type))
            {
                return [];
            }
            var last = type.Split('.').Last();
            return [.. Nodes.Where(n => n.IsAvailable(kind))
                .Select(n => (Node: n, Score: Similarity(type, last, n)))
                .Where(p => p.Score > 0)
                .OrderByDescending(p => p.Score)
                .ThenBy(p => p.Node.Id, StringComparer.Ordinal)
                .Take(count)
                .Select(p => p.Node.Id)];
        }

        private static int Similarity(string type, string last, FlowNodeInfo node)
        {
            var score = 0;
            if (node.Name.EndsWith("." + last, StringComparison.OrdinalIgnoreCase) || node.Name.Equals(last, StringComparison.OrdinalIgnoreCase))
            {
                score += 3;
            }
            if (node.Name.Contains(type, StringComparison.OrdinalIgnoreCase) || node.FullName.Contains(type, StringComparison.OrdinalIgnoreCase))
            {
                score += 2;
            }
            else if (node.Name.Contains(last, StringComparison.OrdinalIgnoreCase))
            {
                score += 1;
            }
            return score;
        }

        /// <summary>
        /// ノードを言葉で探します。すべての言葉が、名前か説明か入出力の名前に含まれるものを返す。
        /// </summary>
        public FlowNodeInfo[] Search(string query, ScriptKind kind)
        {
            var words = (query ?? "").Split([' ', '\t', ',', '　'], StringSplitOptions.RemoveEmptyEntries);
            return [.. Nodes.Where(n => n.IsAvailable(kind))
                .Select(n => (Node: n, Score: Score(n, words)))
                .Where(p => p.Score > 0)
                .OrderByDescending(p => p.Score)
                .ThenBy(p => p.Node.Id, StringComparer.Ordinal)
                .Select(p => p.Node)];
        }

        private static int Score(FlowNodeInfo node, string[] words)
        {
            if (words.Length == 0)
            {
                return 1;
            }
            var total = 0;
            foreach (var word in words)
            {
                int score;
                if (node.Name.Split('.').Any(s => s.Equals(word, StringComparison.OrdinalIgnoreCase)))
                {
                    score = 4;
                }
                else if (node.Name.Contains(word, StringComparison.OrdinalIgnoreCase))
                {
                    score = 3;
                }
                else if (node.Description?.Contains(word, StringComparison.OrdinalIgnoreCase) == true)
                {
                    score = 2;
                }
                else if (node.FlowIn.Concat(node.FlowOut).Concat(node.ValuesIn).Concat(node.ValuesOut)
                    .Any(m => m.Name.Contains(word, StringComparison.OrdinalIgnoreCase) || m.TypeName?.Contains(word, StringComparison.OrdinalIgnoreCase) == true))
                {
                    score = 1;
                }
                else
                {
                    return 0;
                }
                total += score;
            }
            return total;
        }

        /// <summary>
        /// 値を書けるか（値の読み方があるか）と、書き方の例、選べる値を返します。
        /// </summary>
        public static (bool Settable, string Format, string[] Values) ValueFormat(Type type)
        {
            var formatter = TypeFormatterManager.GetFormatter(type);
            if (formatter == null)
            {
                return (false, null, null);
            }
            var values = formatter.AllowedPropertyString;
            var format = formatter.CorrentFormat;
            if (string.IsNullOrEmpty(format) && type == typeof(string))
            {
                format = "any text";
            }
            return (true, string.IsNullOrEmpty(format) ? null : format, values is { Length: > 0 } ? values : null);
        }

        /// <summary>
        /// 値の文字列を、プロパティの型として読めるかを調べます。
        /// </summary>
        public static bool CanParse(Type type, string value)
        {
            var formatter = TypeFormatterManager.GetFormatter(type);
            if (formatter == null || value == null)
            {
                return false;
            }
            // 選ぶ値がある型（Boolean と列挙）は、その中の値だけにする（Boolean は "True" 以外をすべて False と読むので、"true" が黙って False になる）
            var allowed = formatter.AllowedPropertyString;
            if (allowed is { Length: > 0 } && !allowed.Contains(value))
            {
                return false;
            }
            try
            {
                return formatter.Format(value, out _);
            }
            catch (Exception e) when (e is FormatException or OverflowException or ArgumentException)
            {
                return false;
            }
        }

        /// <summary>
        /// 値をつなげるかを調べます（エディターと同じ: 同じ型か、変換できる型）。
        /// </summary>
        public static bool CanConnect(Type from, Type to)
        {
            return from == to || TypeConverterManager.CanConvert(from, to);
        }
    }
}
