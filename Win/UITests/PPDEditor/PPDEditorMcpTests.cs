using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Xunit;

namespace UITests.PPDEditor
{
    /// <summary>
    /// PPDEditor を -mcp で起動します（接続を確かめる設定にして）。
    /// </summary>
    public sealed class PPDEditorMcpFixture : IDisposable
    {
        public AppSession Session { get; } = AppSession.Start(Path.Combine("PPDEditor", "PPDEditor"), "PPDEditor.exe", new AppStartOptions
        {
            ExcludedFiles = ["Projects", "projectcache.dat", "PPDFramework.setting.db", "PPDUpdater.ini"],
            MainWindowTitle = "PPDEditor",
            StartupTimeout = TimeSpan.FromMinutes(1),
            Arguments = "-mcp",
            Prepare = directory =>
            {
                // 開発で使っている設定に左右されないように、MCP の設定は既定（確かめる、ログは書かない）にする
                var path = Path.Combine(directory, "PPDEditor.ini");
                var lines = File.Exists(path) ? File.ReadAllText(path).Split("\r\n") : [];
                var kept = lines.Where(l => !l.StartsWith("[EnableMcpServer]") && !l.StartsWith("[McpConfirmConnections]") && !l.StartsWith("[McpLog]") && l.Length > 0);
                File.WriteAllText(path, string.Join("\r\n", kept.Concat(["[EnableMcpServer]0", "[McpConfirmConnections]1", "[McpLog]0"])) + "\r\n");
                PPDEditorProjectTestBase.WriteSilentWave(Path.Combine(directory, "sound.wav"), seconds: 3);
                // 出力先に古い error.log が残っていることがあるので、テストで書かれたものだけを見るように消す
                File.Delete(Path.Combine(directory, "error.log"));
            },
        });

        public PPDEditorMcpFixture()
        {
            try
            {
                // 作者名がないときは、起動したときに入力のダイアログが出るので閉じる
                Session.ModalWindowsOf().FirstOrDefault()?.Close();
            }
            catch
            {
                Session.Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            Session.Dispose();
        }
    }

    /// <summary>
    /// MCP のサーバーを、中継（PPDEditorMcp.exe）を通して使うテストです。
    /// </summary>
    /// <remarks>
    /// JSON-RPC のメッセージを中継の標準入力に書き、標準出力から答えを読む。接続の確認は、エディターの帯のボタンで答える。
    /// </remarks>
    public sealed class PPDEditorMcpTests(PPDEditorMcpFixture fixture) : IClassFixture<PPDEditorMcpFixture>
    {
        static readonly TimeSpan responseTimeout = TimeSpan.FromSeconds(30);
        static readonly string[] tempoOnly = ["tempo"];
        readonly AppSession session = fixture.Session;

        const string InitializeRequest = """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"uitest","version":"1.0"}}}""";

        [Fact]
        public void Relay_AllowedConnection_ListsAndCallsTools()
        {
            using var relay = RelayProcess.Start(session);
            relay.Send(InitializeRequest);
            Answer("McpAllowButton");

            using (var initialize = relay.Read(1))
            {
                Assert.Equal("PPDEditor", initialize.RootElement.GetProperty("result").GetProperty("serverInfo").GetProperty("name").GetString());
            }
            relay.Send("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");

            relay.Send("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");
            using (var list = relay.Read(2))
            {
                var names = list.RootElement.GetProperty("result").GetProperty("tools").EnumerateArray().Select(t => t.GetProperty("name").GetString()).ToArray();
                Assert.Contains("editor_get_state", names);
                Assert.Contains("marks_add", names);
                Assert.True(names.Length >= 80, $"tools: {names.Length}");
            }

            relay.Send("""{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"editor_get_state","arguments":{}}}""");
            using (var state = relay.Read(3))
            {
                var result = state.RootElement.GetProperty("result");
                Assert.False(result.TryGetProperty("isError", out var isError) && isError.GetBoolean(), result.GetRawText());
            }

            // ステータスバーに接続を出す
            Assert.True(AppSession.WaitUntil(() => session.Find("McpStatusButton").Name.Contains("MCP")));
        }

        [Fact]
        public void Relay_DeniedConnection_ReturnsError()
        {
            using var relay = RelayProcess.Start(session);
            relay.Send(InitializeRequest);
            Answer("McpDenyButton");

            using var response = relay.Read(1);
            Assert.Equal(-32000, response.RootElement.GetProperty("error").GetProperty("code").GetInt32());
        }

        [Fact]
        public void Menu_TurnsServerOffAndOn()
        {
            Toggle();
            try
            {
                using var relay = RelayProcess.Start(session);
                relay.Send(InitializeRequest);
                using var response = relay.Read(1);
                Assert.Equal(-32000, response.RootElement.GetProperty("error").GetProperty("code").GetInt32());
            }
            finally
            {
                Toggle();
            }

            using var again = RelayProcess.Start(session);
            again.Send(InitializeRequest);
            Answer("McpAllowButton");
            using var allowed = again.Read(1);
            Assert.True(allowed.RootElement.TryGetProperty("result", out _), allowed.RootElement.GetRawText());
        }

