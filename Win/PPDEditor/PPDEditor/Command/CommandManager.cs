using System.Collections.Generic;

namespace PPDEditor.Command
{
    public delegate void CommandEventHandler(CommandType commandType);
    public class CommandManager
    {
        public event CommandEventHandler CommandChanged;
        readonly Stack<Command> donecommand;
        readonly Stack<Command> undonecommand;

        private CommandSet commandSet;
        // グループの入れ子の深さ。0 から 1 になるときだけ CommandSet を作り、1 から 0 になるときだけ履歴に積む
        private int groupDepth;

        /// <summary>
        /// グループの途中かです。
        /// </summary>
        public bool IsGrouping
        {
            get
            {
                return commandSet != null;
            }
        }

        public bool CanUndo
        {
            get
            {
                return donecommand.Count != 0;
            }
        }
        public bool CanRedo
        {
            get
            {
                return undonecommand.Count != 0;
            }
        }
        public int DoneCommandNumber
        {
            get
            {
                return donecommand.Count;
            }
        }
        public int UndoneCommandNumber
        {
            get
            {
                return undonecommand.Count;
            }
        }
        public Stack<Command> DoneCommand
        {
            get
            {
                return donecommand;
            }
        }
        public Stack<Command> UndoneCommand
        {
            get
            {
                return undonecommand;
            }
        }
        /// <summary>
        /// 最後に実行したコマンドです。グループの途中では、グループの中の最後のコマンドを返します。
        /// </summary>
        /// <remarks>
        /// 同じマークの移動などは、最後のコマンドを書き換えて 1 つにまとめます。
        /// グループの途中で、グループの前のコマンドを書き換えると、履歴が壊れるので、グループの中だけを見ます。
        /// </remarks>
        public Command LastDoneCommand
        {
            get
            {
                if (commandSet != null) return commandSet.LastCommand;
                if (donecommand.Count == 0) return null;
                else return donecommand.Peek();
            }
        }
        public void ClearAll()
        {
            donecommand.Clear();
            undonecommand.Clear();
            OnCommandChange(CommandType.Pos | CommandType.Time | CommandType.ID);
        }
        public CommandManager()
        {
            donecommand = new Stack<Command>();
            undonecommand = new Stack<Command>();
        }

        public void StartGroupCommand()
        {
            StartGroupCommand(null);
        }

        /// <summary>
        /// グループを始めます。グループの途中で呼ぶと、外側のグループに入れます（入れ子）。
        /// </summary>
        /// <param name="label">グループの名前（外側のグループを始めるときだけ使う）。</param>
        public void StartGroupCommand(string label)
        {
            if (groupDepth == 0)
            {
                commandSet = new CommandSet { Label = label };
            }
            groupDepth++;
        }

        public void AddCommand(Command command)
        {
            if (commandSet == null)
            {
                undonecommand.Clear();
                command.Execute();
                if (LastDoneCommand != command)
                {
                    donecommand.Push(command);
                }
                OnCommandChange(command.CommandType);
            }
            else
            {
                commandSet.AddCommand(command);
                command.Execute();
            }
        }

        /// <summary>
        /// グループを終えます。いちばん外側のグループを終えたときだけ、履歴に積みます。
        /// </summary>
        /// <returns>履歴に積んだグループ。入れ子の内側を終えたときと、コマンドがなかったときは null。</returns>
        public Command EndGroupCommand()
        {
            if (groupDepth == 0)
            {
                return null;
            }
            groupDepth--;
            if (groupDepth > 0)
            {
                return null;
            }
            CommandSet temp = commandSet;
            temp.EndAdd();
            commandSet = null;
            if (temp.CommandCount > 0)
            {
                // 新しく変えたので、やり直しはできない（1 つのコマンドのときと同じ。以前は残っていて、古い変更をやり直せてしまった）
                undonecommand.Clear();
                donecommand.Push(temp);
                OnCommandChange(temp.CommandType);
                return temp;
            }
            return null;
        }

        /// <summary>
        /// 途中のグループを取り消して捨てます。入れ子のグループもすべて終えます。
        /// </summary>
        /// <returns>グループのコマンドの種類（グループがなかったときは None）。</returns>
        /// <remarks>
        /// グループの中のコマンドは CommandChanged を起こしていないので、元に戻したあとも起こしません。
        /// </remarks>
        public CommandType RollbackGroupCommand()
        {
            var temp = commandSet;
            commandSet = null;
            groupDepth = 0;
            if (temp == null)
            {
                return CommandType.None;
            }
            temp.EndAdd();
            temp.Undo();
            return temp.CommandType;
        }

        public Command Undo()
        {
            var c = donecommand.Pop();
            c.Undo();
            undonecommand.Push(c);
            OnCommandChange(c.CommandType);
            return c;
        }
        public Command Redo()
        {
            var c = undonecommand.Pop();
            c.Execute();
            donecommand.Push(c);
            OnCommandChange(c.CommandType);
            return c;
        }
        private void OnCommandChange(CommandType commandType)
        {
            CommandChanged?.Invoke(commandType);
        }
    }
}
