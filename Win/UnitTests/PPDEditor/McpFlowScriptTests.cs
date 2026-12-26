using FlowScriptEngine;
using PPDEditor.Mcp;
using PPDEditor.Mcp.FlowScript;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using Xunit;

namespace UnitTests.PPDEditor
{
    /// <summary>
    /// MCP の FlowScript の支援（ノードの一覧、簡単な形、検証、説明）のテストです。
    /// </summary>
    public partial class McpFlowScriptTests
    {
        static readonly Lock catalogLock = new();
        static FlowNodeCatalog catalog;

        // エディターが dlls から読むライブラリ（テストの出力フォルダーにある）
        static readonly string[] libraries =
        [
            "FlowScriptEngineBasic", "FlowScriptEngineBasicExtension", "FlowScriptEngineData", "FlowScriptEngineSlimDX",
            "FlowScriptEnginePPD", "FlowScriptEnginePPDEditor",
        ];

        internal static FlowNodeCatalog Catalog
        {
            get
            {
                lock (catalogLock)
                {
                    if (catalog == null)
                    {
                        var assemblies = new List<Assembly>();
                        foreach (var name in libraries)
                        {
                            var path = Path.Combine(AppContext.BaseDirectory, name + ".dll");
                            // 型の変換と値の読み方を登録する
                            _ = FlowSourceEnumerator.EnumerateFromFile(path, [typeof(FlowSourceObjectBase)]).ToList();
                            assemblies.Add(Assembly.LoadFrom(path));
                        }
                        catalog = FlowNodeCatalog.Create(assemblies, new Dictionary<string, string>());
                    }
                    return catalog;
                }
            }
        }

        private static FlowGraph Graph(string json)
        {
            return JsonSerializer.Deserialize<FlowGraph>(json, McpJson.ArgumentOptions);
        }

        private static (FlowScriptDocument Document, FlowScriptIssues Issues) Check(string json, ScriptKind kind)
        {
            var issues = new FlowScriptIssues();
            var document = FlowGraphConverter.ToDocument(Graph(json), Catalog, kind, null, issues);
            FlowScriptValidator.Validate(document, Catalog, kind, issues);
            return (document, issues);
        }

        private static string Codes(FlowScriptIssues issues)
        {
            return string.Join("\n", issues.Errors.Concat(issues.Warnings).Select(i => i.Code + " " + i.Node + " " + i.Flow + ": " + i.Message));
        }

        [Fact]
        public void Catalog_HasNodesOfEveryKindWithMembers()
        {
            var foreachNode = Assert.Single(Catalog.Resolve("Repeat.Foreach", ScriptKind.Command));
            Assert.Contains(foreachNode.FlowIn, m => m.Name == "In");
            Assert.Contains(foreachNode.FlowOut, m => m.Name == "Loop");
            Assert.Contains(foreachNode.ValuesIn, m => m.Name == "Enumerable");
            Assert.Contains(foreachNode.ValuesOut, m => m.Name == "Value");
            Assert.Contains(ScriptKind.Command, foreachNode.Kinds);
            Assert.Contains(ScriptKind.Chart, foreachNode.Kinds);

            var setRotation = Assert.Single(Catalog.Resolve("PPDEditor.Mark.SetRotation", ScriptKind.Command));
            Assert.Equal([ScriptKind.Command], setRotation.Kinds);
            Assert.False(setRotation.IsAvailable(ScriptKind.Chart));

            var everyFrame = Assert.Single(Catalog.Resolve("PPD.EveryFrame", ScriptKind.Chart));
            Assert.DoesNotContain(ScriptKind.Command, everyFrame.Kinds);
        }

        [Fact]
        public void Catalog_SearchFindsNodesByWords()
        {
            var found = Catalog.Search("mark rotation", ScriptKind.Command);
            Assert.Contains(found, n => n.Name == "PPDEditor.Mark.SetRotation");
            Assert.All(found, n => Assert.True(n.IsAvailable(ScriptKind.Command)));
            Assert.DoesNotContain(Catalog.Search("EveryFrame", ScriptKind.Command), n => n.Name == "PPD.EveryFrame");
        }