        [Fact]
        public void Relay_EditsChartAndUndoes()
        {
            using var relay = Connect();
            var name = "mcp" + Guid.NewGuid().ToString("N")[..8];
            relay.Call(10, "project_new", new { name, moviePath = Path.Combine(session.WorkDirectory, "sound.wav"), ifUnsaved = "discard" }).Dispose();
            Assert.True(File.Exists(Path.Combine(session.WorkDirectory, "Projects", name + ".ppdproj")));

            string operationId;
            using (var add = relay.Call(11, "marks_add", new { marks = new object[] { new { type = "Square", time = 1.0, x = 100, y = 100 }, new { type = "Cross", time = 1.5, endTime = 2.0 } } }))
            {
                operationId = add.RootElement.GetProperty("operationId").GetString();
                Assert.False(string.IsNullOrEmpty(operationId));
            }
            using (var list = relay.Call(12, "marks_list", new { }))
            {
                var marks = list.RootElement.GetProperty("marks");
                Assert.Equal(2, list.RootElement.GetProperty("total").GetInt32());
                Assert.Equal("Square", marks[0].GetProperty("type").GetString());
                Assert.Equal(100, marks[0].GetProperty("x").GetSingle());
                Assert.Equal(2.0, marks[1].GetProperty("endTime").GetDouble(), 3);
            }

            // MCP の操作は、operationId で元に戻せる
            relay.Call(13, "history_undo", new { operationId }).Dispose();
            using (var list = relay.Call(14, "marks_list", new { }))
            {
                Assert.Equal(0, list.RootElement.GetProperty("total").GetInt32());
            }

            // 画面を撮ると、画像を返す
            relay.Send(RelayProcess.ToolCall(15, "editor_screenshot", new { }));
            using var screenshot = relay.Read(15);
            var content = screenshot.RootElement.GetProperty("result").GetProperty("content");
            Assert.Contains(content.EnumerateArray(), c => c.GetProperty("type").GetString() == "image");
        }

        /// <summary>
        /// モデルと同じ手順で FlowScript のコマンドを作って動かします（説明を読み、ノードを探し、簡単な形で書き、実行する）。
        /// 間違ったものは書かれず、スクリプトのメッセージボックスは画面に出ずに結果で返る。
        /// </summary>
        [Fact]
        public void Relay_WritesAndRunsFlowScriptCommand()
        {
            using var relay = Connect();
            var name = "mcp" + Guid.NewGuid().ToString("N")[..8];
            relay.Call(20, "project_new", new { name, moviePath = Path.Combine(session.WorkDirectory, "sound.wav"), ifUnsaved = "discard" }).Dispose();
            relay.Call(21, "marks_add", new { marks = new object[] { new { type = "Square", time = 1.0, x = 100, y = 100, angle = 45 }, new { type = "Cross", time = 1.5, x = 200, y = 100, angle = 90 } } }).Dispose();
            // SelectedMarks は範囲で選んだマーク
            relay.Call(19, "selection_set", new { mode = "area", from = 0.5, to = 2.0 }).Dispose();

            using (var guide = relay.Call(22, "scripts_get_guide", new { }))
            {
                Assert.Contains("Misc.EntryPoint", guide.RootElement.GetProperty("guide").GetString());
            }
            using (var search = relay.Call(23, "scripts_search_nodes", new { query = "mark rotation", kind = "command" }))
            {
                Assert.Contains(search.RootElement.GetProperty("nodes").EnumerateArray(), n => n.GetProperty("type").GetString() == "PPDEditor.Mark.SetRotation");
            }
            string[] types = ["PPDEditor.Mark.SetRotation"];
            using (var describe = relay.Call(24, "scripts_describe_nodes", new { types }))
            {
                var node = describe.RootElement.GetProperty("nodes")[0];
                Assert.Contains(node.GetProperty("valuesIn").EnumerateArray(), m => m.GetProperty("name").GetString() == "Rotation");
            }

            // 選んでいるマークの角度を 0 にして、確かめるメッセージを出すコマンド
            var nodes = new object[]
            {
                new { id = 1, type = "Misc.EntryPoint" },
                new { id = 2, type = "PPDEditor.Layer.All" },
                new { id = 3, type = "Repeat.Foreach" },
                new { id = 4, type = "PPDEditor.Layer.Value" },
                new { id = 5, type = "Repeat.Foreach" },
                new { id = 6, type = "PPDEditor.Mark.SetRotation", values = new { Rotation = 0 } },
                new { id = 7, type = "PPDEditor.MessageBox.Show", values = new { Text = "rotate?", Caption = "Check", Button = "YesNo" } },
            };
            string[] flows = ["1.Start -> 7.In", "1.Start -> 3.In", "2.All -> 3.Enumerable", "3.Loop -> 5.In", "3.Value -> 4.Layer", "4.SelectedMarks -> 5.Enumerable", "5.Loop -> 6.In", "5.Value -> 6.Mark"];
            var path = "Commands/" + name;
            try
            {
                // 名前を間違えたものは書かない
                relay.Send(RelayProcess.ToolCall(25, "scripts_write", new { path, create = true, graph = new { nodes, flows = flows.Append("5.Loop -> 6.Run").ToArray() } }));
                using (var refused = relay.Read(25))
                {
                    var result = refused.RootElement.GetProperty("result");
                    Assert.True(result.GetProperty("isError").GetBoolean());
                    Assert.Contains("unknown_member", result.GetProperty("content")[0].GetProperty("text").GetString());
                }
                Assert.False(File.Exists(Path.Combine(session.WorkDirectory, "Commands", name + ".fsml")));

                using (var written = relay.Call(26, "scripts_write", new { path, create = true, graph = new { nodes, flows } }))
                {
                    Assert.True(written.RootElement.GetProperty("created").GetBoolean());
                    Assert.Equal("command", written.RootElement.GetProperty("kind").GetString());
                }
                using (var read = relay.Call(27, "scripts_read", new { path }))
                {
                    var graph = read.RootElement.GetProperty("graph");
                    Assert.Equal(7, graph.GetProperty("nodes").GetArrayLength());
                    Assert.Equal(flows, graph.GetProperty("flows").EnumerateArray().Select(f => f.GetString()));
                    Assert.False(read.RootElement.TryGetProperty("errors", out _), read.RootElement.GetRawText());
                }
                // 書いたファイルは、エディターのタブで開ける（位置が付いている）
                relay.Call(31, "scripts_manage", new { action = "open", path }).Dispose();
                Assert.Empty(session.ModalWindowsOf());
                Assert.False(File.Exists(Path.Combine(session.WorkDirectory, "error.log")));
                using (var listed = relay.Call(32, "scripts_list", new { }))
                {
                    Assert.Contains(listed.RootElement.GetProperty("scripts").EnumerateArray(), s => s.GetProperty("path").GetString() == path && s.TryGetProperty("open", out var open) && open.GetBoolean());
                }

                using (var run = relay.Call(28, "commands_run", new { path }))
                {
                    var root = run.RootElement;
                    Assert.True(root.GetProperty("finished").GetBoolean(), root.GetRawText());
                    Assert.False(root.TryGetProperty("error", out _), root.GetRawText());
                    Assert.Contains(root.GetProperty("messages").EnumerateArray(), m => m.GetString() == "[Check] rotate? (answered Yes)");
                    Assert.False(string.IsNullOrEmpty(root.GetProperty("operationId").GetString()));
                }
                // メッセージボックスは出ない
                Assert.Empty(session.ModalWindowsOf());
                using (var list = relay.Call(29, "marks_list", new { }))
                {
                    Assert.All(list.RootElement.GetProperty("marks").EnumerateArray(), m => Assert.Equal(0, m.GetProperty("angle").GetDouble(), 3));
                }
            }
            finally
            {
                File.Delete(Path.Combine(session.WorkDirectory, "Commands", name + ".fsml"));
            }
        }

