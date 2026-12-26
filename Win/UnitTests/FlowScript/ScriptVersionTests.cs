using FlowScriptEngine;
using System;
using System.Collections.Generic;
using System.IO;
using Xunit;

namespace UnitTests.FlowScript
{
    [NodeVersion(3, typeof(SparseRevisionNode.V3))]
    [NodeVersion(5, typeof(SparseRevisionNode.V5))]
    public class SparseRevisionNode : FlowSourceObjectBase
    {
        public override string Name => "Test.SparseRevision";
        public virtual int Revision => 1;

        internal sealed class V3 : SparseRevisionNode
        {
            public override int Revision => 3;
        }

        internal sealed class V5 : SparseRevisionNode
        {
            public override int Revision => 5;
        }
    }

    public class ScriptVersionTests
    {
        [Theory]
        [InlineData(1, 1)]
        [InlineData(2, 1)]
        [InlineData(3, 3)]
        [InlineData(4, 3)]
        [InlineData(5, 5)]
        [InlineData(6, 5)]
        public void RevisionsCanSkipVersions(int version, int expected)
        {
            ScriptRunner.RegisterNodes();
            var node = FlowSourceObjectManager.CreateSource(typeof(SparseRevisionNode).FullName, version);
            Assert.Equal(expected, Assert.IsType<SparseRevisionNode>(node, exactMatch: false).Revision);
        }

        [Fact]
        public void V2UsesDedicatedTypesOnlyForRevisedNodes()
        {
            ScriptRunner.RegisterNodes();
            var assemblies = new[]
            {
                typeof(FlowScriptEngineBasic.FlowSourceObjects.Hashtable.GetValueFlowSourceObject).Assembly,
                typeof(FlowScriptEnginePPD.FlowSourceObjects.Song.InfoExFlowSourceObject).Assembly,
                typeof(FlowScriptEnginePPDEditor.FlowSourceObjects.Layer.AddMarkFlowSourceObject).Assembly,
            };
            foreach (var assembly in assemblies)
            {
                foreach (var type in assembly.GetExportedTypes())
                {
                    foreach (NodeVersionAttribute revision in type.GetCustomAttributes(typeof(NodeVersionAttribute), false))
                    {
                        if (revision.Version != 2)
                        {
                            continue;
                        }
                        var v1 = FlowSourceObjectManager.CreateSource(type.FullName, 1);
                        var v2 = FlowSourceObjectManager.CreateSource(type.FullName, 2);
                        Assert.Equal(type, v1.GetType());
                        Assert.Equal(revision.Implementation, v2.GetType());
                        Assert.NotEqual(type, v2.GetType());
                        Assert.False(v2.GetType().IsVisible);
                        Assert.Equal(v1.Name, v2.Name);
                    }
                }
            }
            var unchanged = typeof(FlowScriptEngineBasic.FlowSourceObjects.Logic.IfTernaryFlowSourceObject);
            Assert.Equal(unchanged, FlowSourceObjectManager.CreateSource(unchanged.FullName, 2).GetType());
        }

        static ScriptRunner MissingKey(int? version, string label)
        {
            var s = new ScriptRunner { Version = version };
            var table = s.Node("Hashtable.Value");
            var get = s.Node("Hashtable.GetValue");
            var key = s.Node("String.Value", ("Value", "Rushbpm"));
            var check = s.Node("Hashtable.ContainsKey");
            var fallback = s.Node("Int32.Value", ("Value", "150"));
            var choose = s.Node("Logic.IfTernary");
            var success = s.Probe(label + " success");
            var seq = s.Node("Logic.Sequential");
            s.Flow(s.Entry(), "Start", seq, "In")
                .Flow(seq, "Out0", table, "In")
                .Flow(seq, "Out1", check, "In")
                .Flow(table, "Value", check, "Hashtable")
                .Flow(key, "Value", check, "Key")
                .Flow(check, "Success", get, "In")
                .Flow(check, "Value", choose, "Condition")
                .Flow(get, "Value", choose, "A")
                .Flow(fallback, "Value", choose, "B")
                .Flow(choose, "Value", success, "Value")
                .Flow(table, "Value", get, "Hashtable")
                .Flow(key, "Value", get, "Key")
                .Flow(get, "Success", success, "In")
                .Flow(get, "Failed", s.Probe(label + " failed"), "In");
            return s;
        }

