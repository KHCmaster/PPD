using ModelContextProtocol.Protocol;
using PPDEditor.Automation;
using PPDEditor.ViewModels;
using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using static PPDEditor.Mcp.Tools.ToolSupport;

namespace PPDEditor.Mcp.Tools
{
    /// <summary>
    /// 保存していない変更を失うかもしれないツールで、どうするかを決めます（ifUnsaved か、MRTR でユーザーに聞く）。
    /// </summary>
    /// <remarks>
    /// ifUnsaved がなく、クライアントが elicitation に対応しているときは、input_required を返してユーザーに聞く。
    /// requestState には、ツールの名前と引数のハッシュを、起動ごとの鍵の HMAC で署名して入れる。
    /// 送り直されたときは、まだ保存していない変更があるかを調べ直し、なければ答えを使わずに続ける。
    /// </remarks>
    internal static class UnsavedGuard
    {
        public const string InputKey = "unsaved";
        const string StatePrefix = "unsaved.v1.";

        /// <summary>
        /// 保存していない変更があるときの答えを決めます（UI のスレッドで、変更する前に呼ぶ）。
        /// </summary>
        /// <param name="call">呼び出し。</param>
        /// <param name="ifUnsaved">ツールの引数の ifUnsaved。</param>
        /// <param name="args">ツールの引数（requestState の署名に使う）。</param>
        /// <returns>保存する（Save）か、保存しない（Discard）か。保存していない変更がないときは null。</returns>
        public static SaveAnswer? Resolve(ToolCall call, UnsavedMode? ifUnsaved, object args)
        {
            if (!MainWindowViewModel.HasUnsavedChanges)
            {
                return null;
            }
            var mode = ifUnsaved ?? ReadAnswer(call, args);
            if (mode == null)
            {
                if (call.CanElicit)
                {
                    throw new InputRequiredException(new Dictionary<string, InputRequest>
                    {
                        [InputKey] = InputRequest.ForElicitation(CreateQuestion()),
                    }, CreateState(call.Services.StateKey, call.Tool.Name, args));
                }
                mode = UnsavedMode.Error;
            }
            switch (mode.Value)
            {
                case UnsavedMode.Save:
                    if (!Editor.IsProjectLoaded)
                    {
                        throw McpToolException.InvalidArgument(Text("McpSaveNeedsPath"));
                    }
                    return SaveAnswer.Save;
                case UnsavedMode.Discard:
                    return SaveAnswer.Discard;
                default:
                    throw Unsaved();
            }
        }

        /// <summary>
        /// 答えを決めて、エディターの「保存しますか」の問い合わせに、その答えで答えるようにします。
        /// </summary>
        /// <returns>決めた答え（保存していない変更がないときは null）。</returns>
        public static SaveAnswer? Apply(ToolCall call, UnsavedMode? ifUnsaved, object args)
        {
            var answer = Resolve(call, ifUnsaved, args);
            if (answer is SaveAnswer value)
            {
                Operation(call).Interaction.OnAskSave = (text, caption) => value;
            }
            return answer;
        }

        public static McpToolException Unsaved()
        {
            var parts = MainWindowViewModel.UnsavedParts;
            return new McpToolException(ErrorCodes.UnsavedChanges, string.Format(Text("McpUnsavedChanges"), string.Join(", ", parts)), new { parts });
        }

        private static ElicitRequestParams CreateQuestion()
        {
            return new ElicitRequestParams
            {
                Mode = "form",
                Message = string.Format(Text("McpAskUnsaved"), string.Join(", ", MainWindowViewModel.UnsavedParts)),
                RequestedSchema = new ElicitRequestParams.RequestSchema
                {
                    Properties = new Dictionary<string, ElicitRequestParams.PrimitiveSchemaDefinition>
                    {
                        ["action"] = new ElicitRequestParams.TitledSingleSelectEnumSchema
                        {
                            Title = Text("McpUnsavedAction"),
                            OneOf =
                            [
                                new ElicitRequestParams.EnumSchemaOption { Const = "save", Title = Text("McpUnsavedSave") },
                                new ElicitRequestParams.EnumSchemaOption { Const = "discard", Title = Text("McpUnsavedDiscard") },
                                new ElicitRequestParams.EnumSchemaOption { Const = "cancel", Title = Text("McpUnsavedCancel") },
                            ],
                        },
                    },
                    Required = ["action"],
                },
            };
        }

        /// <summary>
        /// 送り直された呼び出しの答えを読みます。答えがないときは null。
        /// </summary>
        private static UnsavedMode? ReadAnswer(ToolCall call, object args)
        {
            var parameters = call.Params;
            if (parameters?.InputResponses == null || !parameters.InputResponses.TryGetValue(InputKey, out var response) || response == null)
            {
                return null;
            }
            if (!VerifyState(call.Services.StateKey, call.Tool.Name, args, parameters.RequestState))
            {
                throw McpToolException.InvalidArgument(Text("McpInvalidRequestState"));
            }
            ElicitResult result;
            try
            {
                result = response.Deserialize(InputResponse.ElicitResultJsonTypeInfo);
            }
            catch (JsonException)
            {
                result = null;
            }
            if (result == null || !result.IsAccepted)
            {
                throw EditorDispatcher.Canceled();
            }
            var action = result.Content != null && result.Content.TryGetValue("action", out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            return action switch
            {
                "save" => UnsavedMode.Save,
                "discard" => UnsavedMode.Discard,
                _ => throw EditorDispatcher.Canceled(),
            };
        }

        /// <summary>
        /// requestState を作ります（ツールの名前と引数のハッシュの HMAC）。
        /// </summary>
        internal static string CreateState(byte[] key, string toolName, object args)
        {
            return StatePrefix + Convert.ToBase64String(Sign(key, toolName, args));
        }

        internal static bool VerifyState(byte[] key, string toolName, object args, string state)
        {
            if (state == null || !state.StartsWith(StatePrefix, StringComparison.Ordinal))
            {
                return false;
            }
            byte[] given;
            try
            {
                given = Convert.FromBase64String(state[StatePrefix.Length..]);
            }
            catch (FormatException)
            {
                return false;
            }
            return CryptographicOperations.FixedTimeEquals(given, Sign(key, toolName, args));
        }

        private static byte[] Sign(byte[] key, string toolName, object args)
        {
            // 引数は型に読んだものを書き直してハッシュにする（キーの順番の違いを気にしないように）
            var json = args == null ? "{}" : McpJson.Serialize(args);
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(json));
            var payload = Encoding.UTF8.GetBytes(toolName + "\n" + Convert.ToHexString(hash));
            return HMACSHA256.HashData(key, payload);
        }
    }
}