        /// <summary>
        /// すべてのツールを、空の引数で呼びます（譜面のあるプロジェクトを開いたところで）。
        /// 引数のエラーなどは返してよいが、内部のエラー（例外）と、予定にないダイアログは出さない。
        /// </summary>
        [Fact]
        public void Relay_AllToolsWithEmptyArguments_HaveNoInternalErrors()
        {
            // エディターを終わらせるもの、ゲームや自動配置（モデルのダウンロード）を始めるものは呼ばない
            string[] excluded = ["editor_exit", "game_start", "autoplace_run", "commands_run", "project_publish", "project_publish_mod"];
            using var relay = Connect();
            relay.Send("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");
            string[] names;
            using (var list = relay.Read(2))
            {
                names = [.. list.RootElement.GetProperty("result").GetProperty("tools").EnumerateArray().Select(t => t.GetProperty("name").GetString()).Where(n => !excluded.Contains(n))];
            }

            // ツールの一覧を読めていなければ、何も確かめていないことになる
            Assert.True(names.Length > 80, $"tools: {names.Length}");
            var problems = new List<string>();
            var id = 100;
            void CallAll(string phase)
            {
                foreach (var name in names)
                {
                    relay.Send(RelayProcess.ToolCall(++id, name, new { }));
                    using var response = relay.Read(id);
                    if (response.RootElement.TryGetProperty("error", out var protocolError))
                    {
                        problems.Add($"{phase} {name}: protocol {protocolError.GetRawText()}");
                    }
                    else
                    {
                        var result = response.RootElement.GetProperty("result");
                        if (result.TryGetProperty("isError", out var isError) && isError.GetBoolean())
                        {
                            var text = result.GetProperty("content")[0].GetProperty("text").GetString();
                            using var error = JsonDocument.Parse(text);
                            var code = error.RootElement.GetProperty("error").GetProperty("code").GetString();
                            if (code is "internal" or "unexpected_dialog")
                            {
                                problems.Add($"{phase} {name}: {text}");
                            }
                        }
                    }
                    // 予定にないダイアログが残っていたら閉じる（ほかのツールを止めないように）
                    foreach (var modal in session.ModalWindowsOf())
                    {
                        problems.Add($"{phase} {name}: dialog [{modal.Title}] {modal.ClassName} {modal.BoundingRectangle} {string.Join(",", modal.FindAllDescendants().Take(8).Select(d => d.ControlType + ":" + d.Name))}");
                        session.CloseWindow(modal);
                    }
                    session.WaitForNoModal();
                    // 致命的なエラーのダイアログを閉じると error.log が書かれるので、場所を知らせる
                    var log = Path.Combine(session.WorkDirectory, "error.log");
                    if (File.Exists(log))
                    {
                        problems.Add($"{phase} {name}: error.log {string.Join(" | ", File.ReadAllLines(log).Where(l => l.Contains(" at ")).Take(6))}");
                        File.Delete(log);
                    }
                }
            }

            relay.Call(3, "project_new", new { name = "empty" + Guid.NewGuid().ToString("N")[..8], moviePath = Path.Combine(session.WorkDirectory, "sound.wav"), ifUnsaved = "discard" }).Dispose();
            relay.Call(4, "marks_add", new { marks = new object[] { new { type = "Square", time = 0.5 }, new { type = "Circle", time = 1.0, endTime = 1.5 }, new { type = "Up", time = 2.0 } } }).Dispose();
            CallAll("project");
            Assert.True(problems.Count == 0, string.Join("\n", problems));
        }

