using MessagePack;
using PPDFrameworkCore;
using PPDMultiCommon.Data;
using PPDMultiCommon.Model;
using PPDMultiCommon.Web;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;

namespace PPDMultiServer.Tcp
{
    class MenuContext : ServerContextBase
    {
        enum State
        {
            None = 0,
            Prepare = 1,
            Moved = 2,
        }
        State state = State.None;

        readonly PPDServer server;
        SongInfo currentSong;
        readonly List<string> kickedIPs;
        readonly List<UserInfo> userList;
        GameRule currentRule;
        readonly string version;
        int updateTimerID;
        int createRetryTimerID;
        // 部屋を作れなかったことを知らせたか（作れるまで何度もやり直すが、知らせるのは最初の 1 回だけ）
        bool createRoomFailed;
        volatile bool disposed;
        int pingTimerID;
        readonly Stopwatch stopWatch;
        long prepareStartTime;
        bool forceStart;

        UserInfo[] playUserList;

        public UserInfo[] UserList
        {
            get
            {
                return playUserList;
            }
        }

        public UserInfo Leader
        {
            get
            {
                return userList.FirstOrDefault(u => u.IsLeader);
            }
        }

        public MenuContext(PPDServer server)
        {
            this.server = server;
            version = FileVersionInfo.GetVersionInfo(Assembly.GetAssembly(this.GetType()).Location).FileVersion;

            kickedIPs = [];
            userList = [];
            currentRule = new GameRule();

            stopWatch = new Stopwatch();
            stopWatch.Start();

            AddProcessor<AddUserNetworkData>(networkData =>
            {
                if (networkData.Version != version)
                {
                    Host.Write(MessagePackSerializer.Serialize(new CloseConnectNetworkData { Reason = CloseConnectReason.VersionDifference }), networkData.Id);
                    return;
                }
                else if (userList.Count == 16)
                {
                    Host.Write(MessagePackSerializer.Serialize(new CloseConnectNetworkData { Reason = CloseConnectReason.MaximumCapacity }), networkData.Id);
                    return;
                }
                else if (kickedIPs.Contains(networkData.Ip))
                {
                    Host.Write(MessagePackSerializer.Serialize(new CloseConnectNetworkData { Reason = CloseConnectReason.Kicked }), networkData.Id);
                    return;
                }

                Host.Write(MessagePackSerializer.Serialize(new SendServerInfoNetworkData { Id = networkData.Id, AllowedModIds = server.AllowedModIds }), networkData.Id);
                if (currentSong != null)
                {
                    Host.Write(MessagePackSerializer.Serialize(new ChangeSongNetworkData { Hash = currentSong.Hash, Difficulty = currentSong.Difficulty }), networkData.Id);
                }
                Host.Write(MessagePackSerializer.Serialize(new ChangeGameRuleNetworkData { GameRule = currentRule }), networkData.Id);

                foreach (UserInfo tempUser in userList)
                {
                    Host.Write(MessagePackSerializer.Serialize(new AddUserNetworkData
                    {
                        Id = tempUser.ID,
                        UserName = tempUser.Name,
                        AccountId = tempUser.AccountId,
                        State = tempUser.CurrentState,
                    }), networkData.Id);
                }

                var user = AddUser((AddUserNetworkData)networkData);
                Host.WriteExceptID(MessagePackSerializer.Serialize(new AddUserNetworkData
                {
                    Id = user.ID,
                    UserName = user.Name,
                    AccountId = user.AccountId,
                    State = user.CurrentState,
                }), user.ID);
                Host.Write(MessagePackSerializer.Serialize(new ChangeLeaderNetworkData { UserId = Leader.ID }), user.ID);
                ContextManager.Logger?.AddLog(String.Format("{0}({1}) joined", user.Name, user.AccountId));
            });
            AddProcessor<DeleteUserNetworkData>(networkData =>
            {
                var user = FindUser(networkData.Id);
                if (user != null)
                {
                    DeleteUser(user);
                    Host.Write(MessagePackSerializer.Serialize(new DeleteUserNetworkData { Id = user.ID }));
                    SendCommonSongInfo();
                    ContextManager.Logger?.AddLog(String.Format("{0}({1}) leaved", user.Name, user.AccountId));
                }
            });
            AddProcessor<AddMessageNetworkData>(networkData =>
            {
                var user = FindUser(networkData.Id);
                if (user != null)
                {
                    Host.WriteExceptID(MessagePackSerializer.Serialize(new AddMessageNetworkData { Message = networkData.Message, Id = user.ID }), user.ID);
                    ContextManager.Logger?.AddLog(String.Format("{0}({1}) said '{2}'", user.Name, user.AccountId, networkData.Message));
                }
            });
            AddProcessor<AddPrivateMessageNetworkData>(networkData =>
            {
                var user = FindUser(networkData.Id);
                var targetUser = FindUser(networkData.UserId);
                if (user != null && targetUser != null)
                {
                    Host.Write(MessagePackSerializer.Serialize(new AddPrivateMessageNetworkData
                    {
                        Message = networkData.Message,
                        Id = networkData.Id,
                        UserId = networkData.UserId
                    }), networkData.UserId);
                    ContextManager.Logger?.AddLog(String.Format("{0}({1}) said to {2}({3}) '{4}'", user.Name, user.AccountId,
                            targetUser.Name, targetUser.AccountId, networkData.Message));
                }
            });
            AddProcessor<ChangeUserStateNetworkData>(networkData =>
            {
                var user = FindUser(networkData.Id);
                if (user != null)
                {
                    user.CurrentState = networkData.State;
                    Host.WriteExceptID(MessagePackSerializer.Serialize(new ChangeUserStateNetworkData { State = user.CurrentState, Id = user.ID }), user.ID);
                }
            });
            AddProcessor<HasSongNetworkData>(networkData =>
            {
                var user = FindUser(networkData.Id);
                if (user != null)
                {
                    user.HasSong = true;
                    Host.WriteExceptID(MessagePackSerializer.Serialize(new HasSongNetworkData { Id = networkData.Id }), user.ID);
                }
            });
            AddProcessor<FailedToCreateRoomNetworkData>(networkData =>
            {
                ContextManager.OnFailedToCreateRoom();
                ContextManager.Logger?.AddLog("Failed to create room");
            });
            AddProcessor<ChangeGameRuleNetworkData>(networkData =>
            {
                var user = FindUser(networkData.Id);
                if (user != null && user.IsLeader)
                {
                    if (state == State.None)
                    {
                        currentRule = networkData.GameRule;
                        Host.Write(MessagePackSerializer.Serialize(new ChangeGameRuleNetworkData { GameRule = currentRule }));
                        ContextManager.Logger?.AddLog(String.Format("Rule was changed to {0}", currentRule));
                    }
                }
            });
            AddProcessor<ChangeSongNetworkData>(networkData =>
            {
                var user = FindUser(networkData.Id);
                if (user != null && user.IsLeader)
                {
                    if (state == State.None)
                    {
                        currentSong = new SongInfo { Hash = networkData.Hash, Difficulty = networkData.Difficulty };
                        foreach (var u in userList)
                        {
                            u.HasSong = false;
                        }
                        Host.Write(MessagePackSerializer.Serialize(new ChangeSongNetworkData { Hash = networkData.Hash, Difficulty = networkData.Difficulty }));
                        ContextManager.Logger?.AddLog(String.Format("Song was changed {0}({1})",
                               GetStringArray(currentSong.Hash), currentSong.Difficulty));
                    }
                }
            });
            AddProcessor<PingNetworkData>(networkData =>
            {
                Host.Write(MessagePackSerializer.Serialize(new PingUserNetworkData { Ping = (int)(stopWatch.ElapsedMilliseconds - networkData.Time), Id = networkData.Id }));
            });
            AddProcessor<ForceStartNetworkData>(networkData =>
            {
                var user = FindUser(networkData.Id);
                if (user != null && user.IsLeader)
                {
                    forceStart = true;
                    Host.Write(MessagePackSerializer.Serialize(new ForceStartNetworkData()));
                }
            });
            AddProcessor<SendScoreListNetworkData>(networkData =>
            {
                var user = FindUser(networkData.Id);
                if (user != null)
                {
                    user.SongInfos = networkData.SongInfos;
                    SendCommonSongInfo();
                }
            });
            AddProcessor<KickUserNetworkData>(networkData =>
            {
                var user = FindUser(networkData.Id);
                var targetUser = FindUser(networkData.UserId);
                if (user != null && user.IsLeader && targetUser != null && targetUser != user)
                {
                    kickedIPs.Add(targetUser.Ip);
                    Host.Write(MessagePackSerializer.Serialize(new CloseConnectNetworkData { Reason = CloseConnectReason.Kicked }), targetUser.ID);
                    Host.WriteExceptID(MessagePackSerializer.Serialize(new KickUserNetworkData { UserId = targetUser.ID }), targetUser.ID);
                    DeleteUser(targetUser);
                    SendCommonSongInfo();
                    ContextManager.Logger?.AddLog(String.Format("{0}({1}) was kicked", targetUser.Name, targetUser.AccountId));
                }
            });
            AddProcessor<ChangeLeaderNetworkData>(networkData =>
            {
                var user = FindUser(networkData.Id);
                var targetUser = FindUser(networkData.UserId);
                if (user != null && user.IsLeader && targetUser != null && targetUser != user)
                {
                    Host.Write(MessagePackSerializer.Serialize(new ChangeLeaderNetworkData { UserId = targetUser.ID }));
                    user.IsLeader = false;
                    targetUser.IsLeader = true;
                    ContextManager.Logger?.AddLog(String.Format("Leader was changed to {0}({1})", targetUser.Name, targetUser.AccountId));
                }
            });
        }

