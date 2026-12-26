using System;

namespace FlowScriptEngine
{
    public abstract class TypeFormatterBase
    {
        public abstract Type Type { get; }
        public abstract bool Format(string str, out object value);
        public virtual bool Format(string str, int scriptVersion, out object value) => Format(str, out value);
        public virtual string[] AllowedPropertyString { get { return []; } }
        public virtual string CorrentFormat { get { return ""; } }
    }
}
