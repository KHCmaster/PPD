namespace PPDEditor.Command.PPDSheet
{
    class ChangeMarksAngleCommand : Command
    {
        readonly Mark[] marks;
        readonly float[] previousAngles;
        float angle;
        readonly AutoPlacementFlag.Removal flags = new();
        public ChangeMarksAngleCommand(Mark[] marks, float angle)
        {
            this.marks = marks;
            this.angle = angle;
            previousAngles = new float[marks.Length];
            for (int i = 0; i < previousAngles.Length; i++)
            {
                previousAngles[i] = marks[i].Rotation;
            }
        }

        public Mark[] Marks
        {
            get
            {
                return marks;
            }
        }

        public float Angle
        {
            get { return angle; }
            set { angle = value; }
        }

        public override void Execute()
        {
            for (int i = 0; i < marks.Length; i++)
            {
                marks[i].Rotation = angle;
                flags.Remove(marks[i]);
            }
        }

        public override void Undo()
        {
            for (int i = 0; i < marks.Length; i++)
            {
                marks[i].Rotation = previousAngles[i];
            }
            flags.Restore();
        }

        public override CommandType CommandType
        {
            get { return CommandType.Pos; }
        }
    }
}