        public override void Start()
        {
            if (ContextManager.WebManager != null)
            {
                CreateRoom();
            }
            pingTimerID = ContextManager.TimerManager.AddTimerCallBack(PingTimerCallBack, 5000, false, true);
        }

        /// <summary>
        /// 部屋を作り直すまでの時間（ミリ秒）です。
        /// </summary>
        internal const int CreateRoomRetryInterval = 15000;

        private void CreateRoom()
        {
            if (disposed)
            {
                return;
            }
            var createRoomExecutor = new CreateRoomExecutor(ContextManager.WebManager, ContextManager.RoomInfo);
            createRoomExecutor.Finished += CreateRoomExecutor_Finished;
            createRoomExecutor.Start();
        }

        private void SendCommonSongInfo()
        {
            UserInfo leader = Leader;
            if (leader != null && leader.SongInfos != null)
            {
                var list = new List<SongInfo>(leader.SongInfos);
                var removeList = new List<SongInfo>();
                foreach (UserInfo userInfo in userList)
                {
                    if (userInfo.SongInfos == null || userInfo.IsLeader)
                    {
                        continue;
                    }

                    foreach (SongInfo songInfo in list)
                    {
                        if (userInfo.SongInfos.FirstOrDefault(s => s.Difficulty == songInfo.Difficulty && CompareArray(s.Hash, songInfo.Hash)) == null)
                        {
                            removeList.Add(songInfo);
                        }
                    }
                    foreach (SongInfo songInfo in removeList)
                    {
                        list.Remove(songInfo);
                    }
                }
                Host.Write(MessagePackSerializer.Serialize(new SendScoreListNetworkData { SongInfos = [.. list] }));
            }
        }

