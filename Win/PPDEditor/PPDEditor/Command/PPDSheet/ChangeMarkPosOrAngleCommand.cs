using System.Numerics;
using PPDMath;

namespace PPDEditor.Command.PPDSheet
{
    class ChangeMarkPosOrAngleCommand(Mark mk, ChangeMarkPosOrAngleCommand.TransType transType, Vector2 position, float rotation) : Command
    {
        public enum TransType
        {
            Position = 0,
            Rotation = 1
        }

        private readonly Mark mk = mk;
        private readonly TransType transType = transType;
        private Vector2 position = position;
        private float rotation = rotation;
        private Vector2 lastPosition = mk.Position;
        private readonly float lastRotation = mk.Rotation;
        // 位置か角度を変えたら自動配置の印を外す（マウスで元の値に戻したときは戻す）
        private readonly AutoPlacementFlag.Removal flags = new();

        public Mark Mark
        {
            get
            {
                return mk;
            }
        }

        public TransType TType
        {
            get
            {
                return transType;
            }
        }

        public Vector2 Position
        {
            get
            {
                return position;
            }
            set
            {
                position = value;
            }
        }

        public float Rotation
        {
            get
            {
                return rotation;
            }
            set
            {
                rotation = value;
            }
        }

        public override void Execute()
        {
            switch (transType)
            {
                case TransType.Position:
                    mk.Position = position;
                    break;
                case TransType.Rotation:
                    mk.Rotation = rotation;
                    break;
            }
            if (transType == TransType.Position ? mk.Position == lastPosition : mk.Rotation == lastRotation)
            {
                flags.Restore(mk);
            }
            else
            {
                flags.Remove(mk);
            }
        }

        public override void Undo()
        {
            switch (transType)
            {
                case TransType.Position:
                    mk.Position = lastPosition;
                    break;
                case TransType.Rotation:
                    mk.Rotation = lastRotation;
                    break;
            }
            flags.Restore();
        }

        public override CommandType CommandType
        {
            get { return CommandType.Pos; }
        }
    }
}
