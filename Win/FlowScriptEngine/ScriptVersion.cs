using System;
using System.Globalization;
using System.IO;

namespace FlowScriptEngine
{
    public static class ScriptVersion
    {
        public const int Current = 2;
        public const string AttributeName = "ScriptVersion";

        public static int Parse(string value)
        {
            if (value == null)
            {
                return 1;
            }
            if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int version) || version < 1)
            {
                throw new InvalidDataException($"Invalid ScriptVersion: {value}");
            }
            return version;
        }
    }

    /// <summary>
    /// A node starts at V1. Register only revisions that change behavior.
    /// </summary>
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
    public sealed class NodeVersionAttribute(int version, Type implementation) : Attribute
    {
        public int Version { get; } = version;
        public Type Implementation { get; } = implementation;
    }
}