        private static bool CompareArray(byte[] array1, byte[] array2)
        {
            if (array1.Length != array2.Length)
            {
                return false;
            }

            for (int i = 0; i < array1.Length; i++)
            {
                if (array1[i] != array2[i])
                {
                    return false;
                }
            }

            return true;
        }

        private static string GetStringArray(byte[] array)
        {
            return array.Select(b => b.ToString("X2")).Aggregate("", (s1, s2) => String.Format("{0}{1}", s1, s2));
        }

        private UserInfo AddUser(AddUserNetworkData addUserNetworkData)
        {
            var user = new UserInfo
            {
                AccountId = addUserNetworkData.AccountId,
                Name = addUserNetworkData.UserName,
                CurrentState = addUserNetworkData.State,
                IsSelf = false,
                ID = addUserNetworkData.Id,
                Ip = addUserNetworkData.Ip
            };
            userList.Add(user);
            CheckLeaderExist();
            return user;
        }

        private void DeleteUser(UserInfo user)
        {
            if (user != null)
            {
                userList.Remove(user);
            }
            if (userList.Count == 0)
            {
                kickedIPs.Clear();
                currentSong = null;
                currentRule = new GameRule();
                state = State.None;
            }
            CheckLeaderExist();
        }

        private void CheckLeaderExist()
        {
            if (Leader == null)
            {
                if (userList.Count > 0)
                {
                    var leader = userList[0];
                    userList[0].IsLeader = true;
                    Host.Write(MessagePackSerializer.Serialize(new ChangeLeaderNetworkData { UserId = leader.ID }), leader.ID);
                    ContextManager.Logger?.AddLog(String.Format("Leader was changed to {0}({1})", leader.Name, leader.AccountId));
                }
            }
        }

        private UserInfo FindUser(int id)
        {
            var user = userList.Find((tempUser) => tempUser.ID == id);
            return user;
        }