        [Fact]
        public void Catalog_SuggestsSimilarNames()
        {
            Assert.Contains("Repeat.Foreach", Catalog.Suggest("Loop.Foreach", ScriptKind.Command));
        }

        [Fact]
        public void Catalog_ValueFormatsComeFromTheFormatters()
        {
            var boolean = FlowNodeCatalog.ValueFormat(typeof(bool));
            Assert.True(boolean.Settable);
            Assert.Equal(["False", "True"], boolean.Values.Order());
            Assert.True(FlowNodeCatalog.CanParse(typeof(bool), "True"));
            // 小文字は False と読まれてしまうので受け付けない
            Assert.False(FlowNodeCatalog.CanParse(typeof(bool), "true"));
            Assert.True(FlowNodeCatalog.CanParse(typeof(int), "12"));
            Assert.False(FlowNodeCatalog.CanParse(typeof(int), "1.5"));
            Assert.True(FlowNodeCatalog.CanParse(typeof(System.Numerics.Vector2), "X:400 Y:225"));
        }

        // 説明に出てくるノードの名前（`A.B` や A.B.C の形）は、すべてあること
        [Fact]
        public void Guide_MentionsOnlyNodesThatExist()
        {
            var names = NodeNameRegex().Matches(FlowScriptGuide.Text).Select(m => m.Value).Distinct().ToArray();
            Assert.NotEmpty(names);
            var missing = names.Where(n => Catalog.Resolve(n, ScriptKind.Any).Length == 0).ToArray();
            Assert.True(missing.Length == 0, "Missing nodes: " + string.Join(", ", missing));
            // 説明が挙げている、Enumerable のコールバックのノード
            foreach (var name in new[] { "Enumerable.Select", "Enumerable.Where", "Enumerable.OrderBy", "Enumerable.Any" })
            {
                Assert.NotEmpty(Catalog.Resolve(name, ScriptKind.Any));
            }
            // 説明が挙げている PPDEditor.Mark.* のノード
            foreach (var name in new[] { "SetPosition", "SetRotation", "SetTime", "SetType", "SetParameter", "Remove" })
            {
                Assert.NotEmpty(Catalog.Resolve("PPDEditor.Mark." + name, ScriptKind.Command));
            }
            // 説明が挙げている入出力の名前
            static void HasMembers(string type, string[] flowIn, string[] flowOut, string[] valuesIn, string[] valuesOut)
            {
                var nodes = Catalog.Resolve(type, ScriptKind.Any);
                Assert.Contains(nodes, n => flowIn.All(m => n.FindFlowIn(m) != null) && flowOut.All(m => n.FindFlowOut(m) != null)
                    && valuesIn.All(m => n.FindValueIn(m) != null) && valuesOut.All(m => n.FindValueOut(m) != null));
            }
            HasMembers("Repeat.Foreach", ["In"], ["Loop"], ["Enumerable"], ["Value", "Iter"]);
            HasMembers("Logic.If", ["In"], ["OnTrue", "OnFalse"], ["Condition"], []);
            HasMembers("Enumerable.Select", [], ["Select"], ["Result"], ["Value"]);
            HasMembers("Enumerable.Where", [], ["Predicate"], ["Result"], ["Value"]);
            HasMembers("Misc.EntryPoint", [], ["Start"], [], []);
            HasMembers("PPDEditor.Layer.Value", [], [], ["Layer"], ["Marks", "SelectedMarks", "SelectedMark", "IsSelected"]);
        }

        [GeneratedRegex(@"\b(?:Misc|Repeat|Logic|Enumerable|PPDEditor|PPD)\.[A-Z][A-Za-z0-9]*(?:\.[A-Z][A-Za-z0-9]*)?\b(?!\.\*)")]
        private static partial Regex NodeNameRegex();

