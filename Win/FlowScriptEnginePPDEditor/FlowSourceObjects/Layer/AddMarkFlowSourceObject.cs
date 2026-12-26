using PPDCoreModel.Data;
using PPDEditorCommon;
using System.Numerics;
using PPDMath;

namespace FlowScriptEnginePPDEditor.FlowSourceObjects.Layer
{
    [FlowScriptEngine.NodeVersion(2, typeof(AddMarkFlowSourceObject.V2))]
    [ToolTipText("Layer_AddMark_Summary")]
    public partial class AddMarkFlowSourceObject : ExecutableFlowSourceObject
    {
        public override string Name
        {
            get { return "PPDEditor.Layer.AddMark"; }
        }

        [ToolTipText("Layer_AddMark_Layer")]
        public ILayer Layer
        {
            private get;
            set;
        }

        [ToolTipText("Layer_AddMark_Position")]
        public Vector2 Position
        {
            private get;
            set;
        }

        [ToolTipText("Layer_AddMark_Rotation")]
        public float Rotation
        {
            private get;
            set;
        }

        [ToolTipText("Layer_AddMark_Time")]
        public float Time
        {
            private get;
            set;
        }

        [ToolTipText("Layer_AddMark_Type")]
        public MarkType Type
        {
            private get;
            set;
        }

        public override void In(FlowScriptEngine.FlowEventArgs e)
        {
            SetValue(nameof(Layer));
            if (Layer != null)
            {
                SetValue(nameof(Position));
                SetValue(nameof(Rotation));
                SetValue(nameof(Time));
                SetValue(nameof(Type));
                Layer.ChangeMarkPropertyManager.AddMark(Position, Rotation, Time, Type);
            }
        }

        internal sealed class V2 : AddMarkFlowSourceObject
        {
            public override void In(FlowScriptEngine.FlowEventArgs e)
            {
                base.In(e);
                if (Layer != null)
                {
                    OnSuccess();
                }
                else
                {
                    OnFailed();
                }
            }
        }
    }
}
