using System;
using System.Threading;

namespace PPDPlacement
{
    /// <summary>
    /// 1 回の生成の間だけ使うワーカーのスレッド。1 つのノーツの計算は小さい行列とベクトルの積がおよそ 100 回続くので、
    /// Parallel.For では呼び出しの手間が大きすぎる。ワーカーは待たずに回り続けて次の仕事を待ち、仕事 p はいつも
    /// 同じスレッドが受け持つ（各スレッドが同じ重みの行を使い続けるので、キャッシュに残りやすい）。
    /// 計算の分け方はスレッドの数で変わっても、行ごとの計算は同じなので結果は変わらない。
    /// </summary>
    internal sealed class WorkerPool : IDisposable
    {
        sealed class Job
        {
            public Action<int> Work;
            public int Remaining;
            public Exception Error;
        }

        readonly Thread[] threads;
        Job current;
        volatile bool stop;

        /// <summary>呼び出し元のスレッドを含めた数</summary>
        public int Count { get; }

        public WorkerPool(int count)
        {
            Count = Math.Max(1, count);
            threads = new Thread[Count - 1];
            for (int i = 0; i < threads.Length; i++)
            {
                int index = i + 1;
                threads[i] = new Thread(() => Loop(index))
                {
                    IsBackground = true,
                    Name = $"PPDPlacement worker {index}",
                };
                threads[i].Start();
            }
        }

        /// <summary>既定のスレッドの数（物理コアのおよその数の半分、2～8）</summary>
        public static int DefaultCount => Math.Clamp(Environment.ProcessorCount / 4, 2, 8);

        /// <summary>work(0) … work(Count - 1) を並列に実行し、すべて終わるまで待つ（work(0) は呼び出し元で実行する）</summary>
        public void Run(Action<int> work)
        {
            if (Count == 1)
            {
                work(0);
                return;
            }
            var job = new Job { Work = work, Remaining = Count - 1 };
            Volatile.Write(ref current, job);
            work(0);
            var spin = new SpinWait();
            while (Volatile.Read(ref job.Remaining) > 0) spin.SpinOnce(-1);
            if (job.Error != null) throw new AggregateException(job.Error);
        }

        void Loop(int index)
        {
            Job last = null;
            var spin = new SpinWait();
            while (!stop)
            {
                var job = Volatile.Read(ref current);
                if (job == null || job == last)
                {
                    spin.SpinOnce(-1);
                    continue;
                }
                last = job;
                spin.Reset();
                try
                {
                    job.Work(index);
                }
                catch (Exception e)
                {
                    job.Error = e;
                }
                Interlocked.Decrement(ref job.Remaining);
            }
        }

        public void Dispose()
        {
            stop = true;
            foreach (var t in threads) t.Join();
        }
    }
}
