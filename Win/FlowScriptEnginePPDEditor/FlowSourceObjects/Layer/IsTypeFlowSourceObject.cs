using PPDEditorCommon;

namespace FlowScriptEnginePPDEditor.FlowSourceObjects.Layer
{
    [FlowScriptEngine.NodeVersion(2, typeof(IsTypeFlowSourceObject.V2))]
    public partial class IsTypeFlowSourceObject : TemplateIsTypeFlowSourceObject<ILayer>
    {
        public override string Name
        {
            get { return "PPDEditor.Layer.IsType"; }
        }

        internal sealed class V2 : IsTypeFlowSourceObject
        {
            public override bool Value => IsInstance();
        }
    }
}
