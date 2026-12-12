namespace PPDEditor.Mcp.FlowScript
{
    /// <summary>
    /// FlowScript の書き方の説明です（scripts_get_guide が返す。モデルが読むので英語）。
    /// </summary>
    internal static class FlowScriptGuide
    {
        /// <summary>
        /// 説明の例のコマンドです（選んでいるマークの角度を 0 にする）。テストで、検証を通り、実行できることを確かめる。
        /// </summary>
        public const string ExampleGraph = """
            {
              "nodes": [
                { "id": 1, "type": "Misc.EntryPoint" },
                { "id": 2, "type": "PPDEditor.Layer.All" },
                { "id": 3, "type": "Repeat.Foreach", "comment": "each layer" },
                { "id": 4, "type": "PPDEditor.Layer.Value" },
                { "id": 5, "type": "Repeat.Foreach", "comment": "each selected mark of the layer" },
                { "id": 6, "type": "PPDEditor.Mark.SetRotation", "values": { "Rotation": 0 } }
              ],
              "flows": [
                "1.Start -> 3.In",
                "2.All -> 3.Enumerable",
                "3.Loop -> 5.In",
                "3.Value -> 4.Layer",
                "4.SelectedMarks -> 5.Enumerable",
                "5.Loop -> 6.In",
                "5.Value -> 6.Mark"
              ]
            }
            """;

        public const string Text = """
            # Writing FlowScript for PPDEditor

            FlowScript is PPD's visual node language. A script is a graph of nodes; the editor stores it as a .fsml (XML) file.
            Do not write the XML by hand: read and write scripts with the "graph" format below, and let the tools check and lay them out.

            ## Script kinds (where a script lives decides which nodes it may use)
            - Commands/... : editor commands. They change the chart in the editor and run with commands_run (one undo step per layer).
              Kind "command": PPDEditor.* nodes (layers, marks, events, movie, dialogs) plus the basic libraries.
              A command starts from the Start event of a Misc.EntryPoint node and ends when no more events run.
            - Scripts/... : chart scripts of the open difficulty. They run inside the game while the chart is played (test with game_start).
              Kind "chart": PPD.* game nodes (PPD.EveryFrame, PPD.MovieTime, PPD.Input, graphics, sounds, marks in play) plus the basic libraries.
              Misc.EntryPoint fires once at the start; PPD.EveryFrame fires every frame.
            - Functions/... : reusable snippets and samples (no kind check).
            The basic libraries (any kind): Int32, Float, Double, Boolean, String, Array, ArrayList, Hashtable, Enumerable, Logic, Repeat,
            Math, Random, Scope (variables), Vector2/3/4, Color, DateTime, TimeSpan and more.

            ## How a node graph runs
            - A node has four kinds of members:
              - flow inputs (methods such as In): run the node when an event reaches them;
              - flow outputs (events such as Start, Loop, Success, Failed, OnTrue): fire after or during the node's work;
              - value inputs (such as Mark, Position, Condition): data the node reads;
              - value outputs (such as Value, Result, Marks): data other nodes read.
            - Two kinds of connections:
              - flow: an event (flow output) to a method (flow input), e.g. "1.Start -> 3.In". This decides the order of execution.
              - value: a value output to a value input, e.g. "5.Value -> 6.Mark". Types must match or be convertible (scripts_describe_nodes shows them).
            - Values are pulled: when a node runs, it reads its value inputs from the nodes connected to them at that moment.
              Nodes without flow inputs (Layer.Value, Int32.Value, math nodes...) compute their outputs whenever they are read.
              Nodes with flow inputs keep their outputs from their last run (e.g. Repeat.Foreach's Value is the current element).
            - A value input that is not connected uses its fixed value from "values"; without one it is the type's default (0, null...).
            - Each value input takes at most one connection. An output may feed many inputs, and an event may trigger many methods
              (they run in the order the flows are written).
            - Loops: Repeat.Foreach (In, Enumerable -> Loop for each element with Value and Iter), Repeat.For, Repeat.While...
              Everything triggered from Loop finishes before the next element.
            - Callbacks: Enumerable.Select, Where, OrderBy, Any... fire an event for each element (e.g. Select, Predicate).
              Inside it, read the element from the node's Value output and connect the answer to its Result input.
              Their Enumerable output is lazy: it is computed each time something reads it.
            - Branches: Logic.If (In, Condition -> OnTrue / OnFalse); Logic.IfTernary chooses a value.
            - Commands change marks through PPDEditor.Mark.* nodes (SetPosition, SetRotation, SetTime, SetType, SetParameter, Remove)
              and PPDEditor.Layer.AddMark. The changes are applied together when the command ends.
              PPDEditor.Layer.All gives every layer (IsSelected tells the selected one); PPDEditor.Layer.Value gives a layer's Marks (all marks),
              SelectedMarks (the marks in the selected area; empty when no area is selected) and SelectedMark (the one clicked mark, when
              there is no area). With MCP, select an area with selection_set mode "area" before running a command that uses SelectedMarks.
            - Units: positions are game-screen pixels (800x450). FlowScript angles are radians (the MCP mark tools use degrees). Times are seconds.

            ## The graph format (scripts_read with format "graph", scripts_write and scripts_validate with "graph")
            {
              "nodes": [ { "id": 1, "type": "<node type>", "values": { "<value input>": <value> }, "comment": "...", "scope": <scope id> } ],
              "flows": [ "<id>.<output> -> <id>.<input>" ],
              "comments": [ { "text": "..." } ],
              "scopes": [ { "id": 1, "parent": null } ]
            }
            - ids are positive integers you choose, unique in the script. "type" is the id shown by scripts_search_nodes
              (usually the node name such as "Repeat.Foreach"; a full class name when several nodes share a name).
              For a shared name you may also write the name: the node with the fewest value inputs that has every member you use is chosen
              (e.g. PPDEditor.MessageBox.Show with only Text, or with Text, Caption and Button).
            - values are text in the node's format: numbers "1.5", booleans "True"/"False" (capitalized), enum names such as "Square",
              Vector2 "X:400 Y:225", Color "#FF0000" or "#FFFF0000" (ARGB). JSON numbers, true/false and {"X":400,"Y":225} are converted.
              scripts_describe_nodes lists each input's format and allowed values; inputs marked settable:false must be connected.
            - Positions are laid out automatically. When you rewrite an existing script, nodes that keep their id and type keep their place.

            ## Workflow
            1. scripts_search_nodes with words (e.g. "mark position", "foreach", "random") and the kind; scripts_describe_nodes for the exact
               member names, types and formats of the nodes you will use. Never guess member names.
            2. Look at an existing script for patterns: scripts_list, then scripts_read (format "graph").
            3. scripts_write with "graph". It validates first and refuses to write when there are errors (unknown nodes or members,
               wrong flow kinds, type mismatches, bad values, nodes not allowed in the script's kind). Fix them and write again.
               Warnings (e.g. a node that never runs) do not block writing; read them anyway.
            4. Commands: create them under Commands/ and run them with commands_run. The result has errors (with the node id that failed)
               and messages (texts shown by PPDEditor.MessageBox.Show, useful to print values while debugging). history_undo reverts the change.
               Chart scripts: run the game with game_start; PPD.Debug.Trace output appears in scripts_get_log.

            ## Example: a command that sets the rotation of the selected marks to 0
            {{EXAMPLE}}
            """;

        /// <summary>
        /// 例を入れた説明です。
        /// </summary>
        public static string Content
        {
            get { return Text.Replace("{{EXAMPLE}}", ExampleGraph); }
        }
    }
}
