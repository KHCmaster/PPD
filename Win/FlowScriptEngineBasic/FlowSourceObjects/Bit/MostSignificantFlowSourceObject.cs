using FlowScriptEngine;

namespace FlowScriptEngineBasic.FlowSourceObjects.Bit
{
    [FlowScriptEngine.NodeVersion(2, typeof(MostSignificantFlowSourceObject.V2))]
    [ToolTipText("Bit_MostSignificant_Summary")]
    public partial class MostSignificantFlowSourceObject : FlowSourceObjectBase
    {
        public override string Name
        {
            get { return "Bit.MostSignificant"; }
        }

        [ToolTipText("Bit_MostSignificant_Value")]
        public int Value
        {
            private get;
            set;
        }

        [ToolTipText("Bit_MostSignificant_Index")]
        public virtual int Index
        {
            get
            {
                SetValue(nameof(Value));
                var x = (uint)Value;
                x |= (x >> 1);
                x |= (x >> 2);
                x |= (x >> 4);
                x |= (x >> 8);
                x |= (x >> 16);
                return (int)(x & ~(x >> 1));
            }
        }

        internal sealed class V2 : MostSignificantFlowSourceObject
        {
            public override int Index
            {
                get
                {
                    SetValue(nameof(Value));
                    // 1 になっている一番上のビットの位置（ないときは -1）。以前は位置ではなく、そのビットだけを残した値を返していた
                    return Value == 0 ? -1 : 31 - System.Numerics.BitOperations.LeadingZeroCount((uint)Value);
                }
            }
        }
    }
}