        [Fact]
        public void Guide_ExampleIsAValidCommand()
        {
            var (document, issues) = Check(FlowScriptGuide.ExampleGraph, ScriptKind.Command);
            Assert.True(issues.Errors.Count == 0 && issues.Warnings.Count == 0, Codes(issues));
            Assert.Equal(6, document.Sources.Count);
            Assert.Contains("{{EXAMPLE}}", FlowScriptGuide.Text);
            Assert.DoesNotContain("{{EXAMPLE}}", FlowScriptGuide.Content);
        }

        [Fact]
        public void Validate_ReportsUnknownTypesWithSuggestions()
        {
            var (_, issues) = Check("""{ "nodes": [ { "id": 1, "type": "Misc.EntryPoint" }, { "id": 2, "type": "Loop.Foreach" } ], "flows": [] }""", ScriptKind.Command);
            var error = Assert.Single(issues.Errors);
            Assert.Equal("unknown_type", error.Code);
            Assert.Equal(2, error.Node);
            Assert.Contains("Repeat.Foreach", error.Message);
        }

        [Fact]
        public void Validate_ReportsUnknownMembersAndWrongFlowKinds()
        {
            var (_, issues) = Check("""
                {
                  "nodes": [ { "id": 1, "type": "Misc.EntryPoint" }, { "id": 2, "type": "PPDEditor.Layer.All" }, { "id": 3, "type": "Repeat.Foreach" } ],
                  "flows": [ "1.Begin -> 3.In", "2.All -> 3.In", "1.Start -> 3.Enumerable" ]
                }
                """, ScriptKind.Command);
            Assert.Contains(issues.Errors, e => e.Code == "unknown_member" && e.Flow == "1.Begin -> 3.In");
            // 値の出力をフローの入力に、イベントを値の入力につないだもの
            Assert.Contains(issues.Errors, e => e.Flow == "2.All -> 3.In");
            Assert.Contains(issues.Errors, e => e.Flow == "1.Start -> 3.Enumerable");
        }

        [Fact]
        public void Validate_ReportsTypeMismatchAndDuplicateInputs()
        {
            var (_, issues) = Check("""
                {
                  "nodes": [
                    { "id": 1, "type": "Misc.EntryPoint" }, { "id": 2, "type": "PPDEditor.Layer.All" }, { "id": 3, "type": "Repeat.Foreach" },
                    { "id": 4, "type": "PPDEditor.Mark.SetRotation" }, { "id": 5, "type": "PPDEditor.Layer.All" }
                  ],
                  "flows": [ "1.Start -> 3.In", "2.All -> 3.Enumerable", "5.All -> 3.Enumerable", "3.Loop -> 4.In", "2.All -> 4.Mark" ]
                }
                """, ScriptKind.Command);
            Assert.Contains(issues.Errors, e => e.Code == "duplicate_input" && e.Node == 3);
            Assert.Contains(issues.Errors, e => e.Code == "type_mismatch" && e.Flow == "2.All -> 4.Mark");
        }

        [Fact]
        public void Validate_ReportsInvalidValues()
        {
            var (_, issues) = Check("""
                {
                  "nodes": [
                    { "id": 1, "type": "Misc.EntryPoint" },
                    { "id": 2, "type": "Logic.If", "values": { "Condition": "true" } },
                    { "id": 3, "type": "PPDEditor.Mark.SetRotation", "values": { "Rotation": "zero", "Unknown": "1" } }
                  ],
                  "flows": [ "1.Start -> 2.In", "2.OnTrue -> 3.In" ]
                }
                """, ScriptKind.Command);
            Assert.Contains(issues.Errors, e => e.Code == "invalid_value" && e.Node == 2 && e.Message.Contains("True"));
            Assert.Contains(issues.Errors, e => e.Code == "invalid_value" && e.Node == 3);
            Assert.Contains(issues.Errors, e => e.Code == "unknown_member" && e.Node == 3 && e.Message.Contains("Unknown"));
        }

