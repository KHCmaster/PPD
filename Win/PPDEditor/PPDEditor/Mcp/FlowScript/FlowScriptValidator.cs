using FlowScriptEngine;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace PPDEditor.Mcp.FlowScript
{
    /// <summary>
    /// スクリプトを、実行する前に調べます。
    /// エンジンは、名前の違うフローを黙って無視し、型の合わない値は実行するまで分からないので、ここで見つける。
    /// </summary>
    internal static class FlowScriptValidator
    {
        const string EntryPointName = "Misc.EntryPoint";

        public static void Validate(FlowScriptDocument document, FlowNodeCatalog catalog, ScriptKind kind, FlowScriptIssues issues)
        {
            var sources = new Dictionary<int, (FlowSourceElement Source, FlowNodeInfo Node)>();
            foreach (var source in document.Sources)
            {
                if (sources.ContainsKey(source.Id))
                {
                    issues.Error("duplicate_id", string.Format(CultureInfo.InvariantCulture, "Node id {0} is used twice.", source.Id), source.Id);
                    continue;
                }
                var node = catalog.FindByFullName(source.FullName);
                sources.Add(source.Id, (source, node));
                if (node == null)
                {
                    // 簡単な形から作ったときは、名前のエラーをもう足してある
                    if (!issues.Errors.Any(e => e.Node == source.Id && e.Code is "unknown_type" or "ambiguous_type"))
                    {
                        var suggestions = catalog.Suggest(source.FullName, kind);
                        issues.Error("unknown_type", string.Format(CultureInfo.InvariantCulture, "Unknown node type \"{0}\".{1}", source.FullName,
                            suggestions.Length > 0 ? " Did you mean: " + string.Join(", ", suggestions) + "?" : ""), source.Id);
                    }
                    continue;
                }
                if (!node.IsAvailable(kind))
                {
                    issues.Error("not_available", string.Format(CultureInfo.InvariantCulture, "{0} cannot be used in a {1} script (it is for: {2}).",
                        node.Id, Name(kind), node.Kinds.Length == 0 ? "none" : string.Join(", ", node.Kinds.Select(Name))), source.Id);
                }
                ValidateValues(source, node, issues);
            }

            var scopeIds = new HashSet<int>();
            foreach (var scope in document.Scopes)
            {
                if (!scopeIds.Add(scope.Id))
                {
                    issues.Error("duplicate_id", string.Format(CultureInfo.InvariantCulture, "Scope id {0} is used twice.", scope.Id));
                }
            }
            foreach (var scope in document.Scopes.Where(s => s.ParentId != null && !scopeIds.Contains(s.ParentId.Value)))
            {
                issues.Error("unknown_scope", string.Format(CultureInfo.InvariantCulture, "The parent scope {0} of scope {1} does not exist.", scope.ParentId, scope.Id));
            }
            foreach (var source in document.Sources.Where(s => s.ScopeId != null && !scopeIds.Contains(s.ScopeId.Value)))
            {
                issues.Error("unknown_scope", string.Format(CultureInfo.InvariantCulture, "Scope {0} does not exist.", source.ScopeId), source.Id);
            }

            var connectedInputs = new Dictionary<(int, string), string>();
            var triggered = new HashSet<int>();
            var usedOutputs = new HashSet<int>();
            var seen = new HashSet<FlowElement>();
            foreach (var flow in document.Flows)
            {
                var text = flow.ToString();
                if (!seen.Add(flow))
                {
                    issues.Warning("duplicate_flow", "The same flow is written twice.", flow: text);
                    continue;
                }
                if (!sources.TryGetValue(flow.SrcId, out var src) || !sources.TryGetValue(flow.DestId, out var dest))
                {
                    issues.Error("unknown_node", string.Format(CultureInfo.InvariantCulture, "Node {0} does not exist.", sources.ContainsKey(flow.SrcId) ? flow.DestId : flow.SrcId), flow: text);
                    continue;
                }
                if (src.Node == null || dest.Node == null)
                {
                    continue;
                }
                if (flow.SrcId == flow.DestId)
                {
                    issues.Error("self_flow", "A node cannot be connected to itself.", flow.SrcId, text);
                    continue;
                }
                var valueOut = src.Node.FindValueOut(flow.SrcName);
                var flowOut = valueOut == null ? src.Node.FindFlowOut(flow.SrcName) : null;
                if (valueOut == null && flowOut == null)
                {
                    issues.Error("unknown_member", string.Format(CultureInfo.InvariantCulture, "{0} (node {1}) has no output \"{2}\". Its outputs are: {3}.",
                        src.Node.Id, flow.SrcId, flow.SrcName, Outputs(src.Node)), flow.SrcId, text);
                    continue;
                }
                if (valueOut != null)
                {
                    var valueIn = dest.Node.FindValueIn(flow.DestName);
                    if (valueIn == null)
                    {
                        var hint = dest.Node.FindFlowIn(flow.DestName) != null ? " It is a flow input; connect an event (flow output) to it." : "";
                        issues.Error("unknown_member", string.Format(CultureInfo.InvariantCulture, "{0} (node {1}) has no value input \"{2}\".{3} Its value inputs are: {4}.",
                            dest.Node.Id, flow.DestId, flow.DestName, hint, Names(dest.Node.ValuesIn, true)), flow.DestId, text);
                        continue;
                    }
                    if (!FlowNodeCatalog.CanConnect(valueOut.Type, valueIn.Type))
                    {
                        issues.Error("type_mismatch", string.Format(CultureInfo.InvariantCulture, "{0} ({1}) cannot be converted to {2} ({3}). Put a conversion node between them.",
                            flow.SrcName, valueOut.TypeName, flow.DestName, valueIn.TypeName), flow.DestId, text);
                        continue;
                    }
                    if (connectedInputs.TryGetValue((flow.DestId, valueIn.Name), out var other))
                    {
                        issues.Error("duplicate_input", string.Format(CultureInfo.InvariantCulture, "The value input {0} of node {1} is already connected ({2}). A value input takes one connection.",
                            valueIn.Name, flow.DestId, other), flow.DestId, text);
                        continue;
                    }
                    connectedInputs.Add((flow.DestId, valueIn.Name), text);
                    usedOutputs.Add(flow.SrcId);
                    if (dest.Source.Values.Any(v => v.Key == valueIn.Name || valueIn.Aliases.Contains(v.Key)))
                    {
                        issues.Warning("value_ignored", string.Format(CultureInfo.InvariantCulture, "The value of {0} is not used because the input is connected.", valueIn.Name), flow.DestId, text);
                    }
                }
                else
                {
                    var flowIn = dest.Node.FindFlowIn(flow.DestName);
                    if (flowIn == null)
                    {
                        var hint = dest.Node.FindValueIn(flow.DestName) != null ? " It is a value input; connect a value output to it." : "";
                        issues.Error("unknown_member", string.Format(CultureInfo.InvariantCulture, "{0} (node {1}) has no flow input \"{2}\".{3} Its flow inputs are: {4}.",
                            dest.Node.Id, flow.DestId, flow.DestName, hint, Names(dest.Node.FlowIn, false)), flow.DestId, text);
                        continue;
                    }
                    triggered.Add(flow.DestId);
                }
            }

            foreach (var (id, (source, node)) in sources)
            {
                if (node == null)
                {
                    continue;
                }
                // 動かすためのノード（In などがある）で、何もつながっていなければ動かない
                // （値の出力を使われているノードは、読まれたときに値を返すものがあるので知らせない）
                if (node.FlowIn.Length > 0 && !triggered.Contains(id) && !usedOutputs.Contains(id))
                {
                    issues.Warning("never_runs", string.Format(CultureInfo.InvariantCulture, "{0} (node {1}) has flow inputs ({2}) but nothing triggers them, so it never runs.",
                        node.Id, id, Names(node.FlowIn, false)), id);
                }
            }
            if (kind == ScriptKind.Command && sources.Count > 0 && !sources.Values.Any(s => s.Node?.Name == EntryPointName))
            {
                issues.Warning("no_entry_point", "A command starts from the Start event of a Misc.EntryPoint node, and this script has none.");
            }

            if (issues.Errors.Count == 0)
            {
                // 最後に、エンジンで読んでみる（ここで調べていない理由で読めないとき）
                try
                {
                    using var stream = new MemoryStream(Encoding.UTF8.GetBytes(document.ToXml()));
                    new Engine(TextReader.Null).Load(stream, false);
                }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    issues.Error("engine", "The FlowScript engine cannot load the script: " + Innermost(e).Message);
                }
            }
        }

        private static void ValidateValues(FlowSourceElement source, FlowNodeInfo node, FlowScriptIssues issues)
        {
            var names = new HashSet<string>();
            foreach (var (name, value) in source.Values)
            {
                var input = node.FindValueIn(name);
                if (input == null)
                {
                    issues.Error("unknown_member", string.Format(CultureInfo.InvariantCulture, "{0} (node {1}) has no value input \"{2}\". Its value inputs are: {3}.",
                        node.Id, source.Id, name, Names(node.ValuesIn, true)), source.Id);
                    continue;
                }
                if (!names.Add(input.Name))
                {
                    issues.Warning("duplicate_value", string.Format(CultureInfo.InvariantCulture, "The value of {0} is written twice; the last one is used.", input.Name), source.Id);
                }
                var (settable, format, values) = FlowNodeCatalog.ValueFormat(input.Type);
                if (!settable)
                {
                    issues.Error("not_settable", string.Format(CultureInfo.InvariantCulture, "{0} ({1}) cannot be written as a value. Connect a node that outputs it.",
                        input.Name, input.TypeName), source.Id);
                    continue;
                }
                if (!FlowNodeCatalog.CanParse(input.Type, value))
                {
                    var expected = values != null ? "one of " + string.Join(", ", values) : format != null ? "like \"" + format + "\"" : "a " + input.TypeName;
                    issues.Error("invalid_value", string.Format(CultureInfo.InvariantCulture, "\"{0}\" is not a valid {1} for {2}. Write {3}.",
                        value, input.TypeName, input.Name, expected), source.Id);
                }
            }
        }

        private static string Outputs(FlowNodeInfo node)
        {
            var flows = Names(node.FlowOut, false);
            var values = Names(node.ValuesOut, true);
            return "flow: " + flows + "; value: " + values;
        }

        private static string Names(FlowMemberInfo[] members, bool withType)
        {
            if (members.Length == 0)
            {
                return "(none)";
            }
            return string.Join(", ", members.Select(m => withType ? m.Name + ":" + m.TypeName : m.Name));
        }

        public static string Name(ScriptKind kind)
        {
            return kind switch
            {
                ScriptKind.Command => "command",
                ScriptKind.Chart => "chart",
                ScriptKind.Mod => "mod",
                _ => "any",
            };
        }

        private static Exception Innermost(Exception e)
        {
            while (e.InnerException != null)
            {
                e = e.InnerException;
            }
            return e;
        }
    }
}
