using PPDEditorCommon;

namespace FlowScriptEnginePPDEditor.FlowSourceObjects.Mark
{
    [FlowScriptEngine.NodeVersion(2, typeof(IsTypeFlowSourceObject.V2))]
    public partial class IsTypeFlowSourceObject : TemplateIsTypeFlowSourceObject<IEditorMarkInfo>
    {
        public override string Name
        {
            get { return "PPDEditor.Mark.IsType"; }
        }

        internal sealed class V2 : IsTypeFlowSourceObject
        {
            public override bool Value => IsInstance();
        }
    }
}
