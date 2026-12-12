using System;

namespace PPDEditor.Mcp
{
    /// <summary>
    /// ツールのエラーです。isError の結果として、コードと説明と詳しい内容を返します。
    /// </summary>
    internal sealed class McpToolException(string code, string message, object details = null, Exception innerException = null) : Exception(message, innerException)
    {
        public string Code { get; } = code;

        public object Details { get; } = details;

        public static McpToolException NoProject()
        {
            return new McpToolException(ErrorCodes.NoProject, Text("McpNoProject"));
        }

        public static McpToolException NotFound(string what, object details = null)
        {
            return new McpToolException(ErrorCodes.NotFound, string.Format(Text("McpNotFound"), what), details);
        }

        public static McpToolException Ambiguous(string what, object details = null)
        {
            return new McpToolException(ErrorCodes.Ambiguous, string.Format(Text("McpAmbiguous"), what), details);
        }

        public static McpToolException InvalidArgument(string message, object details = null)
        {
            return new McpToolException(ErrorCodes.InvalidArgument, message, details);
        }

        public static McpToolException Busy(string reason)
        {
            var key = reason switch
            {
                BusyReasons.ModalDialog => "McpBusyDialog",
                BusyReasons.CommandRunning => "McpBusyCommand",
                BusyReasons.Dragging => "McpBusyDragging",
                BusyReasons.Nested => "McpBusyNested",
                BusyReasons.Starting => "McpBusyStarting",
                BusyReasons.GameRunning => "McpBusyGame",
                _ => "McpBusyQueue",
            };
            return new McpToolException(ErrorCodes.EditorBusy, Text(key), new { reason });
        }

        /// <summary>
        /// 言語ファイルの文字列を返します（ないときはキー）。
        /// </summary>
        public static string Text(string key)
        {
            var text = Utility.Language?[key];
            return string.IsNullOrEmpty(text) ? key : text;
        }
    }

    /// <summary>
    /// エラーのコードです。
    /// </summary>
    internal static class ErrorCodes
    {
        public const string NoProject = "no_project";
        public const string NotFound = "not_found";
        public const string Ambiguous = "ambiguous";
        public const string InvalidArgument = "invalid_argument";
        public const string EditorBusy = "editor_busy";
        public const string UnsavedChanges = "unsaved_changes";
        public const string NeedsInput = "needs_input";
        public const string NotUndoable = "not_undoable";
        public const string UnexpectedDialog = "unexpected_dialog";
        public const string NotRendering = "not_rendering";
        public const string NotSupported = "not_supported";
        public const string Timeout = "timeout";
        public const string Canceled = "canceled";
        public const string IoError = "io_error";
        public const string AccessDenied = "access_denied";
        public const string Internal = "internal";
    }

    /// <summary>
    /// エディターが変更を受け付けられない理由です。
    /// </summary>
    internal static class BusyReasons
    {
        public const string ModalDialog = "modal_dialog";
        public const string CommandRunning = "command_running";
        public const string Dragging = "dragging";
        public const string Nested = "nested";
        public const string QueueTimeout = "queue_timeout";
        public const string Starting = "starting";
        public const string GameRunning = "game_running";
    }
}
