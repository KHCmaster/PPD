using System.Collections.Generic;

namespace PPDEditor.Command
{
    class CommandSet : Command
    {
        readonly List<Command> commands;
        CommandType commandType;
        public CommandSet()
        {
            commands = [];
        }

        /// <summary>
        /// グループの名前です（MCP の操作では「MCP: ツール名」）。名前のないグループは null。
        /// </summary>
        public string Label { get; init; }

        /// <summary>
        /// 最後に入れたコマンドです。ないときは null。
        /// </summary>
        public Command LastCommand
        {
            get
            {
                return commands.Count == 0 ? null : commands[^1];
            }
        }

        public void AddCommand(Command command)
        {
            // 最後のコマンドを書き換えてまとめたときは、同じコマンドが渡される（CommandManager.AddCommand と同じ）
            if (LastCommand == command)
            {
                return;
            }
            commands.Add(command);
        }

        public int CommandCount
        {
            get
            {
                return commands.Count;
            }
        }

        public void EndAdd()
        {
            commandType = CommandType.None;
            for (int i = 0; i < commands.Count; i++)
            {
                commandType |= commands[i].CommandType;
            }
        }

        public override void Execute()
        {
            for (int i = 0; i < commands.Count; i++)
            {
                commands[i].Execute();
            }
        }

        public override void Undo()
        {
            for (int i = commands.Count - 1; i >= 0; i--)
            {
                commands[i].Undo();
            }
        }

        public override CommandType CommandType
        {
            get { return commandType; }
        }
    }
}
