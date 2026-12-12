namespace PPDEditor.Mcp.Tools
{
    /// <summary>
    /// すべてのツールを登録します。
    /// </summary>
    internal static class McpTools
    {
        public static ToolRegistry CreateRegistry()
        {
            var registry = new ToolRegistry();
            EditorTools.Register(registry);
            ProjectTools.Register(registry);
            PlaybackTools.Register(registry);
            AudioTools.Register(registry);
            LayerTools.Register(registry);
            LayerFileTools.Register(registry);
            MarkTools.Register(registry);
            SelectionTools.Register(registry);
            ChartDataTools.Register(registry);
            ScriptTools.Register(registry);
            PlacementTools.Register(registry);
            OtherTools.Register(registry);
            return registry;
        }
    }
}
