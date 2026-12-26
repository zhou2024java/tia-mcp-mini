using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Zdtx.Core;

namespace Zdtx.Mcp
{
    // 手写极简 MCP（JSON-RPC 2.0 over stdio，一行一条消息）。
    // 实现 initialize / ping / tools/list / tools/call / notifications/*。
    // tools/call 异步派发：长操作（导出/编译）期间 stdin 不堵，
    // 能收 notifications/cancelled；Openness 串行由 MtaWorker 保证。
    // progress：客户端给 _meta.progressToken 才发 notifications/progress，节流 1 秒。
    // 工具错误 isError=true 回模型（带 code 与下一步），协议错误才用 JSON-RPC error。
    // 结果带 structuredContent 小摘要 + text 全文（旧客户端兼容）。
    public sealed class StdioServer
    {
        private const int MaxLineLength = 1024 * 1024;
        private readonly ToolRegistry _tools;
        private readonly JavaScriptSerializer _json =
            new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        private readonly object _writeGate = new object();
        private readonly HashSet<string> _cancelled = new HashSet<string>();
        private readonly HashSet<string> _inFlight = new HashSet<string>();
        private volatile bool _stopping;
        // stdio 明确 UTF-8（无 BOM）：中文项目名/块名不靠系统代码页猜。
        private readonly TextReader _stdin = new StreamReader(
            Console.OpenStandardInput(), new UTF8Encoding(false));
        private readonly TextWriter _stdout = new StreamWriter(
            Console.OpenStandardOutput(), new UTF8Encoding(false));

        public StdioServer(ToolRegistry tools) { _tools = tools; }
        public void Stop() => _stopping = true;

        public void Run()
        {
            string line;
            while (!_stopping && (line = _stdin.ReadLine()) != null)
            {
                if (line.Trim().Length == 0) continue;
                if (line.Length > MaxLineLength)
                {
                    Log.Warn("收到超长行 " + line.Length + " 字符，已丢弃。");
                    continue;
                }
                Dictionary<string, object> req;
                try { req = _json.Deserialize<Dictionary<string, object>>(line); }
                catch (Exception ex)
                {
                    Log.Warn("bad json: " + ex.Message);
                    Error(null, -32700, "parse error");
                    continue;
                }
                if (req == null) { Error(null, -32600, "invalid request"); continue; }
                Handle(req);
            }
            Log.Info("stdin 关闭，退出。");
        }

        // 只回本服务器真支持的协议版本：客户端版本在支持表里就用它，
        // 否则回最新支持版，让客户端决定是否继续，不假装支持未知版本。
        private static readonly string[] SupportedVersions =
            { "2025-06-18", "2025-03-26", "2024-11-05" };

        public static string NegotiateVersion(string clientVersion)
        {
            if (clientVersion != null &&
                Array.IndexOf(SupportedVersions, clientVersion) >= 0)
                return clientVersion;
            return SupportedVersions[0];
        }

        private void Handle(Dictionary<string, object> req)
        {
            object id = req.ContainsKey("id") ? req["id"] : null;
            string method = req.ContainsKey("method") ? req["method"] as string : null;
            var parms = req.ContainsKey("params")
                ? req["params"] as Dictionary<string, object> : null;
            try
            {
                switch (method)
                {
                    case "initialize":
                        string clientVer = parms != null && parms.ContainsKey("protocolVersion")
                            ? parms["protocolVersion"] as string : null;
                        Reply(id, new Dictionary<string, object>
                        {
                            ["protocolVersion"] = NegotiateVersion(clientVer),
                            ["capabilities"] = new Dictionary<string, object>
                            {
                                ["tools"] = new Dictionary<string, object>
                                    { ["listChanged"] = false }
                            },
                            ["serverInfo"] = new Dictionary<string, object>
                            {
                                ["name"] = "tia-mcp-mini",
                                ["title"] = "博途 V21 极简 MCP",
                                ["version"] = Config.Version
                            },
                            ["instructions"] =
                                "博途 V21 极简 MCP。先 connect，再 export_all 读全部到本地文件夹，" +
                                "读 index.md 地图后用 search 定位、按需读文件；改完先 import_changed dryRun 预览再实跑。" +
                                "连不上先 doctor。永不下载到 PLC。"
                        });
                        break;
                    case "ping":
                        Reply(id, new Dictionary<string, object>());
                        break;
                    case "tools/list":
                        Reply(id, new Dictionary<string, object>
                            { ["tools"] = _tools.List() });
                        break;
                    case "tools/call":
                        // 异步：不堵 stdin，取消通知能进来。
                        if (id != null)
                            lock (_cancelled) _inFlight.Add(id.ToString());
                        ThreadPool.QueueUserWorkItem(_ => CallTool(id, parms));
                        break;
                    case "notifications/cancelled":
                        object rid = parms != null && parms.ContainsKey("requestId")
                            ? parms["requestId"] : null;
                        // 取消集合只跟踪 in-flight：已完成/未知 id 的取消直接丢，
                        // 不让集合无限涨，也不误伤之后复用的 id。
                        if (rid != null)
                            lock (_cancelled)
                                if (_inFlight.Contains(rid.ToString()))
                                    _cancelled.Add(rid.ToString());
                        Log.Info("收到取消请求 requestId=" + rid +
                                 "（安全点生效，已进 Openness 的调用不强杀）");
                        break;
                    default:
                        if (method != null && method.StartsWith("notifications/")) break;
                        if (id != null) Error(id, -32601, "method not found: " + method);
                        break;
                }
            }
            catch (Exception ex)
            {
                Log.Error("handle " + method + ": " + ex.Message);
                if (id != null) Error(id, -32603, ex.Message);
            }
        }