        /// <summary>
        /// モデルが曲から譜面を作るときの手順を通します（曲を解析し、レイヤーの BPM と最初の拍を合わせ、拍の単位で置き、確かめる）。
        /// 置けるが困ること（曲の後、画面の外）は、結果のメッセージと marks_check で知らせる。
        /// </summary>
        [Fact]
        public void Relay_AnalyzesSongAndChecksChart()
        {
            const double bpm = 128, firstBeat = 0.42;
            var wave = Path.Combine(session.WorkDirectory, "click" + Guid.NewGuid().ToString("N")[..8] + ".wav");
            WriteClickWave(wave, bpm, firstBeat, seconds: 20);
            using var relay = Connect();
            relay.Call(40, "project_new", new { name = "chart" + Guid.NewGuid().ToString("N")[..8], moviePath = wave, ifUnsaved = "discard" }).Dispose();

            double foundBpm, foundFirstBeat;
            using (var analysis = relay.Call(41, "audio_analyze", new { include = tempoOnly }))
            {
                var tempo = analysis.RootElement.GetProperty("tempo");
                foundBpm = tempo.GetProperty("bpm").GetDouble();
                foundFirstBeat = tempo.GetProperty("firstBeat").GetDouble();
                Assert.Equal(bpm, foundBpm, 0.05);
                // 小節の頭は拍の単位でずれることがあるので、拍の位置だけを見る
                var beat = 60 / bpm;
                var offset = (foundFirstBeat - firstBeat) / beat;
                Assert.Equal(0, (offset - Math.Round(offset)) * beat, 0.005);
                Assert.True(tempo.GetProperty("stable").GetBoolean());
            }

            // 最初の拍の時間（秒）で設定でき、レイヤーのグリッドが曲に合う
            relay.Call(42, "layers_update", new { bpm = foundBpm, firstBeat = foundFirstBeat }).Dispose();
            using (var grid = relay.Call(43, "audio_analyze", new { include = tempoOnly, grid = "layer" }))
            {
                var layerGrid = grid.RootElement.GetProperty("layerGrid");
                Assert.Equal(foundFirstBeat, layerGrid.GetProperty("firstBeat").GetDouble(), 0.001);
                Assert.True(layerGrid.GetProperty("stable").GetBoolean(), layerGrid.GetRawText());
            }

            // 拍の単位で置く。曲の後と画面の外は、置けるがメッセージで知らせる
            using (var add = relay.Call(44, "marks_add", new
            {
                timeMode = "beats",
                marks = new object[]
                {
                    new { type = "Circle", time = 0.0, x = 400, y = 225 },
                    new { type = "Cross", time = 2.0, x = 900, y = 225 },
                    new { type = "Square", time = 100.0, x = 400, y = 225 },
                },
            }))
            {
                var messages = add.RootElement.GetProperty("messages").EnumerateArray().Select(m => m.GetString()).ToArray();
                Assert.True(messages.Length == 2, string.Join(" / ", messages));
            }
            using (var list = relay.Call(45, "marks_list", new { timeMode = "beats", from = 0, to = 4, format = "compact" }))
            {
                var columns = list.RootElement.GetProperty("columns").EnumerateArray().Select(c => c.GetString()).ToList();
                var rows = list.RootElement.GetProperty("rows");
                Assert.Equal(2, rows.GetArrayLength());
                Assert.Equal(2.0, rows[1][columns.IndexOf("beat")].GetDouble(), 3);
                Assert.Equal(foundFirstBeat + 2 * 60 / foundBpm, rows[1][columns.IndexOf("time")].GetDouble(), 3);
            }

            // 遊ぶときに困るところを、まとめて返す
            using (var check = relay.Call(46, "marks_check", new { }))
            {
                var codes = check.RootElement.GetProperty("problems").EnumerateArray().Select(p => p.GetProperty("code").GetString()).ToArray();
                Assert.Contains("after_end", codes);
                Assert.Contains("edge", codes);
            }

            // 見つからないマークは、近くのマークを教える
            relay.Send(RelayProcess.ToolCall(47, "marks_update", new { updates = new[] { new { mark = new { type = "Cross", time = foundFirstBeat + 2 * 60 / foundBpm + 0.05 }, set = new { x = 300 } } } }));
            using (var response = relay.Read(47))
            {
                var result = response.RootElement.GetProperty("result");
                Assert.True(result.GetProperty("isError").GetBoolean());
                using var error = JsonDocument.Parse(result.GetProperty("content")[0].GetProperty("text").GetString());
                var body = error.RootElement.GetProperty("error");
                Assert.Equal("not_found", body.GetProperty("code").GetString());
                var nearest = body.GetProperty("details").GetProperty("nearest");
                Assert.Contains(nearest.EnumerateArray(), m => m.GetProperty("type").GetString() == "Cross");
            }
        }

