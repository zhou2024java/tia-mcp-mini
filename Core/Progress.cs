using System;
using System.Threading;

namespace Zdtx.Core
{
    // 长操作进度（MCP notifications/progress）+ 取消检查，均为 AsyncLocal：
    // 并发工具调用各带各的 token，不再用全局静态 Sink 互相串话。
    // 注意 AsyncLocal 不会流进 MtaWorker 的专用线程，TiaSession 入队前捕获、
    // 在工作线程里用 RunWith 恢复，业务层只管 Report / IsCancelled。
    public static class Progress
    {
        private static readonly AsyncLocal<Action<string>> SinkLocal =
            new AsyncLocal<Action<string>>();
        private static readonly AsyncLocal<Func<bool>> CancelledLocal =
            new AsyncLocal<Func<bool>>();

        public static Action<string> CurrentSink => SinkLocal.Value;
        public static Func<bool> CurrentCancelled => CancelledLocal.Value;

        public static bool IsCancelled
        {
            get
            {
                try { return CancelledLocal.Value != null && CancelledLocal.Value(); }
                catch { return false; }
            }
        }

        public static void Report(string stage)
        {
            try { SinkLocal.Value?.Invoke(stage); } catch { }
        }

        // 在当前执行上下文里绑定 sink/取消检查跑一段，跑完恢复原值。
        public static string RunWith(Action<string> sink, Func<bool> cancelled,
            Func<string> work)
        {
            var oldSink = SinkLocal.Value;
            var oldCancelled = CancelledLocal.Value;
            SinkLocal.Value = sink;
            CancelledLocal.Value = cancelled;
            try { return work(); }
            finally
            {
                SinkLocal.Value = oldSink;
                CancelledLocal.Value = oldCancelled;
            }
        }

        public static void SetForCurrentCall(Action<string> sink,
            Func<bool> cancelled)
        {
            SinkLocal.Value = sink;
            CancelledLocal.Value = cancelled;
        }
    }
}
