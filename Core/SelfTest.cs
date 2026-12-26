using System;
using System.Collections.Generic;
using System.IO;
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

            Console.Error.WriteLine("selftest: " + pass + " pass, " + fail + " fail");
            return fail == 0 ? 0 : 1;
        }
    }
}