        /// <summary>
        /// レイヤーをファイルに書き出し、プログラムで直して読み込みます（マークの JSON を引数や結果に入れずに、多くのマークを処理する）。
        /// 書き出したものをそのまま読み込むと同じマークに戻り、範囲を書き出したときはその範囲だけが置き換わる。
        /// </summary>
        [Fact]
        public void Relay_ExportsEditsAndImportsLayerFile()
        {
            using var relay = Connect();
            var folder = Path.Combine(session.WorkDirectory, "layerfiles" + Guid.NewGuid().ToString("N")[..8]);
            relay.Call(60, "project_new", new { name = "file" + Guid.NewGuid().ToString("N")[..8], moviePath = Path.Combine(session.WorkDirectory, "sound.wav"), ifUnsaved = "discard" }).Dispose();
            relay.Call(61, "layers_update", new { bpm = 147.3, firstBeat = 0.3 }).Dispose();
            relay.Call(62, "marks_add", new
            {
                timeMode = "beats",
                marks = new object[]
                {
                    new { type = "Circle", time = 0.0, x = 100, y = 100, angle = 33.3 },
                    new { type = "Cross", time = 1.0, x = 200, y = 100, parameters = new Dictionary<string, string> { ["speed"] = "1.5" } },
                    new { type = "Square", time = 2.0, endTime = 3.5, x = 300, y = 100 },
                    new { type = "Up", time = 4.25, x = 400, y = 100 },
                },
            }).Dispose();
            var original = MarksJson(relay, 64);

            // 書き出す（拍で）。エディターのフォルダーは読むだけの場所なので、書くときはエディターで確かめる。
            // このフォルダーを常に許すと、あとの書き出しはもう確かめない
            var path = Path.Combine(folder, "layer.json");
            relay.Send(RelayProcess.ToolCall(65, "layers_export", new { path, timeMode = "beats" }));
            Answer("McpAllowFolderButton");
            using (var response = relay.Read(65))
            {
                var result = response.RootElement.GetProperty("result");
                Assert.False(result.TryGetProperty("isError", out var isError) && isError.GetBoolean(), result.GetRawText());
                Assert.Equal(4, result.GetProperty("structuredContent").GetProperty("count").GetInt32());
            }
            // 同じ名前のファイルは overwrite がないと書かない
            var text = File.ReadAllText(path);
            Assert.Contains("\"time\":4.25,", text);
            Assert.Contains("\"speed\":\"1.5\"", text);
            Assert.Equal("invalid_argument", ErrorCode(relay, 66, "layers_export", new { path }, out var message));
            Assert.Contains(path, message);
            Assert.Equal("invalid_argument", ErrorCode(relay, 67, "layers_export", new { path = "relative.json" }, out _));

            // プログラムで直す: 右に 50 動かし、1 拍目を消し、6 拍目を足す
            var file = System.Text.Json.Nodes.JsonNode.Parse(text);
            var marks = file["marks"].AsArray();
            foreach (var mark in marks)
            {
                mark["x"] = mark["x"].GetValue<double>() + 50;
            }
            marks.RemoveAt(1);
            marks.Add(new System.Text.Json.Nodes.JsonObject { ["type"] = "Triangle", ["time"] = 6 });
            var edited = Path.Combine(folder, "edited.json");
            File.WriteAllText(edited, file.ToJsonString());

            // 試すだけなら変えない
            using (var dryRun = relay.Call(68, "layers_import", new { path = edited, dryRun = true }))
            {
                Assert.Equal(4, dryRun.RootElement.GetProperty("removed").GetInt32());
                Assert.Equal(4, dryRun.RootElement.GetProperty("added").GetInt32());
                Assert.True(dryRun.RootElement.GetProperty("dryRun").GetBoolean());
            }
            Assert.Equal(original, MarksJson(relay, 69));

            string operationId;
            using (var import = relay.Call(70, "layers_import", new { path = edited }))
            {
                Assert.Equal(4, import.RootElement.GetProperty("removed").GetInt32());
                Assert.Equal(4, import.RootElement.GetProperty("added").GetInt32());
                operationId = import.RootElement.GetProperty("operationId").GetString();
            }
            using (var list = relay.Call(71, "marks_list", new { timeMode = "beats", includeParameters = true }))
            {
                var rows = list.RootElement.GetProperty("marks").EnumerateArray().ToArray();
                Assert.Equal(["Circle", "Square", "Up", "Triangle"], rows.Select(r => r.GetProperty("type").GetString()));
                Assert.Equal([150f, 350f, 450f, 400f], rows.Select(r => r.GetProperty("x").GetSingle()));
                Assert.Equal(6.0, rows[3].GetProperty("beat").GetDouble(), 6);
                Assert.Equal(33.3, rows[0].GetProperty("angle").GetDouble(), 3);
            }

            // 書き出したものをそのまま読み込むと、同じマークに戻る
            relay.Call(72, "history_undo", new { operationId }).Dispose();
            Assert.Equal(original, MarksJson(relay, 73));
            relay.Call(74, "layers_import", new { path }).Dispose();
            Assert.Equal(original, MarksJson(relay, 75));

            // 新しいレイヤーに読み込む。ID がほかのマークと同じなら知らせる
            int layerCount;
            using (var layers = relay.Call(63, "layers_list", new { }))
            {
                layerCount = layers.RootElement.GetProperty("layers").GetArrayLength();
            }
            using (var copy = relay.Call(76, "layers_import", new { path, newLayer = true, name = "copy" }))
            {
                Assert.Equal("copy", copy.RootElement.GetProperty("layer").GetProperty("name").GetString());
                Assert.Contains(copy.RootElement.GetProperty("messages").EnumerateArray(), m => m.GetString().Contains("renumber"));
                Assert.Equal(0, copy.RootElement.GetProperty("layer").GetProperty("index").GetInt32());
                relay.Call(77, "history_undo", new { operationId = copy.RootElement.GetProperty("operationId").GetString() }).Dispose();
            }
            using (var layers = relay.Call(78, "layers_list", new { }))
            {
                Assert.Equal(layerCount, layers.RootElement.GetProperty("layers").GetArrayLength());
            }

            // 範囲を書き出すと、読み込んだときにその範囲だけが置き換わる（ここではマークを全部消したファイル）
            var part = Path.Combine(folder, "part.json");
            using (var export = relay.Call(79, "layers_export", new { path = part, timeMode = "beats", from = 0, to = 1 }))
            {
                Assert.Equal(2, export.RootElement.GetProperty("count").GetInt32());
            }
            var partFile = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(part));
            partFile["marks"].AsArray().Clear();
            File.WriteAllText(part, partFile.ToJsonString());
            using (var import = relay.Call(80, "layers_import", new { path = part }))
            {
                Assert.Equal(2, import.RootElement.GetProperty("removed").GetInt32());
            }
            using (var list = relay.Call(81, "marks_list", new { }))
            {
                Assert.Equal(["Square", "Up"], list.RootElement.GetProperty("marks").EnumerateArray().Select(r => r.GetProperty("type").GetString()));
            }

