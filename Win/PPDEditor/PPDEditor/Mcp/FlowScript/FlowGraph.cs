using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PPDEditor.Mcp.FlowScript
{
    /// <summary>
    /// スクリプトを、位置のない簡単な形で表します（モデルが読み書きしやすいように）。
    /// </summary>
    internal sealed class FlowGraph
    {
        [Description("The nodes. Each needs a unique positive integer id and a node type from scripts_search_nodes.")]
        public FlowGraphNode[] Nodes { get; set; }

        [Description("Connections as \"<id>.<output> -> <id>.<input>\", e.g. \"1.Start -> 3.In\" (flow: event to method) or \"2.All -> 3.Enumerable\" (value: output to input).")]
        public string[] Flows { get; set; }

        [Description("Free comments shown in the editor.")]
        public FlowGraphComment[] Comments { get; set; }

        [Description("Scopes (variable scopes for Scope.* nodes). Usually not needed.")]
        public FlowGraphScope[] Scopes { get; set; }
    }

    internal sealed class FlowGraphNode
    {
        public int Id { get; set; }

        [Description("Node type: the id from scripts_search_nodes, e.g. \"Repeat.Foreach\" or \"PPDEditor.Mark.SetPosition\".")]
        public string Type { get; set; }

        [Description("Fixed values of value inputs that are not connected, by input name, e.g. {\"Value\": \"Hello\", \"Position\": \"X:400 Y:225\"}. Numbers and booleans may be JSON values.")]
        public Dictionary<string, JsonElement> Values { get; set; }

        [Description("A comment attached to the node.")]
        public string Comment { get; set; }

        [Description("Id of the scope the node belongs to.")]
        public int? Scope { get; set; }
    }

    internal sealed class FlowGraphComment
    {
        public string Text { get; set; }

        public int? Scope { get; set; }
    }

    internal sealed class FlowGraphScope
    {
        public int Id { get; set; }

        [Description("Id of the parent scope.")]
        public int? Parent { get; set; }
    }

    /// <summary>
    /// 簡単な形と、ファイルの形を変換します。
    /// </summary>
    internal static partial class FlowGraphConverter
    {
        /// <summary>
        /// ファイルの中身を簡単な形にします。
        /// </summary>
        public static FlowGraph ToGraph(FlowScriptDocument document, FlowNodeCatalog catalog)
        {
            return new FlowGraph
            {
                Nodes = [.. document.Sources.Select(s => new FlowGraphNode
                {
                    Id = s.Id,
                    Type = catalog.FindByFullName(s.FullName)?.Id ?? s.FullName,
                    Values = s.Values.Count == 0 ? null : s.Values.GroupBy(v => v.Key).ToDictionary(g => g.Key, g => JsonSerializer.SerializeToElement(g.Last().Value)),
                    Comment = s.Comment,
                    Scope = s.ScopeId,
                })],
                Flows = [.. document.Flows.Select(f => f.ToString())],
                Comments = document.Comments.Count == 0 ? null : [.. document.Comments.Select(c => new FlowGraphComment { Text = c.Text, Scope = c.ScopeId })],
                Scopes = document.Scopes.Count == 0 ? null : [.. document.Scopes.Select(s => new FlowGraphScope { Id = s.Id, Parent = s.ParentId })],
            };
        }

        /// <summary>
        /// 簡単な形をファイルの中身にします。前の中身（previous）があれば、同じ ID で同じ種類のノードは位置をそのままにする。
        /// 書けない部分は issues にエラーを足す。
        /// </summary>
        public static FlowScriptDocument ToDocument(FlowGraph graph, FlowNodeCatalog catalog, ScriptKind kind, FlowScriptDocument previous, FlowScriptIssues issues)
        {
            var document = new FlowScriptDocument { Version = previous?.Version ?? FlowScriptEngine.ScriptVersion.Current };
            var nodes = graph.Nodes ?? [];
            var ids = new HashSet<int>();
            var maxId = nodes.Length == 0 ? 0 : nodes.Max(n => n.Id);
            // スコープの ID はノードの ID と重ならないようにする（エディターは同じ番号の列で ID を付ける）
            var scopeIds = new Dictionary<int, int>();
            foreach (var scope in graph.Scopes ?? [])
            {
                if (!scopeIds.TryAdd(scope.Id, maxId + scopeIds.Count + 1))
                {
                    issues.Error("duplicate_id", string.Format(CultureInfo.InvariantCulture, "Scope id {0} is used twice.", scope.Id));
                }
            }
            int? MapScope(int? id, int? node)
            {
                if (id == null)
                {
                    return null;
                }
                if (scopeIds.TryGetValue(id.Value, out var mapped))
                {
                    return mapped;
                }
                issues.Error("unknown_scope", string.Format(CultureInfo.InvariantCulture, "Scope {0} is not in scopes.", id), node);
                return null;
            }
            foreach (var scope in graph.Scopes ?? [])
            {
                if (scopeIds.TryGetValue(scope.Id, out var mapped) && document.Scopes.All(s => s.Id != mapped))
                {
                    document.Scopes.Add(new FlowScopeElement { Id = mapped, ParentId = MapScope(scope.Parent, null) });
                }
            }
            var flows = (graph.Flows ?? []).Select(ParseFlow).Where(f => f != null).ToArray();
            foreach (var node in nodes)
            {
                if (node.Id <= 0)
                {
                    issues.Error("invalid_id", "Node ids must be positive integers.", node.Id);
                    continue;
                }
                if (!ids.Add(node.Id))
                {
                    issues.Error("duplicate_id", string.Format(CultureInfo.InvariantCulture, "Node id {0} is used twice.", node.Id), node.Id);
                    continue;
                }
                // 使っている入出力の名前（同じ名前のノードから選ぶのに使う）
                var used = (node.Values?.Keys ?? Enumerable.Empty<string>())
                    .Concat(flows.Where(f => f.DestId == node.Id).Select(f => f.DestName))
                    .Concat(flows.Where(f => f.SrcId == node.Id).Select(f => f.SrcName))
                    .Distinct().ToArray();
                var fullName = ResolveType(node, used, catalog, kind, issues);
                var source = new FlowSourceElement
                {
                    Id = node.Id,
                    FullName = fullName ?? node.Type ?? "",
                    Comment = string.IsNullOrEmpty(node.Comment) ? null : node.Comment,
                    ScopeId = MapScope(node.Scope, node.Id),
                };
                foreach (var pair in node.Values ?? [])
                {
                    if (ValueText(pair.Value) is string text)
                    {
                        source.Values.Add(new(pair.Key, text));
                    }
                }
                var old = previous?.Sources.FirstOrDefault(s => s.Id == node.Id && s.FullName == source.FullName);
                if (old != null)
                {
                    source.X = old.X;
                    source.Y = old.Y;
                    source.ShowAll = old.ShowAll;
                }
                document.Sources.Add(source);
            }
            foreach (var flow in graph.Flows ?? [])
            {
                if (ParseFlow(flow) is FlowElement element)
                {
                    document.Flows.Add(element);
                }
                else
                {
                    issues.Error("flow_syntax", "Write a flow as \"<id>.<output> -> <id>.<input>\", e.g. \"1.Start -> 3.In\".", flow: flow);
                }
            }
            foreach (var comment in graph.Comments ?? [])
            {
                document.Comments.Add(new FlowCommentElement { Text = comment.Text ?? "", ScopeId = MapScope(comment.Scope, null) });
            }
            // 前の中身にあったコメントとスコープの位置を、順番で引き継ぐ
            if (previous != null)
            {
                for (int i = 0; i < Math.Min(previous.Comments.Count, document.Comments.Count); i++)
                {
                    document.Comments[i].X = previous.Comments[i].X;
                    document.Comments[i].Y = previous.Comments[i].Y;
                }
            }
            return document;
        }

        private static string ResolveType(FlowGraphNode node, string[] used, FlowNodeCatalog catalog, ScriptKind kind, FlowScriptIssues issues)
        {
            var found = catalog.Resolve(node.Type, kind);
            if (found.Length == 1)
            {
                return found[0].FullName;
            }
            if (found.Length > 1)
            {
                // 同じ名前のノード（PPDEditor.MessageBox.Show など）は、使っている入出力をすべて持つもののうち、入力が最も少ないものにする
                var fitting = found.Where(n => used.All(name => n.FindFlowIn(name) != null || n.FindFlowOut(name) != null || n.FindValueIn(name) != null || n.FindValueOut(name) != null)).ToArray();
                if (fitting.Length > 0)
                {
                    var fewest = fitting.Min(n => n.ValuesIn.Length);
                    var chosen = fitting.Where(n => n.ValuesIn.Length == fewest).ToArray();
                    if (chosen.Length == 1)
                    {
                        return chosen[0].FullName;
                    }
                }
            }
            if (found.Length == 0)
            {
                var suggestions = catalog.Suggest(node.Type, kind);
                issues.Error("unknown_type", string.Format(CultureInfo.InvariantCulture, "Unknown node type \"{0}\".{1}", node.Type,
                    suggestions.Length > 0 ? " Did you mean: " + string.Join(", ", suggestions) + "?" : " Use scripts_search_nodes to find node types."), node.Id);
                return null;
            }
            issues.Error("ambiguous_type", string.Format(CultureInfo.InvariantCulture, "Several node types are named \"{0}\". Use one of these ids: {1}", node.Type,
                string.Join("; ", found.Select(n => n.Id + " (in: " + string.Join(", ", n.ValuesIn.Select(v => v.Name + ":" + v.TypeName)) + ")"))), node.Id);
            return null;
        }

        /// <summary>
        /// 値を、ノードが読む文字列にします（true は "True"、{"X":1,"Y":2} は "X:1 Y:2"）。
        /// </summary>
        public static string ValueText(JsonElement value)
        {
            return value.ValueKind switch
            {
                JsonValueKind.String => value.GetString(),
                JsonValueKind.Number => value.GetRawText(),
                JsonValueKind.True => "True",
                JsonValueKind.False => "False",
                JsonValueKind.Null or JsonValueKind.Undefined => null,
                JsonValueKind.Object => string.Join(" ", value.EnumerateObject().Select(p => p.Name + ":" + (ValueText(p.Value) ?? ""))),
                _ => value.GetRawText(),
            };
        }

        /// <summary>
        /// "1.Start -> 3.In" を読みます。読めないときは null。
        /// </summary>
        public static FlowElement ParseFlow(string text)
        {
            var match = FlowRegex().Match(text ?? "");
            if (!match.Success)
            {
                return null;
            }
            return new FlowElement(
                int.Parse(match.Groups["src"].Value, CultureInfo.InvariantCulture), match.Groups["srcName"].Value,
                int.Parse(match.Groups["dest"].Value, CultureInfo.InvariantCulture), match.Groups["destName"].Value);
        }

        [GeneratedRegex(@"^\s*(?<src>\d+)\s*\.\s*(?<srcName>[A-Za-z_][A-Za-z0-9_]*)\s*-+>\s*(?<dest>\d+)\s*\.\s*(?<destName>[A-Za-z_][A-Za-z0-9_]*)\s*$")]
        private static partial Regex FlowRegex();
    }
}
