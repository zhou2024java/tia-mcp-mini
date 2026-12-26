using System;
using System.Collections.Concurrent;
using System.Threading;
using Zdtx.Core;

namespace Zdtx.Tia
{
    // 专用 MTA 工作线程 + 串行队列（防卡死第一件事）。
    // Openness 对象绑定创建它的线程，后台 STA 无消息泵会让 IPC 握手静默卡死；
    // 全部 Openness 调用排队进这一个 MTA 线程串行执行，博途本身也串行。
    public sealed class MtaWorker : IDisposable
    {
        private sealed class Job
        {
            public Func<string> Work;
            public string Result;
            public Exception Error;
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
                _busy = true;
                try { job.Result = job.Work(); }
                catch (Exception ex) { job.Error = ex; }
                finally { _busy = false; job.Done.Set(); }
            }
        }

        // 同步等待结果，超时抛带下一步的错误。超时不取消已在跑的 Openness 调用
        // （取消不了），但把「可能在等授权弹窗」明确告诉模型和用户，不静默挂起。
        public string Run(Func<string> work, string what)
        {
            var job = new Job { Work = work };
            _queue.Add(job);
            int timeout = Config.TimeoutSeconds;
            if (!job.Done.Wait(TimeSpan.FromSeconds(timeout)))
                throw new TiaException(
                    what + " 超过 " + timeout + " 秒未完成。最常见原因：博途弹了 Openness 授权窗没人点。",
                    "请用户看博途窗口，点允许（Yes to all 以后不再弹）；然后调 status 确认状态，不要重复调 " + what + "（可能仍在执行，重复导入会双写）。",
                    ErrorCodes.Timeout);
            if (job.Error != null) throw job.Error;
            return job.Result;
        }

        public void Dispose()
        {
            _queue.CompleteAdding();
            _thread.Join(TimeSpan.FromSeconds(5));
            _queue.Dispose();
        }
    }
}