            // 多くのマーク（ほかのマークと重なるものは onConflict で決める）
            var many = Path.Combine(folder, "many.json");
            var lines = Enumerable.Range(0, 20000).Select(i => $"{{\"type\":\"{(MarkTypeName)(i % 10)}\",\"time\":{(i / 10 * 0.01 + 0.001).ToString(System.Globalization.CultureInfo.InvariantCulture)},\"x\":{i % 800}}}");
            File.WriteAllText(many, "{\"format\":\"ppdeditor-layer\",\"version\":1,\"marks\":[\n" + string.Join(",\n", lines) + "]}");
            var stopwatch = Stopwatch.StartNew();
            using (var import = relay.Call(82, "layers_import", new { path = many, mode = "merge", onConflict = "skip" }))
            {
                Assert.Equal(20000, import.RootElement.GetProperty("added").GetInt32() + import.RootElement.GetProperty("skipped").GetInt32());
                Assert.True(import.RootElement.GetProperty("skipped").GetInt32() > 0);
            }
            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10), stopwatch.Elapsed.ToString());
            var exported = Path.Combine(folder, "many-out.json");
            using (var export = relay.Call(83, "layers_export", new { path = exported }))
            {
                Assert.True(export.RootElement.GetProperty("count").GetInt32() > 19000);
            }

