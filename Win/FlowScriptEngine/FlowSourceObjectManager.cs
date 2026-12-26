using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace FlowScriptEngine
{
    public static class FlowSourceObjectManager
    {
        private static readonly Dictionary<string, (int Version, Type Type)[]> nodes = [];

        internal static void AddFlowSourceObject(AssemblyAndType asmAndType)
        {
            var type = asmAndType.Type;
            if (nodes.ContainsKey(type.FullName))
            {
                return;
            }
            var revisions = type.GetCustomAttributes<NodeVersionAttribute>(false).ToArray();
            var versions = new (int Version, Type Type)[revisions.Length + 1];
            versions[^1] = (1, type);
            Array.Sort(revisions, (a, b) => b.Version.CompareTo(a.Version));
            for (int i = 0; i < revisions.Length; i++)
            {
                var revision = revisions[i];
                var implementation = revision.Implementation;
                if (revision.Version <= 1 || (i > 0 && versions[i - 1].Version == revision.Version)
                    || !type.IsAssignableFrom(implementation) || implementation.IsAbstract
                    || implementation.GetConstructor(Type.EmptyTypes) == null)
                {
                    throw new InvalidOperationException($"Invalid node revision: {type.FullName} V{revision.Version}");
                }
                versions[i] = (revision.Version, implementation);
            }
            nodes.Add(type.FullName, versions);
        }

        public static FlowSourceObjectBase CreateSource(string fullName)
        {
            return CreateSource(fullName, ScriptVersion.Current);
        }

        public static FlowSourceObjectBase CreateSource(string fullName, int scriptVersion)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(scriptVersion, 1);
            if (!nodes.TryGetValue(fullName, out var versions))
            {
                throw new Exception(String.Format("There is no source named {0}", fullName));
            }
            foreach (var (version, type) in versions)
            {
                if (version <= scriptVersion)
                {
                    return (FlowSourceObjectBase)Activator.CreateInstance(type);
                }
            }
            throw new InvalidOperationException($"No revision of {fullName} for V{scriptVersion}");
        }
    }
}
