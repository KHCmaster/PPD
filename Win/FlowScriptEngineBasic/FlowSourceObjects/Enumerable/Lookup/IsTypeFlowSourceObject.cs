using System.Linq;

namespace FlowScriptEngineBasic.FlowSourceObjects.Enumerable.Lookup
{
    [FlowScriptEngine.NodeVersion(2, typeof(IsTypeFlowSourceObject.V2))]
    public partial class IsTypeFlowSourceObject : TemplateIsTypeFlowSourceObject<ILookup<object, object>>
    {
        public override string Name
        {
            get { return "Enumerable.Lookup.IsType"; }
        }

        internal sealed class V2 : IsTypeFlowSourceObject
        {
            public override bool Value => IsInstance();
        }
    }
}