        [Fact]
        public void Validate_JsonValuesAreConverted()
        {
            var (document, issues) = Check("""
                {
                  "nodes": [
                    { "id": 1, "type": "Misc.EntryPoint" },
                    { "id": 2, "type": "Logic.If", "values": { "Condition": true } },
                    { "id": 3, "type": "PPDEditor.Mark.SetRotation", "values": { "Rotation": 1.5 } }
                  ],
                  "flows": [ "1.Start -> 2.In", "2.OnTrue -> 3.In" ]
                }
                """, ScriptKind.Command);
            Assert.DoesNotContain(issues.Errors, e => e.Code == "invalid_value");
            Assert.Contains(new KeyValuePair<string, string>("Condition", "True"), document.Sources.Single(s => s.Id == 2).Values);
            Assert.Contains(new KeyValuePair<string, string>("Rotation", "1.5"), document.Sources.Single(s => s.Id == 3).Values);
        }

        [Fact]
        public void Validate_ReportsNodesTheKindCannotUse()
        {
            var (_, issues) = Check("""
                { "nodes": [ { "id": 1, "type": "PPD.EveryFrame" }, { "id": 2, "type": "PPDEditor.Layer.All" } ], "flows": [] }
                """, ScriptKind.Chart);
            Assert.Contains(issues.Errors, e => e.Code == "not_available" && e.Node == 2);
            Assert.DoesNotContain(issues.Errors, e => e.Node == 1);
        }

        [Fact]
        public void Convert_ChoosesAmongNodesWithTheSameNameByTheMembersUsed()
        {
            var (document, issues) = Check("""
                {
                  "nodes": [
                    { "id": 1, "type": "Misc.EntryPoint" },
                    { "id": 2, "type": "PPDEditor.MessageBox.Show", "values": { "Text": "a" } },
                    { "id": 3, "type": "PPDEditor.MessageBox.Show", "values": { "Text": "b", "Caption": "c", "Button": "YesNo" } }
                  ],
                  "flows": [ "1.Start -> 2.In", "1.Start -> 3.In" ]
                }
                """, ScriptKind.Command);
            Assert.True(issues.Errors.Count == 0, Codes(issues));
            Assert.Equal(typeof(FlowScriptEnginePPDEditor.FlowSourceObjects.MessageBox.ShowFlowSourceObject).FullName, document.Sources[1].FullName);
            Assert.Equal(typeof(FlowScriptEnginePPDEditor.FlowSourceObjects.MessageBox.ShowWithButtonFlowSourceObject).FullName, document.Sources[2].FullName);

            // 入出力で決まらないときは、選べる ID を返す
            var (_, ambiguous) = Check("""
                { "nodes": [ { "id": 1, "type": "PPDEditor.MessageBox.Show", "values": { "Text": "a", "Nothing": "b" } } ], "flows": [] }
                """, ScriptKind.Command);
            var error = Assert.Single(ambiguous.Errors);
            Assert.Equal("ambiguous_type", error.Code);
            Assert.Contains(typeof(FlowScriptEnginePPDEditor.FlowSourceObjects.MessageBox.ShowWithIconFlowSourceObject).FullName, error.Message);
        }

        [Fact]
        public void Validate_ReportsFlowSyntaxAndUnknownNodes()
        {
            var (_, issues) = Check("""
                { "nodes": [ { "id": 1, "type": "Misc.EntryPoint" } ], "flows": [ "1:Start => 2:In", "1.Start -> 9.In" ] }
                """, ScriptKind.Command);
            Assert.Contains(issues.Errors, e => e.Code == "flow_syntax" && e.Flow == "1:Start => 2:In");
            Assert.Contains(issues.Errors, e => e.Code == "unknown_node" && e.Flow == "1.Start -> 9.In");
        }

        [Fact]
        public void Validate_WarnsAboutNodesThatNeverRunAndMissingEntryPoints()
        {
            var (_, issues) = Check("""
                { "nodes": [ { "id": 1, "type": "PPDEditor.Mark.SetRotation" } ], "flows": [] }
                """, ScriptKind.Command);
            Assert.Empty(issues.Errors);
            Assert.Contains(issues.Warnings, w => w.Code == "never_runs" && w.Node == 1);
            Assert.Contains(issues.Warnings, w => w.Code == "no_entry_point");
        }

