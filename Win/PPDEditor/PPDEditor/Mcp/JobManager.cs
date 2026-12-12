using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace PPDEditor.Mcp
{
    /// <summary>
    /// 長い処理（ジョブ）の状態です。
    /// </summary>
    internal enum JobStatus
    {
        [System.Text.Json.Serialization.JsonStringEnumMemberName("running")]
        Running,
        [System.Text.Json.Serialization.JsonStringEnumMemberName("succeeded")]
        Succeeded,
        [System.Text.Json.Serialization.JsonStringEnumMemberName("failed")]
        Failed,
        [System.Text.Json.Serialization.JsonStringEnumMemberName("canceled")]
        Canceled,
    }

    /// <summary>
    /// ジョブの進み具合を受け取ります。
    /// </summary>
    internal interface IJobProgress
    {
        void Report(double progress, double? total, string message);
    }

    /// <summary>
    /// 1 つのジョブです。
    /// </summary>
    internal sealed class Job : IJobProgress, IDisposable
    {
        readonly CancellationTokenSource cancellation = new();
        readonly Lock gate = new();

        public Job(string id, string tool)
        {
            Id = id;
            Tool = tool;
            Started = DateTime.Now;
        }

        public string Id { get; }

        public string Tool { get; }

        public DateTime Started { get; }

        public DateTime? Finished { get; private set; }

        public JobStatus Status { get; private set; } = JobStatus.Running;

        public double Progress { get; private set; }

        public double? Total { get; private set; }

        public string Message { get; private set; }

        public object Result { get; private set; }

        public McpToolException Error { get; private set; }

        public CancellationToken CancellationToken
        {
            get { return cancellation.Token; }
        }

        /// <summary>
        /// 進み具合が変わったときに起こります（どのスレッドからも起こる）。
        /// </summary>
        public event Action<Job> ProgressChanged;

        public void Report(double progress, double? total, string message)
        {
            lock (gate)
            {
                Progress = progress;
                Total = total;
                Message = message;
            }
            ProgressChanged?.Invoke(this);
        }

        public void Cancel()
        {
            try
            {
                cancellation.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // 終わって消したジョブ
            }
        }

        /// <summary>
        /// 取り消しのトークンを破棄します（終わったジョブを消すときに呼ぶ）。
        /// </summary>
        public void Dispose()
        {
            cancellation.Dispose();
        }

        public void Complete(object result)
        {
            lock (gate)
            {
                Result = result;
                Status = JobStatus.Succeeded;
                Finished = DateTime.Now;
            }
        }

        public void Fail(McpToolException error)
        {
            lock (gate)
            {
                Error = error;
                Status = error.Code == ErrorCodes.Canceled ? JobStatus.Canceled : JobStatus.Failed;
                Finished = DateTime.Now;
            }
        }

        public JobInfo ToInfo()
        {
            lock (gate)
            {
                return new JobInfo
                {
                    JobId = Id,
                    Tool = Tool,
                    Status = Status,
                    Progress = Progress,
                    Total = Total,
                    Message = Message,
                    Result = Status == JobStatus.Succeeded && Result != null ? McpJson.ToElement(Result) : null,
                    Error = Error == null ? null : new ErrorInfo { Code = Error.Code, Message = Error.Message, Details = Error.Details == null ? null : McpJson.ToElement(Error.Details) },
                    ElapsedSeconds = Math.Round(((Finished ?? DateTime.Now) - Started).TotalSeconds, 1),
                };
            }
        }
    }

    /// <summary>
    /// ジョブの JSON です。
    /// </summary>
    internal sealed class JobInfo
    {
        public string JobId { get; init; }

        [Description("Tool that started the job.")]
        public string Tool { get; init; }

        public JobStatus Status { get; init; }

        public double Progress { get; init; }

        public double? Total { get; init; }

        public string Message { get; init; }

        [Description("The tool's result when status is succeeded.")]
        public System.Text.Json.JsonElement? Result { get; init; }

        [Description("The error when status is failed or canceled.")]
        public ErrorInfo Error { get; init; }

        public double ElapsedSeconds { get; init; }
    }

    /// <summary>
    /// エラーの JSON です。
    /// </summary>
    internal sealed class ErrorInfo
    {
        public string Code { get; init; }

        public string Message { get; init; }

        public System.Text.Json.JsonElement? Details { get; init; }
    }

    /// <summary>
    /// 長い処理を、待たずに始めたものを覚えておきます（最近の 20 件を、終わってから 10 分間）。
    /// </summary>
    internal sealed class JobManager
    {
        const int MaxJobs = 20;
        static readonly TimeSpan KeepTime = TimeSpan.FromMinutes(10);

        readonly Lock gate = new();
        readonly List<Job> jobs = [];
        int lastId;

        /// <summary>
        /// ジョブを始めます。処理はすぐに始まり、終わったら結果を覚えます。
        /// </summary>
        /// <param name="run">処理。進み具合と取り消しを受け取る。</param>
        public Job Start(string tool, Func<Job, Task<object>> run)
        {
            Job job;
            lock (gate)
            {
                lastId++;
                job = new Job("job-" + lastId, tool);
                jobs.Add(job);
                Cleanup();
            }
            _ = RunAsync(job, run);
            return job;
        }

        private static async Task RunAsync(Job job, Func<Job, Task<object>> run)
        {
            try
            {
                var result = await run(job).ConfigureAwait(false);
                job.Complete(result);
            }
            catch (McpToolException e)
            {
                job.Fail(e);
            }
            catch (OperationCanceledException)
            {
                job.Fail(EditorDispatcher.Canceled());
            }
            catch (Exception e)
            {
                job.Fail(new McpToolException(ErrorCodes.Internal, e.Message, new { type = e.GetType().Name }, e));
            }
        }

        public Job Find(string id)
        {
            lock (gate)
            {
                Cleanup();
                return jobs.FirstOrDefault(j => j.Id == id);
            }
        }

        public Job[] Jobs
        {
            get
            {
                lock (gate)
                {
                    Cleanup();
                    return [.. jobs];
                }
            }
        }

        /// <summary>
        /// 動いているジョブをすべて取り消します（エディターを閉じるとき）。
        /// </summary>
        public void CancelAll()
        {
            foreach (var job in Jobs.Where(j => j.Status == JobStatus.Running))
            {
                job.Cancel();
            }
        }

        // 終わってから時間が経ったものと、多すぎる古いものを消す
        private void Cleanup()
        {
            var now = DateTime.Now;
            foreach (var expired in jobs.Where(j => j.Finished is DateTime finished && now - finished > KeepTime).ToArray())
            {
                jobs.Remove(expired);
                expired.Dispose();
            }
            while (jobs.Count > MaxJobs)
            {
                var oldest = jobs.FirstOrDefault(j => j.Status != JobStatus.Running);
                if (oldest == null)
                {
                    break;
                }
                jobs.Remove(oldest);
                oldest.Dispose();
            }
        }
    }
}
