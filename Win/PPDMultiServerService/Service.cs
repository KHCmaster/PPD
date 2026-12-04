using PPDFrameworkCore;
using PPDMultiCommon.Web;
using PPDMultiServer.Tcp;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.ServiceProcess;
using System.Threading;

namespace PPDMultiServerService
{
    public partial class Service : ServiceBase
    {
        PPDServer[] servers;
        Thread updateThread;
        GameTimer gameTimer;
        TimerManager timerManager;
        DateTime lastGCDateTime = DateTime.Now;
        Logger logger;

        // サービスが止まったときに sc query の WIN32_EXIT_CODE に出る値（Win32 のエラー コード）
        const int ErrorFileNotFound = 2;
        const int ErrorInvalidData = 13;

        readonly string roomInfoPath;

        /// <summary>
        /// サービスを作ります。
        /// </summary>
        /// <param name="roomInfoPath">部屋情報の XML のパス。相対パスは exe のフォルダーから探します。</param>
        public Service(string roomInfoPath)
        {
            InitializeComponent();
            this.roomInfoPath = roomInfoPath;
        }

        /// <summary>
        /// サービスとしてではなく、コンソールですぐに部屋を作ります。
        /// </summary>
        public void StartStandalone()
        {
            OnStart(null);
        }

        /// <summary>
        /// 部屋を作ります。部屋情報が間違っているときや部屋を開けなかったときは、作りかけた部屋を閉じてから例外を投げます。
        /// サービスのときは ServiceBase がこの例外を受けて、イベント ログに書き、サービスを「停止」にします
        /// （部屋が 1 つも無いのに「実行中」のままにならないように）。
        /// </summary>
        protected override void OnStart(string[] args)
        {
            var started = new List<PPDServer>();
            try
            {
                // サービスは System32 で動くので、相対パスは今のフォルダーではなく exe のフォルダーから探す
                var roomInfoPath = Path.GetFullPath(this.roomInfoPath, AppContext.BaseDirectory);
                if (!File.Exists(roomInfoPath))
                {
                    ExitCode = ErrorFileNotFound;
                    throw new FileNotFoundException($"roomInfoPath {roomInfoPath} does not exist.", roomInfoPath);
                }

                // 部屋の一覧が間違っていてもログに残せるように、ログのフォルダーを先に読む
                ServiceRoomInfo[] rooms;
                string logDir;
                try
                {
                    logDir = ServiceRoomInfo.ParseLogDir(roomInfoPath);
                    if (!String.IsNullOrEmpty(logDir))
                    {
                        logDir = Path.GetFullPath(logDir, AppContext.BaseDirectory);
                        Directory.CreateDirectory(logDir);
                        logger = new Logger(logDir, "service.log");
                    }
                    rooms = ServiceRoomInfo.Parse(roomInfoPath);
                }
                catch (InvalidDataException)
                {
                    ExitCode = ErrorInvalidData;
                    throw;
                }

                gameTimer = new GameTimer();
                timerManager = new TimerManager(gameTimer);
                foreach (var room in rooms)
                {
                    var server = new PPDServer(room.Port, room.RegisterToPPD ? new WebManager() : null,
                        new RoomInfo(room.UserName, room.RoomName, room.Password, room.Port), timerManager, logDir, room.AllowedModIds);
                    server.FailedToCreateRoom += Server_FailedToCreateRoom;
                    started.Add(server);
                    try
                    {
                        server.Start();
                    }
                    catch (Exception e)
                    {
                        throw new InvalidOperationException($"Failed to start room {room.Port}: {e.Message}", e);
                    }
                    Thread.Sleep(1000);
                    logger?.AddLog($"Room {room.Port} Started");
                }
                servers = [.. started];
                updateThread = ThreadManager.Instance.GetThread(UpdateImpl);
                updateThread.Start();
            }
            catch (Exception e)
            {
                logger?.AddLog(e.Message);
                logger?.AddLog(e.StackTrace);

                // OnStart が失敗すると OnStop は呼ばれないので、開いた部屋はここで閉じる
                foreach (var server in started)
                {
                    server.Close();
                }
                servers = null;
                ThreadManager.Instance.Dispose();
                logger?.Dispose();
                logger = null;
                throw;
            }
        }

        void Server_FailedToCreateRoom(object sender, EventArgs e)
        {
            var message = String.Format("Failed to create room {0}", ((PPDServer)sender).RoomInfo.RoomName);
            Console.WriteLine(message);
            logger?.AddLog(message);
        }

        protected override void OnStop()
        {
            if (servers != null)
            {
                lock (servers)
                {
                    foreach (PPDServer server in servers)
                    {
                        server.Close();
                    }
                }
                servers = null;
            }
            ThreadManager.Instance.Dispose();
            logger?.AddLog("Stopped");
            logger?.Dispose();
            logger = null;
        }

        private void UpdateImpl()
        {
            try
            {
                while (true)
                {
                    timerManager.Update();
                    foreach (PPDServer server in servers)
                    {
                        server.Update();
                    }
                    ThreadManager.Instance.Update();
                    CheckGC();
                    Thread.Sleep(1);
                }
            }
            catch (ThreadAbortException)
            {

            }
        }

        private void CheckGC()
        {
            lock (servers)
            {
                if (DateTime.Now - lastGCDateTime > TimeSpan.FromHours(1) && servers.Sum(s => s.ConnectionCount) == 0)
                {
                    GC.Collect();
                    lastGCDateTime = DateTime.Now;
                }
            }
        }
    }
}