        private void CheckUserReady()
        {
            if (state == State.None && currentSong != null && userList.Count > 0)
            {
                bool ok = true;
                foreach (UserInfo userInfo in userList)
                {
                    if (userInfo.HasSong)
                    {
                        if (userInfo.CurrentState != UserState.Ready)
                        {
                            ok = false;
                            break;
                        }
                    }
                    else
                    {
                        if (!forceStart)
                        {
                            ok = false;
                            break;
                        }
                    }
                }

                if (ok && userList.Any(u => u.HasSong))
                {
                    playUserList = [.. userList.Where(u => u.HasSong)];
                    state = State.Prepare;
                    foreach (UserInfo user in playUserList)
                    {
                        user.CurrentState = UserState.NotReady;
                        Host.Write(MessagePackSerializer.Serialize(new GoToPlayPrepareNetworkData()), user.ID);
                    }
                    prepareStartTime = stopWatch.ElapsedMilliseconds;
                }
            }
        }

        private void CheckGoToPlay()
        {
            if (state == State.Prepare && stopWatch.ElapsedMilliseconds - prepareStartTime >= 5000)
            {
                state = State.Moved;
                var ids = playUserList.Select(u => u.ID).ToArray();
                foreach (UserInfo userInfo in playUserList)
                {
                    Host.Write(MessagePackSerializer.Serialize(new GoToPlayNetworkData { PlayerIds = ids }), userInfo.ID);
                }
                ContextManager.PushContext(new MainGameContext(this));
                ContextManager.Logger?.AddLog("Main game started");
            }
        }

        public override void OnChildPoped()
        {
            state = State.None;
            forceStart = false;
            foreach (var user in playUserList)
            {
                user.CurrentState = UserState.NotReady;
            }
        }

        public override void Update()
        {
            CheckUserReady();
            CheckGoToPlay();
        }

        protected override void DisposeResource()
        {
            disposed = true;
            if (ContextManager.WebManager != null)
            {
                ContextManager.TimerManager.RemoveTimerCallBack(updateTimerID);
                ContextManager.TimerManager.RemoveTimerCallBack(createRetryTimerID);
                var deleteExecutor = new DeleteRoomExecutor(ContextManager.WebManager);
                deleteExecutor.Start();
            }
            ContextManager.TimerManager.RemoveTimerCallBack(pingTimerID);
            stopWatch.Stop();
        }

        void CreateRoomExecutor_Finished(object sender, EventArgs e)
        {
            // 部屋を作るスレッドから呼ばれる。ログは書き込みが重ならないように、タイマー（Update と同じスレッド）から書く
            var executor = sender as ExecutorBase;

            if (disposed)
            {
                // 作っている間に閉じたときは、閉じたときの削除より後に作れていることがあるので、もう一度消す
                if (executor.Success)
                {
                    new DeleteRoomExecutor(ContextManager.WebManager).Start();
                }
                return;
            }

            if (!executor.Success)
            {
                // 起動直後にサイトがまだ応答しないときなど。作れるまで間を空けてやり直す
                if (!createRoomFailed)
                {
                    createRoomFailed = true;
                    ContextManager.Enqueue(new FailedToCreateRoomNetworkData());
                }
                createRetryTimerID = ContextManager.TimerManager.AddTimerCallBack(_ => CreateRoom(), CreateRoomRetryInterval, true, false);
            }
            else
            {
                if (createRoomFailed)
                {
                    createRoomFailed = false;
                    ContextManager.TimerManager.AddTimerCallBack(_ => ContextManager.Logger?.AddLog("Created room after retrying"), 1, true, false);
                }
                updateTimerID = ContextManager.TimerManager.AddTimerCallBack(UpdateTimerCallBack, 15000, false, true);
            }
        }

        void UpdateTimerCallBack(int obj)
        {
            var updateExecutor = new UpdateRoomInfoExecutor(ContextManager.WebManager, userList.Count,
                currentSong != null ? CryptographyUtility.Getx2Encoding(currentSong.Hash) : "");
            updateExecutor.Finished += UpdateExecutor_Finished;
            updateExecutor.Start();
        }

        private void UpdateExecutor_Finished(object sender, EventArgs e)
        {
            var executor = sender as ExecutorBase;

            if (!executor.Success)
            {
                var createRoomExecutor = new CreateRoomExecutor(ContextManager.WebManager, ContextManager.RoomInfo);
                createRoomExecutor.Start();
            }
        }

        void PingTimerCallBack(int obj)
        {
            Host.Write(MessagePackSerializer.Serialize(new PingNetworkData { Time = stopWatch.ElapsedMilliseconds }));
        }
    }
}
