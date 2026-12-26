using System;
using System.Collections.Concurrent;
using System.Threading;
using Zdtx.Core;

namespace Zdtx.Tia
{
    // 专用 MTA 工作线程 + 串行队列（防卡死第一件事）。
    // Openness 对象绑定创建它的线程，后台 STA 无消息泵会让 IPC 握手静默卡死；
    // 全部 Openness 调用排队进这一个 MTA 线程串行执行，博途本身也串行。
    // 超时/取消的任务标记 Abandoned：还没轮到的绝不执行（防超时后迟到双写，
    // 如 import 超时后又在后台真跑一遍）；已在跑的取消不了，结果丢弃并明示。
    public sealed class MtaWorker : IDisposable
    {
        private enum JobState { Queued, Running, Abandoned, Done }

        private sealed class Job
        {
            public Func<string> Work;
            public string Result;
            public Exception Error;
            public JobState State = JobState.Queued;
            public readonly ManualResetEventSlim Done = new ManualResetEventSlim(false);
        }

        private readonly BlockingCollection<Job> _queue = new BlockingCollection<Job>();
        private readonly Thread _thread;
        private volatile bool _busy;

        public bool Busy => _busy;
        public int Queued => _queue.Count;

        public MtaWorker()
        {
            _thread = new Thread(Loop)
            {
                IsBackground = true,
                Name = "tia-openness-mta"
            };
            _thread.SetApartmentState(ApartmentState.MTA);
            _thread.Start();
        }

        private void Loop()
        {
            foreach (Job job in _queue.GetConsumingEnumerable())
            {
                lock (job)
                {
                    if (job.State == JobState.Abandoned)
                    {
                        // 超时/取消时还在排队：跳过执行，绝不迟到双写。
                        job.Done.Set();
                        continue;
                    }
                    job.State = JobState.Running;
                }
                _busy = true;
                try { job.Result = job.Work(); }
                catch (Exception ex) { job.Error = ex; }
                finally
                {
                    _busy = false;
                    lock (job)
                    {
                        if (job.State == JobState.Running)
                            job.State = JobState.Done;
                    }
                    job.Done.Set();
                }
            }
        }

        public string Run(Func<string> work, string what) =>
            Run(work, what, null, 0);

        // 同步等待结果。等待期间轮询取消信号；超时/取消先标记 Abandoned 再抛，
        // 保证排队中的任务之后不会被执行。timeoutSeconds<=0 用配置值
        // （自检传小值验证 Abandoned 语义）。
        public string Run(Func<string> work, string what,
            Func<bool> isCancelled, int timeoutSeconds)
        {
            var job = new Job { Work = work };
            _queue.Add(job);
            int timeout = timeoutSeconds > 0 ? timeoutSeconds : Config.TimeoutSeconds;
            var deadline = DateTime.UtcNow.AddSeconds(timeout);
            while (!job.Done.Wait(100))
            {
                bool cancelled = false;
                try { cancelled = isCancelled != null && isCancelled(); }
                catch { }
                if (cancelled)
                {
                    bool wasRunning = Abandon(job);
                    throw new TiaException(
                        what + " 已取消" + (wasRunning
                            ? "（已在博途里执行，取消不了，结果已丢弃）"
                            : "（未开始执行，已从队列移除）") + "。",
                        "调 status 确认状态后再决定是否重试。",
                        ErrorCodes.Cancelled);
                }
                if (DateTime.UtcNow >= deadline)
                {
                    bool wasRunning = Abandon(job);
                    throw new TiaException(
                        what + " 超过 " + timeout + " 秒未完成。最常见原因：" +
                        "博途弹了 Openness 授权窗没人点。" +
                        (wasRunning ? "该调用已在执行、结果将丢弃。"
                                    : "该调用未开始执行、已从队列移除，不会迟到执行。"),
                        "请用户看博途窗口，点允许（Yes to all 以后不再弹）；" +
                        "然后调 status 确认状态，不要立刻重复调 " + what + "。",
                        ErrorCodes.Timeout);
                }
            }
            if (job.Error != null) throw job.Error;
            return job.Result;
        }

        // 返回标记前是否已在运行。
        private static bool Abandon(Job job)
        {
            lock (job)
            {
                bool running = job.State == JobState.Running;
                if (job.State == JobState.Queued || running)
                    job.State = JobState.Abandoned;
                return running;
            }
        }

        public void Dispose()
        {
            _queue.CompleteAdding();
            _thread.Join(TimeSpan.FromSeconds(5));
            _queue.Dispose();
        }
    }
}
