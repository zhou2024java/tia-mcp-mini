using System;
using System.IO;
using System.Reflection;

namespace Zdtx.Tia
{
    // 从本机博途 V21 安装目录加载 Openness 程序集。
    // 程序集不可再分发，不能放进仓库；运行时动态加载，所以本项目编译期不引用西门子 DLL，
    // 全部通过反射调用（见 TiaSession）。这样在没有博途的机器上也能编译和看代码。
    public static class OpennessLoader
    {
        // 默认路径，用户电脑上以实际安装为准，可用环境变量 TIA_V21_PUBLICAPI 覆盖。
        public const string DefaultDir =
            @"C:\Program Files\Siemens\Automation\Portal V21\PublicAPI\V21\net48";

        public static string Dir =>
            Environment.GetEnvironmentVariable("TIA_V21_PUBLICAPI") ?? DefaultDir;

        private static bool _hooked;

        public static void Hook()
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

        public static Assembly Load(string assemblyName)
        {
            Hook();
            string path = Path.Combine(Dir, assemblyName + ".dll");
            if (!File.Exists(path))
                throw new FileNotFoundException(
                    "找不到 Openness 程序集: " + path +
                    "。请确认已装博途 V21，或设置环境变量 TIA_V21_PUBLICAPI 指向 PublicAPI\\V21\\net48 目录。");
            return Assembly.LoadFrom(path);
        }
    }
}
