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
    // 自动探测：注册表 > 各盘默认路径，环境变量只是手动覆盖，用户不用设。
    public static class OpennessLoader
    {
        public const string DefaultDir =
            @"C:\Program Files\Siemens\Automation\Portal V21\PublicAPI\V21\net48";

        private static string _dir;
        public static string Dir => _dir ?? (_dir = ResolveDir());

        // 自动探测，用户不用设任何东西：注册表（Openness 键 + TIAP21 安装目录）
        // > 各盘默认安装路径。每个候选都验 Base.dll 真在才认。
        // 环境变量只是探测不到时的手动覆盖。
        private static string ResolveDir()
        {
            string env = Environment.GetEnvironmentVariable("TIA_V21_PUBLICAPI");
            if (!string.IsNullOrWhiteSpace(env) && HasBase(env.Trim())) return env.Trim();
            foreach (string c in Candidates())
                if (HasBase(c)) return c;
            return DefaultDir; // 探测不到：回默认路径，Available=false，doctor/setup 会提示装博途
        }

        private static bool HasBase(string dir) =>
            !string.IsNullOrEmpty(dir) &&
            File.Exists(Path.Combine(dir, "Siemens.Engineering.Base.dll"));

        private static System.Collections.Generic.IEnumerable<string> Candidates()
        {
            // 注册表 Openness 键：值里像路径的都试（值名以真机为准）
            foreach (string v in RegistryValues(
                @"SOFTWARE\Siemens\Automation\Openness\21.0\PublicAPI\21.0.0.0\net48"))
                yield return v;
            // 注册表 TIAP21 安装目录 -> PublicAPI 子目录
            foreach (string v in RegistryValues(
                @"SOFTWARE\Siemens\Automation\_InstalledSW\TIAP21"))
            {
                yield return Path.Combine(v, @"PublicAPI\V21\net48");
                yield return v;
            }
            // 各盘默认路径
            foreach (string drive in new[] { "C", "D", "E" })
            {
                yield return drive + @":\Program Files\Siemens\Automation\Portal V21\PublicAPI\V21\net48";
                yield return drive + @":\Program Files (x86)\Siemens\Automation\Portal V21\PublicAPI\V21\net48";
            }
        }

        private static System.Collections.Generic.IEnumerable<string> RegistryValues(string subKey)
        {
            var values = new System.Collections.Generic.List<string>();
            try
            {
                using (var key = Registry.LocalMachine.OpenSubKey(subKey))
                {
                    if (key != null)
                        foreach (string name in key.GetValueNames())
                        {
                            string v = key.GetValue(name) as string;
                            if (!string.IsNullOrEmpty(v) && Directory.Exists(v)) values.Add(v);
                        }
                }
            }
            catch (Exception ex) { Log.Debug("注册表查 Openness 路径失败: " + ex.Message); }
            return values;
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
                    "装博途 V21 并勾选 Openness 选项，装完双击本程序重新检测。");
            return Assembly.LoadFrom(path);
        }

        // V21 模块化程序集（官方 Major changes 表）：Base 之外，Step7/Safety/
        // WinCC/WinCCUnified 各装各的。只加载本机实际存在的，缺哪个功能
        // 就少哪个，不因缺选件包整体失败。Copy Local 必须 False（官方明令），
        // 所以全部运行时从博途目录加载，绝不拷 DLL 到程序目录。
        private static readonly string[] Modular =
        {
            "Siemens.Engineering.Step7",
            "Siemens.Engineering.Safety",
            "Siemens.Engineering.WinCC.Extension",
            "Siemens.Engineering.WinCC",
            "Siemens.Engineering.WinCCUnified",
        };

        public static void LoadModular()
        {
            Hook();
            foreach (string name in Modular)
            {
                string path = Path.Combine(Dir, name + ".dll");
                if (!File.Exists(path)) continue;
                try { Assembly.LoadFrom(path); }
                catch (Exception ex)
                { Log.Debug("加载 " + name + " 失败（缺选件包时正常）: " + ex.Message); }
            }
        }
    }
}
