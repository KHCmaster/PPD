using System.Linq;

namespace FlowScriptEngineBasic.FlowSourceObjects.Enumerable.Grouping
{
    [FlowScriptEngine.NodeVersion(2, typeof(IsTypeFlowSourceObject.V2))]
    public partial class IsTypeFlowSourceObject : TemplateIsTypeFlowSourceObject<IGrouping<object, object>>
    {
        public override string Name
        {
            get { return "Enumerable.Grouping.IsType"; }
        }

        internal sealed class V2 : IsTypeFlowSourceObject
        {
            public override bool Value => IsInstance();
        }
    }
}
