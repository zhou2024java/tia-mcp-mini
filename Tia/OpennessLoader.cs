using System;
using System.IO;
using System.Reflection;
using Microsoft.Win32;
using Zdtx.Core;

namespace Zdtx.Tia
{
    // 从本机博途 V21 安装目录加载 Openness 程序集。
    // 程序集不可再分发，不能放进仓库；运行时动态加载，所以本项目编译期不引用西门子 DLL，
    // 全部通过反射调用（见 TiaSession）。这样在没有博途的机器上也能编译和看代码。
    // 目录查找顺序：环境变量 TIA_V21_PUBLICAPI > 注册表 > 默认安装路径。
    public static class OpennessLoader
    {
        public const string DefaultDir =
            @"C:\Program Files\Siemens\Automation\Portal V21\PublicAPI\V21\net48";

        private static string _dir;
        public static string Dir => _dir ?? (_dir = ResolveDir());

        private static string ResolveDir()
        {
            string env = Environment.GetEnvironmentVariable("TIA_V21_PUBLICAPI");
            if (!string.IsNullOrWhiteSpace(env)) return env.Trim();
            // 注册表 HKLM\SOFTWARE\Siemens\Automation\Openness\V21\PublicAPI\V21\net48
            // 值名以真机为准（未验证），逐个试字符串值里像路径的。
            try
            {
                using (var key = Registry.LocalMachine.OpenSubKey(
                    @"SOFTWARE\Siemens\Automation\Openness\V21\PublicAPI\V21\net48"))
                {
                    if (key != null)
                        foreach (string name in key.GetValueNames())
                        {
                            string v = key.GetValue(name) as string;
                            if (!string.IsNullOrEmpty(v) && Directory.Exists(v)) return v;
                        }
                }
            }
            catch (Exception ex) { Log.Debug("注册表查 Openness 路径失败: " + ex.Message); }
            return DefaultDir;
        }

        private static bool _hooked;
        private static readonly object Gate = new object();

        public static void Hook()
        {
            lock (Gate)
            {
                if (_hooked) return;
                _hooked = true;
                AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
                {
                    string name = new AssemblyName(e.Name).Name + ".dll";
                    string path = Path.Combine(Dir, name);
                    return File.Exists(path) ? Assembly.LoadFrom(path) : null;
                };
            }
        }

        public static bool Available =>
            File.Exists(Path.Combine(Dir, "Siemens.Engineering.Base.dll"));

        public static Assembly Load(string assemblyName)
        {
            Hook();
            string path = Path.Combine(Dir, assemblyName + ".dll");
            if (!File.Exists(path))
                throw new TiaException("找不到 Openness 程序集: " + path,
                    "确认已装博途 V21 并勾选 Openness 选项；或设置环境变量 TIA_V21_PUBLICAPI 指向 PublicAPI\\V21\\net48 目录后重启。");
            return Assembly.LoadFrom(path);
        }
    }
}
