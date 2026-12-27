using System;
using System.IO;
using Zdtx.Tia;

namespace Zdtx.Core
{
    // 双击 exe = 一键准备：自动找博途、建工作目录、生成并打印 mcp.json。
    // 用户唯一动作：把打印的配置粘给 AI。环境变量全部可选，不设也能跑。
    public static class Setup
    {
        public static string ExePath =>
            System.Diagnostics.Process.GetCurrentProcess().MainModule.FileName;

        public static string McpJson(string exePath)
        {
            string esc = exePath.Replace("\\", "\\\\").Replace("\"", "\\\"");
            return "{\n  \"mcpServers\": {\n    \"tia\": {\n      \"command\": \"" + esc + "\"\n    }\n  }\n}";
        }

        public static int Run(bool pause)
        {
            Console.WriteLine("tia-mcp-mini " + Config.Version + " 一键准备");
            Console.WriteLine();
            bool openness = OpennessLoader.Available;
            Console.WriteLine(openness
                ? "[ok] 博途 V21 Openness: " + OpennessLoader.Dir
                : "[x] 没找到博途 V21 Openness。请装博途 V21 并勾选 Openness 选项，装完再双击我一次。");
            try
            {
                Directory.CreateDirectory(Config.WorkDir);
                Directory.CreateDirectory(Config.DefaultExportDir);
                Console.WriteLine("[ok] 工作目录（导出文件放这里）: " + Config.WorkDir);
            }
            catch (Exception ex)
            {
                Console.WriteLine("[x] 工作目录建不了: " + Config.WorkDir + "（" + ex.Message +
                    "）。把 exe 挪到可写文件夹再双击。");
            }
            string json = McpJson(ExePath);
            try
            {
                string file = Path.Combine(Path.GetDirectoryName(ExePath), "mcp.json");
                File.WriteAllText(file, json);
                Console.WriteLine("[ok] 配置已生成: " + file);
            }
            catch (Exception ex) { Console.WriteLine("[!] mcp.json 没写成（" + ex.Message + "），直接复制下面这段也行。"); }
            Console.WriteLine();
            Console.WriteLine("最后一步：把下面这段粘到 Pi / WorkBuddy 的 MCP 配置里，重启它：");
            Console.WriteLine(json);
            Console.WriteLine();
            Console.WriteLine("然后博途打开测试项目，对 AI 说「体检一下博途连接」。");
            Console.WriteLine("省不掉的两件西门子规矩：账号要在 Siemens TIA Openness 组（加组后注销重登录）；首次连接弹授权窗要点允许。");
            if (pause) { Console.WriteLine(); Console.WriteLine("按回车关闭。"); Console.ReadLine(); }
            return openness ? 0 : 1;
        }
    }
}
