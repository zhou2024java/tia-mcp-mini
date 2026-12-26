using System;
using System.Collections;
using System.IO;
using System.Reflection;
using System.Text;

namespace Zdtx.Tia
{
    // Openness 封装。第一版骨架：connect/status 是真逻辑（反射调 Openness），
    // export_all/import_changed/compile 接口定好、步骤写清，TODO 处待真机联调。
    // 全部反射调用的原因见 OpennessLoader。Openness 有线程亲和要求，
    // MCP 请求本来就串行处理，不要改成并发。
    public sealed class TiaSession
    {
        private object _portal;   // Siemens.Engineering.TiaPortal
        private object _project;  // Siemens.Engineering.Project

        public string Connect(string projectPath)
        {
            if (_portal != null) return "已连接。" + Status();
            var asm = OpennessLoader.Load("Siemens.Engineering.Base");
            var tiaType = asm.GetType("Siemens.Engineering.TiaPortal")
                ?? throw new InvalidOperationException("Siemens.Engineering.TiaPortal 类型不存在，检查 V21 程序集。");

            // 优先附着已打开的博途实例；没有就启动一个（带界面，方便用户看授权弹窗）。
            // TODO(真机验证): GetProcesses/Attach 的确切签名以 V21 API 为准。
            _portal = AttachExisting(tiaType) ?? Activator.CreateInstance(tiaType,
                Enum.Parse(tiaType.Assembly.GetType("Siemens.Engineering.TiaPortalMode"), "WithUserInterface"));

            if (!string.IsNullOrEmpty(projectPath))
            {
                var projects = Get(_portal, "Projects");
                _project = Call(projects, "Open", new FileInfo(projectPath));
            }
            else
            {
                foreach (var p in (IEnumerable)Get(_portal, "Projects")) { _project = p; break; }
            }
            return "连接成功。首次连接博途会弹 Openness 授权窗，请点允许。\n" + Status();
        }

        public string Status()
        {
            if (_portal == null) return "未连接。先调 connect。";
            var sb = new StringBuilder();
            sb.AppendLine("博途 V21 已连接。");
            if (_project == null) { sb.AppendLine("当前没有打开的项目。"); return sb.ToString(); }
            sb.AppendLine("项目: " + Get(_project, "Name"));
            sb.AppendLine("路径: " + Get(_project, "Path"));
            sb.AppendLine("设备:");
            foreach (var dev in (IEnumerable)Get(_project, "Devices"))
                sb.AppendLine("  - " + Get(dev, "Name") + " (" + Get(dev, "TypeIdentifier") + ")");
            return sb.ToString();
        }

        public string ExportAll(string outDir)
        {
            EnsureConnected();
            Directory.CreateDirectory(outDir);
            // TODO(真机联调) 一次导出全部，落本地文件夹，Pi 读文件不逐块调工具：
            // 1. PLC: 遍历 PlcSoftware.BlockGroup，块/DB 用 ExportAsDocuments 导 .s7dcl/.s7res；
            //    F 块同时导 .xml（写回走 xml，需安全登录）；UDT 用 PlcType.ExportAsDocuments；
            //    变量表无 SD API，导 XML 再转 CSV 摘要。
            // 2. 触摸屏: Unified 走 HmiSoftware 对象模型逐控件读属性拼 JSON；
            //    经典屏导画面 XML。报警: Unified 读报警对象，经典屏无 API 如实标注。
            // 3. 硬件: 遍历 Devices/DeviceItems 写 hardware.md 摘要。
            // 4. 生成 index.md 地图: 结构、块清单、调用关系、每文件一句话。
            // 5. 记录每文件哈希到 .tia-manifest.json，供 import_changed 比对改动。
            throw new NotImplementedException(
                "export_all 骨架已定，待在装有博途 V21 的电脑上联调实现。导出目录: " + Path.GetFullPath(outDir));
        }

        public string ImportChanged(string dir)
        {
            EnsureConnected();
            // TODO(真机联调) 写操作流水线，顺序不能变：
            // 1. 读 .tia-manifest.json 哈希，算出改过的文件清单；没改直接返回。
            // 2. 备份项目（时间戳存档，保留最近 5 份）。
            // 3. 逐文件导入: .s7dcl 用 ImportFromDocuments(Override)；F 块走 .xml 导入
            //    （需用户已在博途登录安全程序）；触摸屏 JSON 反向写对象属性。
            // 4. 全编译；报错则用备份回滚并返回错误详情给 Pi 修改。
            // 5. 成功后更新 manifest 哈希，写审计日志。
            // 永不下载到 PLC，下载由用户手动。
            throw new NotImplementedException(
                "import_changed 骨架已定（备份→导入→编译→失败回滚），待真机联调。目录: " + Path.GetFullPath(dir));
        }

        public string Compile()
        {
            EnsureConnected();
            // TODO(真机联调): 对每个 PlcSoftware 调 Compile，
            // 收集 CompilerResult 的 Error/Warning，只回条数+前 10 条定位，省上下文。
            throw new NotImplementedException("compile 骨架已定，待真机联调。");
        }

        private void EnsureConnected()
        {
            if (_portal == null) throw new InvalidOperationException("未连接博途。先调 connect。");
            if (_project == null) throw new InvalidOperationException("没有打开的项目。在博途里打开项目后重新 connect。");
        }

        private static object AttachExisting(Type tiaType)
        {
            // TODO(真机验证): TiaPortal.GetProcesses() 返回进程列表，process.Attach() 附着。
            try
            {
                var getProcesses = tiaType.GetMethod("GetProcesses", BindingFlags.Public | BindingFlags.Static);
                if (getProcesses == null) return null;
                foreach (var proc in (IEnumerable)getProcesses.Invoke(null, null))
                    return Call(proc, "Attach");
            }
            catch { /* 附着失败就走启动新实例 */ }
            return null;
        }

        private static object Get(object obj, string prop) =>
            obj.GetType().GetProperty(prop)?.GetValue(obj);

        private static object Call(object obj, string method, params object[] args)
        {
            foreach (var m in obj.GetType().GetMethods())
                if (m.Name == method && m.GetParameters().Length == args.Length)
                    return m.Invoke(obj, args);
            throw new MissingMethodException(obj.GetType().FullName + "." + method);
        }
    }
}