        private void CallTool(object id, Dictionary<string, object> parms)
        {
            string name = parms != null && parms.ContainsKey("name")
                ? parms["name"] as string : null;
            var args = parms != null && parms.ContainsKey("arguments")
                ? parms["arguments"] as Dictionary<string, object> : null;
            object progressToken = null;
            var meta = parms != null && parms.ContainsKey("_meta")
                ? parms["_meta"] as Dictionary<string, object> : null;
            if (meta != null && meta.ContainsKey("progressToken"))
                progressToken = meta["progressToken"];

            int step = 0;
            DateTime lastSent = DateTime.MinValue;
            Action<string> sink = null;
            if (progressToken != null)
                sink = stage =>
                {
                    if ((DateTime.Now - lastSent).TotalMilliseconds < 1000) return;
                    lastSent = DateTime.Now;
                    Notify("notifications/progress", new Dictionary<string, object>
                    {
                        ["progressToken"] = progressToken,
                        ["progress"] = ++step,
                        ["message"] = stage
                    });
                };
            // AsyncLocal 绑定本次调用：并发调用进度/取消互不串话。
            Progress.SetForCurrentCall(sink, () =>
            {
                if (id == null) return false;
                lock (_cancelled) return _cancelled.Contains(id.ToString());
            });
            try
            {
                lock (_cancelled)
                    if (id != null && _cancelled.Contains(id.ToString()))
                    {
                        Log.Info("工具 " + name + " 在执行前被取消。");
                        return; // 被取消的请求不再回正常响应
                    }
                string text = _tools.Call(name, args);
                Reply(id, ToolResult(text, false));
            }
            catch (Exception ex)
            {
                Log.Warn("tool " + name + " failed: " + ex.Message);
                Reply(id, ToolResult(Envelope.Fail(ex), true));
            }
            finally
            {
                Progress.SetForCurrentCall(null, null);
                if (id != null)
                    lock (_cancelled)
                    {
                        _inFlight.Remove(id.ToString());
                        _cancelled.Remove(id.ToString());
                    }
            }
        }

        private static Dictionary<string, object> ToolResult(string text, bool isError)
        {
            string headline = Text.Truncate(text.Split('\n')[0], 300);
            string code = isError ? ExtractCode(headline) : "ok";
            return new Dictionary<string, object>
            {
                ["content"] = new object[]
                {
                    new Dictionary<string, object>
                        { ["type"] = "text", ["text"] = text }
                },
                ["structuredContent"] = new Dictionary<string, object>
                {
                    ["ok"] = !isError,
                    ["headline"] = headline,
                    ["code"] = code
                },
                ["isError"] = isError
            };
        }

        private static string ExtractCode(string headline)
        {
            int a = headline.IndexOf('['), b = headline.IndexOf(']');
            return a >= 0 && b > a ? headline.Substring(a + 1, b - a - 1) : "internal";
        }

        private void Reply(object id, object result) => Send(new Dictionary<string, object>
            { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result });

        private void Error(object id, int code, string message) =>
            Send(new Dictionary<string, object>
            {
                ["jsonrpc"] = "2.0", ["id"] = id,
                ["error"] = new Dictionary<string, object>
                    { ["code"] = code, ["message"] = message }
            });

        private void Notify(string method, object parms) =>
            Send(new Dictionary<string, object>
                { ["jsonrpc"] = "2.0", ["method"] = method, ["params"] = parms });

        private void Send(Dictionary<string, object> msg)
        {
            lock (_writeGate)
            {
                _stdout.WriteLine(_json.Serialize(msg));
                _stdout.Flush();
            }
        }
    }
}
