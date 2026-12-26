using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace PPDEditor.Mcp.FlowScript
{
    /// <summary>
    /// スクリプトの問題です（code は機械で読む名前、message はモデルが読む英語の説明）。
    /// </summary>
    internal sealed class FlowScriptIssue
    {
        public required string Code { get; init; }

        /// <summary>問題のあるノードの ID。</summary>
        public int? Node { get; init; }

        /// <summary>問題のあるフロー（"1.Start -> 2.In" の形）。</summary>
        public string Flow { get; init; }

        public required string Message { get; init; }
    }

    /// <summary>
    /// 問題の一覧です。
    /// </summary>
    internal sealed class FlowScriptIssues
    {
        public List<FlowScriptIssue> Errors { get; } = [];

        public List<FlowScriptIssue> Warnings { get; } = [];

        public void Error(string code, string message, int? node = null, string flow = null)
        {
            Errors.Add(new FlowScriptIssue { Code = code, Message = message, Node = node, Flow = flow });
        }

        public void Warning(string code, string message, int? node = null, string flow = null)
        {
            Warnings.Add(new FlowScriptIssue { Code = code, Message = message, Node = node, Flow = flow });
        }
    }

    internal sealed class FlowSourceElement
    {
        public int Id { get; set; }

        public string FullName { get; set; }

        public double? X { get; set; }

        public double? Y { get; set; }

        public bool ShowAll { get; set; }

        public int? ScopeId { get; set; }

        /// <summary>ノードに付けたコメント。</summary>
        public string Comment { get; set; }

        /// <summary>値の入力に書いた値（書いた順）。</summary>
        public List<KeyValuePair<string, string>> Values { get; } = [];
    }

    internal sealed record FlowElement(int SrcId, string SrcName, int DestId, string DestName)
    {
        public override string ToString()
        {
            return string.Format(CultureInfo.InvariantCulture, "{0}.{1} -> {2}.{3}", SrcId, SrcName, DestId, DestName);
        }
    }

    internal sealed class FlowCommentElement
    {
        public double? X { get; set; }

        public double? Y { get; set; }

        public string Text { get; set; }

        public int? ScopeId { get; set; }
    }

    internal sealed class FlowScopeElement
    {
        public int Id { get; set; }

        public double? X { get; set; }

        public double? Y { get; set; }

        public string Color { get; set; }

        public int? ParentId { get; set; }
    }

    /// <summary>
    /// FlowScript のファイル（.fsml）の中身です。エディターと同じ形で読み書きする。
    /// </summary>
    internal sealed class FlowScriptDocument
    {
        internal int Version { get; set; } = FlowScriptEngine.ScriptVersion.Current;

        const double ColumnWidth = 320;
        const double RowGap = 40;
        const double ItemHeight = 20;
        static readonly string[] ScopeColors = ["#8FBCE6", "#A8D8A8", "#F2C58C", "#D8A8D8", "#E6E68F", "#8FE6D8"];

        public List<FlowSourceElement> Sources { get; } = [];

        public List<FlowElement> Flows { get; } = [];

        public List<FlowCommentElement> Comments { get; } = [];

        public List<FlowScopeElement> Scopes { get; } = [];

        /// <summary>
        /// XML を読みます。読めない部分は issues にエラーを足し、読める部分だけを返す。
        /// </summary>
        public static FlowScriptDocument Parse(string xml, FlowScriptIssues issues)
        {
            XDocument document;
            try
            {
                document = XDocument.Parse(xml);
            }
            catch (XmlException e)
            {
                issues.Error("xml", string.Format(CultureInfo.InvariantCulture, "The XML cannot be read (line {0}, position {1}): {2}", e.LineNumber, e.LinePosition, e.Message));
                return null;
            }
            var root = document.Root;
            if (root?.Name.LocalName != "Root" || root.Element("Sources") == null)
            {
                issues.Error("xml", "A FlowScript document is <Root><Sources>...</Sources><Flows>...</Flows><Comments/><Scopes/></Root>.");
                return null;
            }
            var result = new FlowScriptDocument();
            try
            {
                result.Version = FlowScriptEngine.ScriptVersion.Parse((string)root.Attribute(FlowScriptEngine.ScriptVersion.AttributeName));
            }
            catch (System.IO.InvalidDataException ex)
            {
                issues.Error("script_version", ex.Message);
                return null;
            }
            foreach (var element in root.Element("Sources").Elements("Source"))
            {
                var fullName = (string)element.Attribute("FullName") ?? (string)element.Attribute("Name");
                if (!TryInt(element.Attribute("ID"), out var id))
                {
                    issues.Error("invalid_id", "Each <Source> needs an integer ID attribute. " + Describe(element));
                    continue;
                }
                if (string.IsNullOrWhiteSpace(fullName))
                {
                    issues.Error("unknown_type", "The <Source> has no FullName attribute.", id);
                    continue;
                }
                var source = new FlowSourceElement
                {
                    Id = id,
                    FullName = fullName.Trim(),
                    X = Double(element.Attribute("X")),
                    Y = Double(element.Attribute("Y")),
                    ShowAll = string.Equals((string)element.Attribute("ShowAll"), "True", StringComparison.OrdinalIgnoreCase),
                    ScopeId = TryInt(element.Attribute("ScopeID"), out var scope) && scope >= 0 ? scope : null,
                    Comment = (string)element.Element("Comment")?.Attribute("Text"),
                };
                foreach (var value in element.Elements("Value"))
                {
                    var name = (string)value.Attribute("Name");
                    if (string.IsNullOrEmpty(name))
                    {
                        issues.Error("invalid_value", "A <Value> needs a Name attribute.", id);
                        continue;
                    }
                    source.Values.Add(new(name, (string)value.Attribute("Value") ?? ""));
                }
                result.Sources.Add(source);
            }
            foreach (var element in root.Element("Flows")?.Elements("Flow") ?? [])
            {
                string srcName = (string)element.Attribute("SrcName"), destName = (string)element.Attribute("DestName");
                if (!TryInt(element.Attribute("SrcID"), out var srcId) || !TryInt(element.Attribute("DestID"), out var destId)
                    || string.IsNullOrEmpty(srcName) || string.IsNullOrEmpty(destName))
                {
                    issues.Error("flow_syntax", "Each <Flow> needs SrcID, SrcName, DestID and DestName. " + Describe(element));
                    continue;
                }
                result.Flows.Add(new FlowElement(srcId, srcName, destId, destName));
            }
            foreach (var element in root.Element("Comments")?.Elements("Comment") ?? [])
            {
                result.Comments.Add(new FlowCommentElement
                {
                    X = Double(element.Attribute("X")),
                    Y = Double(element.Attribute("Y")),
                    Text = (string)element.Attribute("Text") ?? "",
                    ScopeId = TryInt(element.Attribute("ScopeID"), out var scope) && scope >= 0 ? scope : null,
                });
            }
            foreach (var element in root.Element("Scopes")?.Elements("Scope") ?? [])
            {
                if (!TryInt(element.Attribute("ID"), out var id))
                {
                    issues.Error("invalid_id", "Each <Scope> needs an integer ID attribute.");
                    continue;
                }
                result.Scopes.Add(new FlowScopeElement
                {
                    Id = id,
                    X = Double(element.Attribute("X")),
                    Y = Double(element.Attribute("Y")),
                    Color = (string)element.Attribute("Color"),
                    ParentId = TryInt(element.Attribute("ScopeID"), out var parent) && parent >= 0 ? parent : null,
                });
            }
            return result;
        }

        private static string Describe(XElement element)
        {
            var text = element.ToString(SaveOptions.DisableFormatting);
            return text.Length > 200 ? text[..200] + "..." : text;
        }

        private static bool TryInt(XAttribute attribute, out int value)
        {
            value = 0;
            return attribute != null && int.TryParse(attribute.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
        }

        private static double? Double(XAttribute attribute)
        {
            return attribute != null && double.TryParse(attribute.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;
        }

        /// <summary>
        /// 位置のないノード、コメント、スコープに位置を付けます（フローの向きに左から右へ並べる）。
        /// </summary>
        public void Layout(FlowNodeCatalog catalog)
        {
            var placed = Sources.Where(s => s.X != null && s.Y != null).ToArray();
            var unplaced = Sources.Where(s => s.X == null || s.Y == null).ToArray();
            double baseX = 0, baseY = 0;
            if (placed.Length > 0)
            {
                // 置いてあるノードの下に並べる
                baseX = placed.Min(s => s.X.Value);
                baseY = placed.Max(s => s.Y.Value) + 300;
            }
            if (unplaced.Length > 0)
            {
                var rank = Sources.ToDictionary(s => s.Id, s => 0);
                var ids = rank.Keys.ToHashSet();
                var flows = Flows.Where(f => f.SrcId != f.DestId && ids.Contains(f.SrcId) && ids.Contains(f.DestId)).ToArray();
                // 長い道の段にする（ループがあっても、ノードの数で止まる）
                for (int i = 0; i < Sources.Count; i++)
                {
                    var changed = false;
                    foreach (var flow in flows)
                    {
                        var next = Math.Min(rank[flow.SrcId] + 1, Sources.Count);
                        if (rank[flow.DestId] < next)
                        {
                            rank[flow.DestId] = next;
                            changed = true;
                        }
                    }
                    if (!changed)
                    {
                        break;
                    }
                }
                foreach (var column in unplaced.GroupBy(s => rank[s.Id]).OrderBy(g => g.Key))
                {
                    var y = baseY;
                    foreach (var source in column.OrderBy(s => s.Id))
                    {
                        source.X = baseX + column.Key * ColumnWidth;
                        source.Y = y;
                        y += Height(catalog?.FindByFullName(source.FullName)) + RowGap;
                    }
                }
            }
            var commentY = (Sources.Count > 0 ? Sources.Min(s => s.Y.Value) : 0) - 120;
            foreach (var comment in Comments.Where(c => c.X == null || c.Y == null))
            {
                comment.X = Sources.Count > 0 ? Sources.Min(s => s.X.Value) : 0;
                comment.Y = commentY;
                commentY -= 80;
            }
            for (int i = 0; i < Scopes.Count; i++)
            {
                var scope = Scopes[i];
                scope.Color ??= ScopeColors[i % ScopeColors.Length];
                if (scope.X == null || scope.Y == null)
                {
                    var members = Sources.Where(s => s.ScopeId == scope.Id).ToArray();
                    scope.X = members.Length > 0 ? members.Min(s => s.X.Value) - 40 : 0;
                    scope.Y = members.Length > 0 ? members.Min(s => s.Y.Value) - 40 : 0;
                }
            }
        }

        private static double Height(FlowNodeInfo node)
        {
            if (node == null)
            {
                return 120;
            }
            var rows = Math.Max(node.FlowIn.Length + node.ValuesIn.Length, node.FlowOut.Length + node.ValuesOut.Length);
            return 40 + rows * ItemHeight;
        }

        /// <summary>
        /// エディターが保存するのと同じ形（宣言なし、2 文字の字下げ、CRLF、BOM なし）の XML にします。
        /// </summary>
        public string ToXml()
        {
            var root = new XElement("Root",
                new XAttribute(FlowScriptEngine.ScriptVersion.AttributeName, Version),
                new XElement("Sources", Sources.Select(SourceElement)),
                new XElement("Flows", Flows.Select(f => new XElement("Flow",
                    new XAttribute("SrcID", Int(f.SrcId)),
                    new XAttribute("SrcName", f.SrcName),
                    new XAttribute("DestID", Int(f.DestId)),
                    new XAttribute("DestName", f.DestName)))),
                new XElement("Comments", Comments.Select(c => Optional(new XElement("Comment",
                    new XAttribute("X", Number(c.X)),
                    new XAttribute("Y", Number(c.Y)),
                    new XAttribute("Text", c.Text ?? "")), "ScopeID", c.ScopeId))),
                new XElement("Scopes", Scopes.Select(s => Optional(new XElement("Scope",
                    new XAttribute("ID", Int(s.Id)),
                    new XAttribute("X", Number(s.X)),
                    new XAttribute("Y", Number(s.Y)),
                    new XAttribute("Color", s.Color ?? ScopeColors[0])), "ScopeID", s.ParentId))));
            var settings = new XmlWriterSettings
            {
                Indent = true,
                IndentChars = "  ",
                NewLineChars = "\r\n",
                OmitXmlDeclaration = true,
                Encoding = new UTF8Encoding(false),
            };
            using var writer = new StringWriter(CultureInfo.InvariantCulture);
            using (var xml = XmlWriter.Create(writer, settings))
            {
                root.WriteTo(xml);
            }
            return writer.ToString();
        }

        private static XElement SourceElement(FlowSourceElement source)
        {
            var element = new XElement("Source",
                new XAttribute("Name", source.FullName),
                new XAttribute("FullName", source.FullName),
                new XAttribute("ID", Int(source.Id)),
                new XAttribute("ShowAll", source.ShowAll ? "True" : "False"),
                new XAttribute("X", Number(source.X)),
                new XAttribute("Y", Number(source.Y)));
            Optional(element, "ScopeID", source.ScopeId);
            if (source.Comment != null)
            {
                element.Add(new XElement("Comment", new XAttribute("Text", source.Comment)));
            }
            foreach (var value in source.Values)
            {
                element.Add(new XElement("Value", new XAttribute("Name", value.Key), new XAttribute("Value", value.Value)));
            }
            return element;
        }

        private static XElement Optional(XElement element, string name, int? value)
        {
            if (value != null)
            {
                element.Add(new XAttribute(name, Int(value.Value)));
            }
            return element;
        }

        private static string Int(int value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }

        private static string Number(double? value)
        {
            return (value ?? 0).ToString(CultureInfo.InvariantCulture);
        }
    }
}