            // ファイルの形は、リソースでも読める
            relay.Send("""{"jsonrpc":"2.0","id":84,"method":"resources/read","params":{"uri":"ppdeditor://schemas/layer-file"}}""");
            using var schema = relay.Read(84);
            Assert.Contains("ppdeditor-layer", schema.RootElement.GetProperty("result").GetProperty("contents")[0].GetProperty("text").GetString());
        }

        enum MarkTypeName
        {
            Square,
            Cross,
            Circle,
            Triangle,
            Left,
            Down,
            Right,
            Up,
            R,
            L,
        }

        // 選んでいるレイヤーのマーク（パラメーターを含む）の JSON
        private static string MarksJson(RelayProcess relay, int id)
        {
            using var list = relay.Call(id, "marks_list", new { includeParameters = true });
            return list.RootElement.GetProperty("marks").GetRawText();
        }

        // エラーになるツールを呼んで、エラーのコードを返す
        [Fact]
        public void Relay_FileOutsideAllowedPlaces_AsksTheUser()
        {
            using var relay = Connect();
            var suffix = Guid.NewGuid().ToString("N")[..8];

            // ネットワークのパスは、開こうとせずに断る（Windows の認証の情報を相手に渡さない）
            Assert.Equal("invalid_argument", ErrorCode(relay, 90, "audio_analyze", new { path = @"\\localhost\c$\a.wav" }, out _));
            // エディターの設定ファイルには書かせない（確認を切る設定を書き換えられないように）
            relay.Call(91, "project_new", new { name = "access" + suffix, moviePath = Path.Combine(session.WorkDirectory, "sound.wav"), ifUnsaved = "discard" }).Dispose();
            Assert.Equal("access_denied", ErrorCode(relay, 92, "files_save", new { kind = "ini", path = Path.Combine(session.WorkDirectory, "PPDEditor.ini"), overwrite = true }, out _));

            // エディターのフォルダーの外は、エディターで確かめる。拒否すると access_denied で、書かない
            var outside = Path.Combine(Path.GetDirectoryName(session.WorkDirectory), "outside" + suffix + ".png");
            try
            {
                relay.Send(RelayProcess.ToolCall(93, "editor_screenshot", new { target = "window", maxWidth = 64, saveTo = outside }));
                Answer("McpDenyButton");
                Assert.Equal("access_denied", ReadErrorCode(relay, 93, out var message));
                Assert.Contains(outside, message);
                Assert.False(File.Exists(outside));

                // 許すと書く。読み取りだけのツールなので、同じファイルはもう上書きしない
                relay.Send(RelayProcess.ToolCall(94, "editor_screenshot", new { target = "window", maxWidth = 64, saveTo = outside }));
                Answer("McpAllowButton");
                using (var response = relay.Read(94))
                {
                    var result = response.RootElement.GetProperty("result");
                    Assert.False(result.TryGetProperty("isError", out var isError) && isError.GetBoolean(), result.GetRawText());
                }
                Assert.True(File.Exists(outside));
                Assert.Equal("invalid_argument", ErrorCode(relay, 95, "editor_screenshot", new { target = "window", maxWidth = 64, saveTo = outside }, out _));
                // 画像のほかの拡張子は書かない
                Assert.Equal("invalid_argument", ErrorCode(relay, 96, "editor_screenshot", new { target = "window", maxWidth = 64, saveTo = outside + ".cmd" }, out _));
            }
            finally
            {
                File.Delete(outside);
            }
        }

        private static string ErrorCode(RelayProcess relay, int id, string name, object arguments, out string message)
        {
            relay.Send(RelayProcess.ToolCall(id, name, arguments));
            return ReadErrorCode(relay, id, out message);
        }

        private static string ReadErrorCode(RelayProcess relay, int id, out string message)
        {
            using var response = relay.Read(id);
            var result = response.RootElement.GetProperty("result");
            Assert.True(result.TryGetProperty("isError", out var isError) && isError.GetBoolean(), result.GetRawText());
            using var error = JsonDocument.Parse(result.GetProperty("content")[0].GetProperty("text").GetString());
            message = error.RootElement.GetProperty("error").GetProperty("message").GetString();
            return error.RootElement.GetProperty("error").GetProperty("code").GetString();
        }

        // 拍ごとに短い音を鳴らす（小節の頭は低い音）WAV を書く
        private static void WriteClickWave(string path, double bpm, double firstBeat, double seconds)
        {
            const int rate = 22050;
            var samples = new double[(int)(seconds * rate)];
            var beat = 60 / bpm;
            var index = 0;
            for (var time = firstBeat; time < seconds - 0.3; time += beat, index++)
            {
                var start = (int)Math.Round(time * rate);
                var frequency = index % 4 == 0 ? 60 : 400;
                for (int i = 0; i < 0.2 * rate && start + i < samples.Length; i++)
                {
                    var t = (double)i / rate;
                    samples[start + i] += Math.Sin(2 * Math.PI * frequency * t) * Math.Exp(-t / 0.04) * 0.7;
                }
            }
            using var writer = new BinaryWriter(File.Create(path));
            writer.Write(Encoding.ASCII.GetBytes("RIFF"));
            writer.Write(36 + samples.Length * 2);
            writer.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
            writer.Write(16);
            writer.Write((short)1);
            writer.Write((short)1);
            writer.Write(rate);
            writer.Write(rate * 2);
            writer.Write((short)2);
            writer.Write((short)16);
            writer.Write(Encoding.ASCII.GetBytes("data"));
            writer.Write(samples.Length * 2);
            foreach (var sample in samples)
            {
                writer.Write((short)Math.Round(Math.Clamp(sample, -1, 1) * short.MaxValue));
            }
        }

        // 中継を起動して、接続を許して initialize を済ませる
        private RelayProcess Connect()
        {
            var relay = RelayProcess.Start(session);
            relay.Send(InitializeRequest);
            Answer("McpAllowButton");
            relay.Read(1).Dispose();
            relay.Send("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
            return relay;
        }

        // 確認の帯（接続、ファイルの場所）のボタンを押す
        private void Answer(string automationId)
        {
            // 前のテストで隠れた帯のボタンが、まだ UI Automation に残っていることがあるので、見えているものだけを押す。
            // 帯の中身が変わってから少しの間は押せないので、押せるようになるのを待つ
            var button = FlaUI.Core.Tools.Retry.WhileNull(() =>
            {
                var found = session.MainWindow.FindFirstDescendant(cf => cf.ByAutomationId(automationId));
                return found != null && !found.IsOffscreen && found.BoundingRectangle.Width > 0 && found.IsEnabled ? found : null;
            }, TimeSpan.FromSeconds(30), ignoreException: true).Result ?? throw new InvalidOperationException(automationId + " が出ません。");
            button.Patterns.Invoke.Pattern.Invoke();
        }

        // その他のメニューの「MCP サーバー」を押す
        private void Toggle()
        {
            var item = session.FindMenuItem("OthersMenu", "McpServerMenuItem");
            var before = item.Patterns.Toggle.Pattern.ToggleState.Value;
            item.Patterns.Toggle.Pattern.Toggle();
            Assert.True(AppSession.WaitUntil(() => item.Patterns.Toggle.Pattern.ToggleState.Value != before));
            session.FindMenuItem("OthersMenu").Collapse();
        }

        /// <summary>
        /// 中継のプロセスです。標準出力を別のスレッドで 1 行ずつ読みます。
        /// </summary>
        sealed class RelayProcess : IDisposable
        {
            readonly Process process;
            readonly BlockingCollection<string> lines = [];
            readonly ConcurrentQueue<string> errors = new();

            private RelayProcess(Process process)
            {
                this.process = process;
                process.OutputDataReceived += (sender, e) =>
                {
                    if (e.Data != null)
                    {
                        lines.Add(e.Data);
                    }
                };
                process.BeginOutputReadLine();
                process.ErrorDataReceived += (sender, e) =>
                {
                    if (e.Data != null)
                    {
                        errors.Enqueue(e.Data);
                    }
                };
                process.BeginErrorReadLine();
            }

            public static RelayProcess Start(AppSession session)
            {
                var process = Process.Start(new ProcessStartInfo(Path.Combine(session.WorkDirectory, "PPDEditorMcp.exe"), $"--pid {session.ProcessId}")
                {
                    UseShellExecute = false,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = new UTF8Encoding(false),
                    StandardInputEncoding = new UTF8Encoding(false),
                    CreateNoWindow = true,
                });
                ChildProcessJob.Add(process.Id);
                return new RelayProcess(process);
            }

            public static string ToolCall(int id, string name, object arguments)
            {
                return JsonSerializer.Serialize(new { jsonrpc = "2.0", id, method = "tools/call", @params = new { name, arguments } });
            }

            /// <summary>
            /// ツールを呼んで、成功したら structuredContent を返します。
            /// </summary>
            public JsonDocument Call(int id, string name, object arguments)
            {
                Send(ToolCall(id, name, arguments));
                using var response = Read(id);
                var result = response.RootElement.GetProperty("result");
                var text = result.GetProperty("content")[0].GetProperty("text").GetString();
                Assert.False(result.TryGetProperty("isError", out var isError) && isError.GetBoolean(), name + ": " + text);
                return JsonDocument.Parse(result.GetProperty("structuredContent").GetRawText());
            }

            public void Send(string json)
            {
                process.StandardInput.Write(json + "\n");
                process.StandardInput.Flush();
            }

            /// <summary>
            /// id の答えを待って返します（ほかのメッセージは捨てる）。
            /// </summary>
            public JsonDocument Read(int id)
            {
                var stopwatch = Stopwatch.StartNew();
                while (stopwatch.Elapsed < responseTimeout)
                {
                    if (!lines.TryTake(out var line, responseTimeout - stopwatch.Elapsed))
                    {
                        break;
                    }
                    var document = JsonDocument.Parse(line);
                    if (document.RootElement.TryGetProperty("id", out var value) && value.ValueKind == JsonValueKind.Number && value.GetInt32() == id
                        && !document.RootElement.TryGetProperty("method", out _))
                    {
                        return document;
                    }
                    document.Dispose();
                }
                throw new TimeoutException($"id {id} の答えが来ません。終了: {process.HasExited} 標準エラー: {string.Join(" / ", errors)}");
            }

            public void Dispose()
            {
                try
                {
                    // 標準入力を閉じると、中継は終わる
                    process.StandardInput.Close();
                    if (!process.WaitForExit(5000))
                    {
                        process.Kill();
                    }
                }
                catch (InvalidOperationException)
                {
                }
                process.Dispose();
                lines.Dispose();
            }
        }
    }
}
