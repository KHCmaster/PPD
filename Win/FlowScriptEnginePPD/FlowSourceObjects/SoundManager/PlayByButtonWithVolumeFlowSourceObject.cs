using FlowScriptEngine;
using PPDFramework;

namespace FlowScriptEnginePPD.FlowSourceObjects.SoundManager
{
    [FlowScriptEngine.NodeVersion(2, typeof(PlayByButtonWithVolumeFlowSourceObject.V2))]
    [ToolTipText("SoundManager_Play_Summary")]
    public partial class PlayByButtonWithVolumeFlowSourceObject : SoundManagerFlowSourceObjectBase
    {
        public override string Name
        {
            get { return "PPD.SoundManager.Play"; }
        }

        [ToolTipText("SoundManager_Play_Button")]
        public PPDCoreModel.Data.MarkType Button
        {
            private get;
            set;
        }

        [ToolTipText("SoundManager_Play_Volume")]
        public int Volume
        {
            private get;
            set;
        }

        protected virtual bool Play() => soundManager.Play(Button, Volume);

        public override void In(FlowEventArgs e)
        {
            if (soundManager != null)
            {
                SetValue(nameof(Button));
                SetValue(nameof(Volume));
                Volume = Volume >= SoundMasterControl.Max ? SoundMasterControl.Max : (Volume < SoundMasterControl.Min ? SoundMasterControl.Min : Volume);
                if (Play())
                {
                    OnSuccess();
                }
                else
                {
                    OnFailed();
                }
            }
            else
            {
                OnFailed();
            }
        }

        internal sealed class V2 : PlayByButtonWithVolumeFlowSourceObject
        {
            protected override bool Play() => soundManager.Play(Button, Volume, playRatio);
        }
    }
}
