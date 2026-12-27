using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Zdtx.Mcp;
using Zdtx.Tia;

namespace Zdtx.Core
{
    // --selftest：无博途也能跑的自检，验证协议层与文件层逻辑。
    // 明早联调前先跑这个，红了先修这里再碰真博途。
    public static class SelfTest
    {
        public static int Run()
        {
            int pass = 0, fail = 0;
            void Check(string name, Func<bool> test)
            {
                try
                {
                    bool ok = test();
                    Console.Error.WriteLine((ok ? "PASS " : "FAIL ") + name);
                    if (ok) pass++; else fail++;
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine("FAIL " + name + ": " + ex.Message);
                    fail++;
                }
            }

            Check("工具清单固定 7 个且顺序稳定", () =>
            {
                using (var tia = new TiaSession())
                {
                    var list = new ToolRegistry(tia).List();
                    return list.Length == 7 &&
                        ((Dictionary<string, object>)list[1])["name"].ToString() == "connect";
                }
            });
            Check("一键准备配置片段零环境变量", () =>
            {
                string json = Setup.McpJson(@"C:\tools\tia-mcp-mini.exe");
                return json.Contains("tia-mcp-mini.exe") && !json.Contains("env") &&
                    json.Contains("\\\\tools");
            });
            Check("未知工具报错带可用清单", () =>
            {
                using (var tia = new TiaSession())
                {
                    try { new ToolRegistry(tia).Call("nope", null); return false; }
                    catch (TiaException ex) { return ex.NextStep != null; }
                }
            });
            Check("参数类型校验", () =>
            {
                using (var tia = new TiaSession())
                {
                    try
                    {
                        new ToolRegistry(tia).Call("connect",
                            new Dictionary<string, object> { ["projectPath"] = 123 });
                        return false;
                    }
                    catch (TiaException) { return true; }
                }
            });
            Check("路径白名单拒绝工作目录外", () =>
            {
                try { PathGuard.RequireInsideWorkDir(@"C:\Windows\evil", "测试"); return false; }
                catch (TiaException) { return true; }
            });
            Check("manifest 哈希与 diff", () =>
            {
                string dir = Path.Combine(Path.GetTempPath(), "tia-mcp-selftest-" +
                    Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(dir);
                try
                {
                    File.WriteAllText(Path.Combine(dir, "a.s7dcl"), "v1");
                    Manifest.Save(dir, Manifest.Scan(dir));
                    if (Manifest.Diff(dir).Item1.Count != 0) return false;
                    File.WriteAllText(Path.Combine(dir, "a.s7dcl"), "v2");
                    return Manifest.Diff(dir).Item1.Count == 1;
                }
                finally { Directory.Delete(dir, true); }
            });
            Check("index 地图生成", () =>
            {
                string dir = Path.Combine(Path.GetTempPath(), "tia-mcp-selftest-" +
                    Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(dir);
                try
                {
                    File.WriteAllText(Path.Combine(dir, "Main.s7dcl"), "call Motor");
                    File.WriteAllText(Path.Combine(dir, "Motor.s7dcl"), "fb");
                    string index = IndexBuilder.Build(dir, "test", null);
                    return File.ReadAllText(index).Contains("Main -> Motor");
                }
                finally { Directory.Delete(dir, true); }
            });
            Check("Openness 路径解析不抛错", () => OpennessLoader.Dir.Length > 0);
            Check("错误信封带下一步", () =>
                Envelope.Fail(new TiaException("x", "y")).Contains("下一步: y"));
            Check("错误带分类 code", () =>
                Envelope.Fail(new TiaException("x", "y", ErrorCodes.StateChanged))
                    .Contains("error[state_changed]"));
            Check("search 命中与截断", () =>
            {
                string dir = Path.Combine(Path.GetTempPath(), "tia-mcp-selftest-" +
                    Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(dir);
                try
                {
                    File.WriteAllText(Path.Combine(dir, "Main.s7dcl"),
                        "Motor_Start := TRUE;\nMotor_Stop := FALSE;");
                    string r = SourceSearch.Search(dir, "Motor", 1);
                    return r.Contains("命中 2 处") && r.Contains("只显示前 1 处");
                }
                finally { Directory.Delete(dir, true); }
            });
            Check("diff 预览增删行", () =>
            {
                string dir = Path.Combine(Path.GetTempPath(), "tia-mcp-selftest-" +
                    Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(dir);
                try
                {
                    File.WriteAllText(Path.Combine(dir, "a.s7dcl"), "v1\nkeep");
                    Manifest.Save(dir, Manifest.Scan(dir));
                    DiffPreview.SaveBase(dir);
                    File.WriteAllText(Path.Combine(dir, "a.s7dcl"), "v2\nkeep");
                    string r = DiffPreview.Preview(dir,
                        new List<string> { "a.s7dcl" });
                    return r.Contains("+1 / -1");
                }
                finally { Directory.Delete(dir, true); }
            });
            Check("语言识别 LAD/SCL/mixed", () =>
            {
                string dir = Path.Combine(Path.GetTempPath(), "tia-mcp-selftest-" +
                    Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(dir);
                try
                {
                    string f = Path.Combine(dir, "x.s7dcl");
                    File.WriteAllText(f, "{ S7_Language := \"LAD\" } NETWORK RUNG wire#1");
                    if (IndexBuilder.DetectLanguage(f) != "LAD") return false;
                    File.WriteAllText(f, "BEGIN END");
                    return IndexBuilder.DetectLanguage(f) == "SCL";
                }
                finally { Directory.Delete(dir, true); }
            });
            Check("meta 映射往返", () =>
            {
                string dir = Path.Combine(Path.GetTempPath(), "tia-mcp-selftest-" +
                    Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(dir);
                try
                {
                    Manifest.SaveMeta(dir, new Dictionary<string, string>
                        { ["PLC/blocks/Main.s7dcl"] = "PLC|block||LAD|F" });
                    return Manifest.LoadMeta(dir)["PLC/blocks/Main.s7dcl"]
                        .EndsWith("|F");
                }
                finally { Directory.Delete(dir, true); }
            });
            Check("只读模式拦截导入", () =>
            {
                Environment.SetEnvironmentVariable("TIA_MCP_READ_ONLY", "1");
                try
                {
                    using (var tia = new TiaSession())
                    {
                        try { new ToolRegistry(tia).Call("import_changed", null); return false; }
                        catch (TiaException ex)
                        { return ex.Code == ErrorCodes.WriteDisabled; }
                    }
                }
                finally { Environment.SetEnvironmentVariable("TIA_MCP_READ_ONLY", null); }
            });


            // ---- v0.4.0 P0 回归 ----
            Check("Scan 排除 .backups/.staging/xref/点目录", () =>
            {
                string dir = Path.Combine(Path.GetTempPath(), "tia-mcp-selftest-" +
                    Guid.NewGuid().ToString("N"));
                try
                {
                    Directory.CreateDirectory(Path.Combine(dir, ".backups"));
                    Directory.CreateDirectory(Path.Combine(dir, ".staging"));
                    Directory.CreateDirectory(Path.Combine(dir, "PLC", ".hidden"));
                    File.WriteAllText(Path.Combine(dir, ".backups", "b.xml"), "x");
                    File.WriteAllText(Path.Combine(dir, ".staging", "s.xml"), "x");
                    File.WriteAllText(Path.Combine(dir, "PLC", ".hidden", "h.xml"), "x");
                    File.WriteAllText(Path.Combine(dir, "xref.md"), "x");
                    File.WriteAllText(Path.Combine(dir, "index.md"), "x");
                    File.WriteAllText(Path.Combine(dir, "PLC", "Main.s7dcl"), "x");
                    var scan = Manifest.Scan(dir);
                    return scan.Count == 1 && scan.ContainsKey("PLC/Main.s7dcl");
                }
                finally { Directory.Delete(dir, true); }
            });
            Check("未知参数 dryrun 拼错报错列合法键", () =>
            {
                using (var tia = new TiaSession())
                {
                    try
                    {
                        new ToolRegistry(tia).Call("import_changed",
                            new Dictionary<string, object> { ["dryrun"] = true });
                        return false;
                    }
                    catch (TiaException ex)
                    {
                        return ex.Code == ErrorCodes.InvalidParams &&
                               ex.NextStep.Contains("dryRun");
                    }
                }
            });
            Check("manifest 损坏报错停手", () =>
            {
                string dir = Path.Combine(Path.GetTempPath(), "tia-mcp-selftest-" +
                    Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(dir);
                try
                {
                    File.WriteAllText(Path.Combine(dir, Manifest.FileName), "{坏");
                    try { Manifest.Load(dir); return false; }
                    catch (TiaException ex)
                    { return ex.Message.Contains("损坏"); }
                }
                finally { Directory.Delete(dir, true); }
            });
            Check("meta 损坏报错停手", () =>
            {
                string dir = Path.Combine(Path.GetTempPath(), "tia-mcp-selftest-" +
                    Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(dir);
                try
                {
                    File.WriteAllText(Path.Combine(dir, Manifest.MetaName), "不是json");
                    try { Manifest.LoadMeta(dir); return false; }
                    catch (TiaException) { return true; }
                }
                finally { Directory.Delete(dir, true); }
            });
            Check("原子写不留临时文件", () =>
            {
                string dir = Path.Combine(Path.GetTempPath(), "tia-mcp-selftest-" +
                    Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(dir);
                try
                {
                    Manifest.Save(dir, new Dictionary<string, string>
                        { ["a.s7dcl"] = "abc" });
                    Manifest.Save(dir, new Dictionary<string, string>
                        { ["a.s7dcl"] = "def" });
                    return Manifest.Load(dir)["a.s7dcl"] == "def" &&
                           Directory.GetFiles(dir, ".tmp-*").Length == 0;
                }
                finally { Directory.Delete(dir, true); }
            });
            Check("导出同步删陈旧+用户改过保留副本", () =>
            {
                string dir = Path.Combine(Path.GetTempPath(), "tia-mcp-selftest-" +
                    Guid.NewGuid().ToString("N"));
                string staging = Path.Combine(dir, ".staging");
                try
                {
                    Directory.CreateDirectory(Path.Combine(dir, "PLC"));
                    Directory.CreateDirectory(Path.Combine(staging, "PLC"));
                    File.WriteAllText(Path.Combine(dir, "PLC", "Old.s7dcl"), "old");
                    File.WriteAllText(Path.Combine(dir, "PLC", "Edited.s7dcl"), "mine");
                    File.WriteAllText(Path.Combine(staging, "PLC", "Main.s7dcl"), "new");
                    var r = ExportSync.Sync(staging, dir,
                        new List<string> { "PLC/Edited.s7dcl" });
                    return !File.Exists(Path.Combine(dir, "PLC", "Old.s7dcl")) &&
                           !File.Exists(Path.Combine(dir, "PLC", "Edited.s7dcl")) &&
                           r.PreservedEdited.Count == 1 &&
                           File.Exists(Path.Combine(r.PreservedDir,
                               "PLC", "Edited.s7dcl")) &&
                           File.Exists(Path.Combine(dir, "PLC", "Main.s7dcl"));
                }
                finally { Directory.Delete(dir, true); }
            });
            Check("导入分类: 只读跳过/F文本拒绝/监控拒绝/画面可导", () =>
            {
                var meta = new Dictionary<string, string>
                {
                    ["PLC/blocks/F.s7dcl"] = "PLC|block||LAD|F|",
                    ["PLC/watch/W.xml"] = "PLC|watch||-|-|",
                    ["HMI/hmi/screens/S.xml"] = "HMI|hmi-classic-screen||-|-|",
                };
                var changed = new List<string>
                {
                    "hardware.md", "PLC/hmi/a.json", "PLC/blocks/X.s7res",
                    "PLC/blocks/F.s7dcl", "PLC/watch/W.xml",
                    "HMI/hmi/screens/S.xml", "PLC/blocks/Main.s7dcl",
                };
                var plan = ImportPlan.Classify(changed, meta);
                return ImportPlan.Rels(plan, ImportPlan.Verdict.Skipped).Count == 3 &&
                       ImportPlan.Rels(plan, ImportPlan.Verdict.Rejected).Count == 2 &&
                       ImportPlan.Rels(plan, ImportPlan.Verdict.Importable).Count == 2;
            });
            Check("READ_ONLY 支持 true/1", () =>
                Config.IsTrue("true") && Config.IsTrue("True") &&
                Config.IsTrue("1") && !Config.IsTrue("0") &&
                !Config.IsTrue("yes") && !Config.IsTrue(null));
            Check("export/compile 注解非 readOnly", () =>
            {
                using (var tia = new TiaSession())
                {
                    foreach (object t in new ToolRegistry(tia).List())
                    {
                        var tool = (Dictionary<string, object>)t;
                        string name = tool["name"].ToString();
                        if (name != "export_all" && name != "compile") continue;
                        var ann = (Dictionary<string, object>)tool["annotations"];
                        if ((bool)ann["readOnlyHint"]) return false;
                    }
                    return true;
                }
            });
            Check("版本 0.4.0", () => Config.Version == "0.4.0");
            Check("initialize 只回支持版本", () =>
                StdioServer.NegotiateVersion("2024-11-05") == "2024-11-05" &&
                StdioServer.NegotiateVersion("2099-01-01") != "2099-01-01" &&
                StdioServer.NegotiateVersion(null) != null);
            Check("EnumValue 失败 fail-closed", () =>
            {
                try
                {
                    Reflect.EnumValue(null,
                        "Siemens.Engineering.SW.ImportDocumentOptions", "Override");
                    return false;
                }
                catch (TiaException) { return true; }
            });
            Check("outDir 禁等于工作目录根", () =>
            {
                string old = Environment.GetEnvironmentVariable("TIA_MCP_WORKDIR");
                string dir = Path.Combine(Path.GetTempPath(), "tia-mcp-selftest-" +
                    Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(dir);
                Environment.SetEnvironmentVariable("TIA_MCP_WORKDIR", dir);
                try
                {
                    try { PathGuard.RequireExportDir(dir); return false; }
                    catch (TiaException) { return true; }
                }
                finally
                {
                    Environment.SetEnvironmentVariable("TIA_MCP_WORKDIR", old);
                    Directory.Delete(dir, true);
                }
            });
            Check("search 默认20且 limit 钳上限", () =>
            {
                string dir = Path.Combine(Path.GetTempPath(), "tia-mcp-selftest-" +
                    Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(dir);
                try
                {
                    var lines = new List<string>();
                    for (int i = 0; i < 80; i++) lines.Add("Motor_" + i);
                    File.WriteAllText(Path.Combine(dir, "Main.s7dcl"),
                        string.Join("\n", lines));
                    string def = SourceSearch.Search(dir, "Motor", 0);
                    string big = SourceSearch.Search(dir, "Motor", 9999);
                    return def.Contains("只显示前 20 处") &&
                           big.Contains("只显示前 " + Config.MaxSearchResults + " 处");
                }
                finally { Directory.Delete(dir, true); }
            });
            Check("MtaWorker 取消的排队任务不执行", () =>
            {
                using (var worker = new MtaWorker())
                {
                    var gate = new ManualResetEventSlim(false);
                    var started = new ManualResetEventSlim(false);
                    bool secondRan = false;
                    var first = new Thread(() => worker.Run(() =>
                    {
                        started.Set();
                        gate.Wait(10000);
                        return "first";
                    }, "first"));
                    first.Start();
                    started.Wait(5000);
                    bool cancelled = false;
                    try
                    {
                        worker.Run(() => { secondRan = true; return "second"; },
                            "second", () => true, 30);
                    }
                    catch (TiaException ex)
                    { cancelled = ex.Code == ErrorCodes.Cancelled; }
                    gate.Set();
                    first.Join(5000);
                    Thread.Sleep(300);
                    return cancelled && !secondRan;
                }
            });
            Check("doctor 有 x 项时 headline 非 ok", () =>
            {
                using (var tia = new TiaSession())
                {
                    string r = tia.Doctor();
                    return !r.Contains("[x]") || !r.StartsWith("ok:");
                }
            });
            Check("错误消息截断", () =>
                Envelope.Fail(new TiaException(new string('x', 5000))).Length < 800);

            Console.Error.WriteLine("selftest: " + pass + " pass, " + fail + " fail");
            return fail == 0 ? 0 : 1;
        }
    }
}
