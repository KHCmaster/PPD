using System.Linq;

namespace FlowScriptEngineBasic.FlowSourceObjects.Enumerable.Ordered
{
    [FlowScriptEngine.NodeVersion(2, typeof(IsTypeFlowSourceObject.V2))]
    public partial class IsTypeFlowSourceObject : TemplateIsTypeFlowSourceObject<IOrderedEnumerable<object>>
    {
        public override string Name
        {
            get { return "Enumerable.Ordered.IsType"; }
        }

        internal sealed class V2 : IsTypeFlowSourceObject
        {
            public override bool Value => IsInstance();
        }
    }
}
