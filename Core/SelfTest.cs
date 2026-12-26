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

            Check("工具清单固定 5 个且顺序稳定", () =>
            {
                using (var tia = new TiaSession())
                {
                    var list = new ToolRegistry(tia).List();
                    return list.Length == 5 &&
                        ((Dictionary<string, object>)list[0])["name"].ToString() == "connect";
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

            Console.Error.WriteLine("selftest: " + pass + " pass, " + fail + " fail");
            return fail == 0 ? 0 : 1;
        }
    }
}
