using PPDEditorCommon;

namespace FlowScriptEnginePPDEditor.FlowSourceObjects.Mark.PosAndRotation
{
    [FlowScriptEngine.NodeVersion(2, typeof(IsTypeFlowSourceObject.V2))]
    public partial class IsTypeFlowSourceObject : TemplateIsTypeFlowSourceObject<IPosAndAngle>
    {
        public override string Name
        {
            get { return "PPDEditor.Mark.PosAndRotation.IsType"; }
        }

        internal sealed class V2 : IsTypeFlowSourceObject
        {
            public override bool Value => IsInstance();
        }
    }
}
