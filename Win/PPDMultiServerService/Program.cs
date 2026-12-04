using ErrorHandle;
using System;
using System.IO;
using System.ServiceProcess;

namespace PPDMultiServerService
{
    static class Program
    {
        /// <summary>
        /// 部屋情報の XML の、指定しなかったときのパスです（exe と同じフォルダー）。
        /// </summary>
        const string DefaultRoomInfoPath = "MultiRoomInfo.xml";

        /// <summary>
        /// アプリケーションのメイン エントリ ポイントです。
        /// 使い方: PPDMultiServerService [standalone] [部屋情報の XML]
        /// </summary>
        static void Main(string[] args)
        {
            var errorHandler = new ErrorHandler();
            errorHandler.Initialize();
            try
            {
                var standalone = args.Length > 0 && args[0] == "standalone";
                var rest = standalone ? args[1..] : args;
                var roomInfoPath = rest.Length > 0 ? rest[0] : DefaultRoomInfoPath;

                if (standalone)
                {
                    Console.WriteLine("Working as standalone mode");
                    var service = new Service(roomInfoPath);
                    try
                    {
                        service.StartStandalone();
                    }
                    catch (Exception e) when (e is FileNotFoundException || e is InvalidDataException || e is InvalidOperationException)
                    {
                        // 設定の間違いや部屋を開けなかったときは、Fatal Error のダイアログを出さずにメッセージだけ出して終わる
                        Console.Error.WriteLine(e.Message);
                        Environment.ExitCode = 1;
                        return;
                    }
                    Console.ReadLine();
                    service.Stop();
                    return;
                }

                ServiceBase.Run(new Service(roomInfoPath));
            }
            catch (Exception e)
            {
                errorHandler.ProcessError(e);
            }
        }
    }
}