        [Fact]
        public void Document_RoundTripsThroughXmlAndGraph()
        {
            var (document, issues) = Check(FlowScriptGuide.ExampleGraph, ScriptKind.Command);
            Assert.Empty(issues.Errors);
            document.Layout(Catalog);
            Assert.All(document.Sources, s => Assert.True(s.X != null && s.Y != null));
            // フローの向きに、左から右へ並ぶ
            var x = document.Sources.ToDictionary(s => s.Id, s => s.X.Value);
            Assert.True(x[1] < x[3] && x[3] < x[5] && x[5] < x[6]);
            Assert.Equal(document.Sources.Count, document.Sources.Select(s => (s.X, s.Y)).Distinct().Count());

            var xml = document.ToXml();
            Assert.StartsWith("<Root ScriptVersion=\"2\">", xml);
            Assert.Contains("\r\n  <Sources>", xml);
            var readIssues = new FlowScriptIssues();
            var read = FlowScriptDocument.Parse(xml, readIssues);
            Assert.Empty(readIssues.Errors);
            var graph = FlowGraphConverter.ToGraph(read, Catalog);
            Assert.Equal(Graph(FlowScriptGuide.ExampleGraph).Flows, graph.Flows);
            Assert.Equal(["Misc.EntryPoint", "PPDEditor.Layer.All", "Repeat.Foreach", "PPDEditor.Layer.Value", "Repeat.Foreach", "PPDEditor.Mark.SetRotation"],
                graph.Nodes.Select(n => n.Type));
            Assert.Equal("each layer", graph.Nodes[2].Comment);
            Assert.Equal("0", graph.Nodes[5].Values["Rotation"].GetString());

            // 同じ ID と種類のノードは、書き直しても位置が変わらない
            var again = FlowGraphConverter.ToDocument(graph, Catalog, ScriptKind.Command, read, new FlowScriptIssues());
            Assert.Equal(read.Sources.Select(s => (s.X, s.Y)), again.Sources.Select(s => (s.X, s.Y)));
        }

        [Fact]
        public void Document_PreservesLegacyVersionWhenReplacingGraph()
        {
            var issues = new FlowScriptIssues();
            var old = FlowScriptDocument.Parse("<Root><Sources/></Root>", issues);
            var updated = FlowGraphConverter.ToDocument(Graph(FlowScriptGuide.ExampleGraph), Catalog, ScriptKind.Command, old, issues);
            Assert.StartsWith("<Root ScriptVersion=\"1\">", updated.ToXml());
        }

        [Fact]
        public void Document_ParseReportsBrokenXml()
        {
            var issues = new FlowScriptIssues();
            Assert.Null(FlowScriptDocument.Parse("<Root><Sources>", issues));
            Assert.Equal("xml", Assert.Single(issues.Errors).Code);
        }

        [Fact]
        public void Validate_EngineLoadsTheExample()
        {
            // エンジンがそのまま読めること（検証の最後に、エンジンで読んでみる）
            var (document, issues) = Check(FlowScriptGuide.ExampleGraph, ScriptKind.Command);
            document.Layout(Catalog);
            Assert.DoesNotContain(issues.Errors, e => e.Code == "engine");
            using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(document.ToXml()));
            var manager = new Engine().Load(stream, false);
            Assert.NotNull(manager);
        }

        [Fact]
        public void AutomationRun_AnswersMessagesWithoutShowingThem()
        {
            var run = new global::PPDEditor.ViewModels.AutomationCommandRun("x.fsml", [], null);
            var interaction = (PPDEditorCommon.IScriptInteraction)run;
            Assert.Equal("OK", interaction.ShowMessage("hello", "", "OK"));
            Assert.Equal("Yes", interaction.ShowMessage("sure?", "Ask", "YesNo"));
            Assert.Equal("Retry", interaction.ShowMessage("again?", "", "RetryCancel"));
            Assert.True(interaction.ShowSettingDialog("Settings"));
            Assert.Equal(["hello", "[Ask] sure? (answered Yes)", "again? (answered Retry)", "[Dialog] Settings (answered OK with the default values)"], run.Messages);
        }
    }
}