        [Fact]
        public void MixedVersionsShareEngineWithoutChangingEachOther()
        {
            var context = Guid.NewGuid();
            var records = ScriptRunner.RunTogether(
                (MissingKey(null, "implicit"), context),
                (MissingKey(2, "current"), context),
                (MissingKey(1, "legacy"), context),
                (MissingKey(3, "future"), context));

            Assert.Equal(4, records.Count);
            Assert.Contains(records, r => r.Label == "implicit success" && Equals(r.Value, 150));
            Assert.Contains(records, r => r.Label == "legacy success" && Equals(r.Value, 150));
            Assert.Contains(records, r => r.Label == "current failed");
            Assert.Contains(records, r => r.Label == "future failed");
        }

        [Fact]
        public void EditorPreservesDocumentVersion()
        {
            using var thread = new UnitTests.PPDEditor.DispatcherThread();
            thread.Dispatcher.Invoke(() =>
            {
                var area = new FlowScriptDrawControl.Control.FlowAreaControl();
                int SavedVersion()
                {
                    using var output = new MemoryStream();
                    area.Save(output);
                    output.Position = 0;
                    return (int)System.Xml.Linq.XDocument.Load(output).Root.Attribute("ScriptVersion");
                }

                Assert.Equal(2, SavedVersion());
                foreach (int? version in new int?[] { null, 2, 1, 3 })
                {
                    var xml = new ScriptRunner { Version = version }.ToXml();
                    using var input = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(xml));
                    area.Load(input, out var errors, null);
                    Assert.Empty(errors);
                    Assert.Equal(version ?? 1, SavedVersion());
                }
            });
        }

        [Fact]
        public void MissingValueThrowsOnlyWhenReadInV1()
        {
            ScriptRunner.RegisterNodes();
            var type = typeof(FlowScriptEngineBasic.FlowSourceObjects.Hashtable.GetValueFlowSourceObject);
            foreach (int version in new[] { 1, 2 })
            {
                var node = (FlowScriptEngineBasic.FlowSourceObjects.Hashtable.GetValueFlowSourceObject)
                    FlowSourceObjectManager.CreateSource(type.FullName, version);
                node.Hashtable = [];
                node.Key = "Rushbpm";
                if (version == 1)
                {
                    Assert.Throws<KeyNotFoundException>(() => node.GetPropertyValue("Value"));
                }
                else
                {
                    Assert.Null(node.GetPropertyValue("Value"));
                }
            }
        }

        [Theory]
        [InlineData(null, 8)]
        [InlineData(1, 8)]
        [InlineData(2, 3)]
        [InlineData(3, 3)]
        public void BitNodeUsesNewestApplicableRevision(int? version, int expected)
        {
            var s = new ScriptRunner { Version = version };
            var bit = s.Node("Bit.MostSignificant", ("Value", "11"));
            var probe = s.Probe("bit");
            s.Flow(s.Entry(), "Start", probe, "In").Flow(bit, "Index", probe, "Value");
            Assert.Equal(expected, Assert.Single(s.Run()).Value);
        }

        [Theory]
        [InlineData(1, 0)]
        [InlineData(2, 1)]
        public void ClearOnlyContinuesInV2(int version, int expected)
        {
            var s = new ScriptRunner { Version = version };
            var clear = s.Node("ArrayList.Clear");
            s.Flow(s.Entry(), "Start", clear, "In")
                .Flow(clear, "Failed", s.Probe("failed"), "In");
            Assert.Equal(expected, s.Run().Count);
        }

        [Theory]
        [InlineData("0")]
        [InlineData("-1")]
        [InlineData("invalid")]
        public void InvalidVersionIsRejected(string value)
        {
            using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(
                $"<Root ScriptVersion='{value}'><Sources/><Flows/></Root>"));
            Assert.Throws<InvalidDataException>(() => new Engine().Load(stream, false));
        }
    }
}
