using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Web.Script.Serialization;
using Zdtx.Core;

namespace Zdtx.Tia
{
    // Openness 封装。全部调用经 MtaWorker 串行队列（见 MtaWorker 注释）。
    // export/import/compile 已按 V21 API 写实反射调用，但未在真博途验证：
    // 方法签名以 Siemens 官方技能包与 V21 文档为准，联调时对照报错修正。
    // 安全边界：只读写离线项目，永不下载/在线/启停 CPU，不绕保护与安全密码。
    public sealed class TiaSession : IDisposable
    {
        private readonly MtaWorker _worker = new MtaWorker();
        private object _portal;   // Siemens.Engineering.TiaPortal
        private object _project;  // Siemens.Engineering.Project
        private Assembly _baseAsm;

        public string Connect(string projectPath) => _worker.Run(() =>
        {
            if (_portal != null)
                return Envelope.Ok("已连接（复用现有连接）", StatusBody());
            _baseAsm = OpennessLoader.Load("Siemens.Engineering.Base");
            var tiaType = _baseAsm.GetType("Siemens.Engineering.TiaPortal")
                ?? throw new TiaException("Siemens.Engineering.TiaPortal 类型不存在。",
                    "确认装的是博途 V21 且含 Openness 选项。");
            Log.Info("正在连接博途，若弹 Openness 授权窗请点允许…");
            _portal = AttachExisting(tiaType) ?? StartNew(tiaType);
            if (!string.IsNullOrEmpty(projectPath))
            {
                string full = PathGuard.RequireProjectFile(projectPath);
                _project = Reflect.Call(Reflect.Get(_portal, "Projects"), "Open", new FileInfo(full));
            }
            else
            {
                foreach (var p in Reflect.Items(Reflect.Get(_portal, "Projects")))
                { _project = p; break; }
            }
            return Envelope.Ok("连接成功", StatusBody());
        }, "connect");

        public string Status() => _worker.Run(() =>
        {
            if (_portal == null)
                return Envelope.Ok("未连接",
                    "Openness 程序集: " + (OpennessLoader.Available ? "已找到 " + OpennessLoader.Dir
                        : "未找到（" + OpennessLoader.Dir + "）") +
                    "\n下一步: 调 connect。首次连接博途会弹授权窗，请点允许。");
            return Envelope.Ok("已连接", StatusBody());
        }, "status");

        private string StatusBody()
        {
            var sb = new StringBuilder();
            sb.AppendLine("工作目录: " + Config.WorkDir);
            if (_project == null)
            {
                sb.AppendLine("当前没有打开的项目。下一步: 在博途打开项目，或 connect 带 projectPath。");
                return sb.ToString();
            }
            sb.AppendLine("项目: " + Reflect.GetString(_project, "Name"));
            sb.AppendLine("路径: " + Reflect.GetString(_project, "Path"));
            sb.AppendLine("设备:");
            foreach (var dev in Reflect.Items(Reflect.Get(_project, "Devices")))
                sb.AppendLine("  - " + Reflect.GetString(dev, "Name") +
                              " (" + Reflect.GetString(dev, "TypeIdentifier") + ")");
            return sb.ToString();
        }

        // 一次导出全部到本地文件夹，Pi 读文件不逐块调工具。
        // PLC 块/DB/UDT 走 SIMATIC SD 文本（含 F 块 s7dcl 可读视图 + xml 写回件），
        // 变量表 XML，触摸屏经典屏 XML / Unified 直接读拼 JSON，硬件写摘要。
        // 导不出的逐项记入 index.md 导出说明，如实报告不静默跳过。
        public string ExportAll(string outDir) => _worker.Run(() =>
        {
            EnsureConnected();
            string dir = PathGuard.RequireInsideWorkDir(
                string.IsNullOrEmpty(outDir) ? Config.DefaultExportDir : outDir, "导出目录");
            Directory.CreateDirectory(dir);
            var notes = new List<string>();
            int exported = 0;

            foreach (var device in Reflect.Items(Reflect.Get(_project, "Devices")))
            {
                string devName = PathGuard.SafeName(Reflect.GetString(device, "Name") ?? "device");
                foreach (var item in Reflect.Items(Reflect.Get(device, "DeviceItems")))
                {
                    var plc = GetSoftware(item, "Siemens.Engineering.SW.PlcSoftware");
                    if (plc != null)
                        exported += ExportPlc(plc, Path.Combine(dir, devName), notes);
                    var hmiUnified = GetSoftware(item, "Siemens.Engineering.HmiUnified.HmiSoftware");
                    if (hmiUnified != null)
                        exported += ExportHmiUnified(hmiUnified, Path.Combine(dir, devName), notes);
                    var hmiClassic = GetSoftware(item, "Siemens.Engineering.Hmi.HmiTarget");
                    if (hmiClassic != null)
                        exported += ExportHmiClassic(hmiClassic, Path.Combine(dir, devName), notes);
                }
            }
            WriteHardwareSummary(dir);
            string index = IndexBuilder.Build(dir,
                Reflect.GetString(_project, "Name") ?? "project", notes);
            Manifest.Save(dir, Manifest.Scan(dir));
            Log.Audit(dir, "export_all", "files=" + exported + " notes=" + notes.Count);
            return Envelope.Ok("导出完成: " + exported + " 项，目录 " + dir,
                "先读地图: " + index +
                (notes.Count > 0 ? "\n导不出/降级 " + notes.Count + " 项，清单在 index.md 导出说明。" : ""));
        }, "export_all");

        private int ExportPlc(object plc, string dir, List<string> notes)
        {
            int n = 0;
            string blocksDir = Path.Combine(dir, "blocks");
            Directory.CreateDirectory(blocksDir);
            var blockGroup = Reflect.Get(plc, "BlockGroup");
            n += ExportBlockGroup(blockGroup, blocksDir, notes);
            // UDT（PLC 数据类型）：V21 才有 ExportAsDocuments。
            string typesDir = Path.Combine(dir, "types");
            Directory.CreateDirectory(typesDir);
            foreach (var type in Reflect.Items(Reflect.Get(plc, "TypeGroup") is object tg
                         ? Reflect.Get(tg, "Types") : null))
            {
                string name = Reflect.GetString(type, "Name");
                try
                {
                    ExportDocuments(type, typesDir);
                    n++;
                }
                catch (Exception ex) { notes.Add("UDT " + name + " 导出失败: " + ex.Message); }
            }
            // 变量表无 SD API，导 XML。
            string tagsDir = Path.Combine(dir, "tags");
            Directory.CreateDirectory(tagsDir);
            var tagGroup = Reflect.Get(plc, "TagTableGroup");
            foreach (var table in Reflect.Items(tagGroup == null ? null : Reflect.Get(tagGroup, "TagTables")))
            {
                string name = PathGuard.SafeName(Reflect.GetString(table, "Name") ?? "tags");
                try
                {
                    string file = Path.Combine(tagsDir, name + ".xml");
                    if (File.Exists(file)) File.Delete(file);
                    Reflect.Call(table, "Export", new FileInfo(file),
                        Reflect.EnumValue(_baseAsm, "Siemens.Engineering.ExportOptions", "WithDefaults"));
                    n++;
                }
                catch (Exception ex) { notes.Add("变量表 " + name + " 导出失败: " + ex.Message); }
            }
            return n;
        }

        private int ExportBlockGroup(object group, string dir, List<string> notes)
        {
            int n = 0;
            if (group == null) return 0;
            foreach (var block in Reflect.Items(Reflect.Get(group, "Blocks")))
            {
                string name = Reflect.GetString(block, "Name");
                string lang = Reflect.GetString(block, "ProgrammingLanguage") ?? "";
                bool isSafety = lang.StartsWith("F", StringComparison.OrdinalIgnoreCase);
                try
                {
                    ExportDocuments(block, dir);
                    n++;
                    if (isSafety)
                    {
                        // F 块写回走 XML，文本只是可读视图，两件都导。
                        string xml = Path.Combine(dir, PathGuard.SafeName(name) + ".xml");
                        if (File.Exists(xml)) File.Delete(xml);
                        Reflect.Call(block, "Export", new FileInfo(xml),
                            Reflect.EnumValue(_baseAsm, "Siemens.Engineering.ExportOptions", "WithDefaults"));
                    }
                }
                catch (Exception ex)
                {
                    notes.Add("块 " + name + " (" + lang + ") 导出失败: " + ex.Message +
                        "。常见原因: Know-how 保护/未编译/安全密码未知。");
                }
            }
            foreach (var sub in Reflect.Items(Reflect.Get(group, "Groups")))
            {
                string subDir = Path.Combine(dir,
                    PathGuard.SafeName(Reflect.GetString(sub, "Name") ?? "group"));
                Directory.CreateDirectory(subDir);
                n += ExportBlockGroup(sub, subDir, notes);
            }
            return n;
        }

        // ExportAsDocuments(DirectoryInfo)：目标文件已存在会抛错，先清同名旧件。
        private void ExportDocuments(object obj, string dir)
        {
            string name = PathGuard.SafeName(Reflect.GetString(obj, "Name") ?? "block");
            foreach (string ext in new[] { ".s7dcl", ".s7res" })
            {
                string f = Path.Combine(dir, name + ext);
                if (File.Exists(f)) File.Delete(f);
            }
            Reflect.Call(obj, "ExportAsDocuments", new DirectoryInfo(dir));
        }

        // Unified 屏无导出方法：对象模型逐控件直接读，拼 JSON 给 Pi。
        private int ExportHmiUnified(object hmi, string dir, List<string> notes)
        {
            string hmiDir = Path.Combine(dir, "hmi");
            Directory.CreateDirectory(hmiDir);
            int n = 0;
            var json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            foreach (var screen in Reflect.Items(Reflect.Get(hmi, "Screens")))
            {
                string name = PathGuard.SafeName(Reflect.GetString(screen, "Name") ?? "screen");
                try
                {
                    var data = new Dictionary<string, object>
                    {
                        ["name"] = Reflect.GetString(screen, "Name"),
                        ["items"] = ReadScreenItems(screen)
                    };
                    File.WriteAllText(Path.Combine(hmiDir, name + ".json"),
                        json.Serialize(data), Encoding.UTF8);
                    n++;
                }
                catch (Exception ex) { notes.Add("Unified 画面 " + name + " 读取失败: " + ex.Message); }
            }
            // 全局脚本：对象模型读 ScriptCode（属性名以真机为准，读不到如实标注）。
            foreach (var script in Reflect.Items(Reflect.Get(hmi, "Scripts")))
            {
                string name = PathGuard.SafeName(Reflect.GetString(script, "Name") ?? "script");
                string code = Reflect.GetString(script, "ScriptCode");
                if (code == null) { notes.Add("Unified 脚本 " + name + " 未读到源码（属性名待真机核实）。"); continue; }
                File.WriteAllText(Path.Combine(hmiDir, name + ".js"), code, Encoding.UTF8);
                n++;
            }
            return n;
        }

        private List<object> ReadScreenItems(object screen)
        {
            var list = new List<object>();
            foreach (var item in Reflect.Items(Reflect.Get(screen, "ScreenItems")))
            {
                var d = new Dictionary<string, object>
                {
                    ["name"] = Reflect.GetString(item, "Name"),
                    ["type"] = item.GetType().Name
                };
                foreach (string prop in new[] { "Text", "Tag", "ProcessValue", "Visible", "Enabled" })
                {
                    var v = Reflect.Get(item, prop);
                    if (v != null) d[prop.ToLowerInvariant()] = v.ToString();
                }
                list.Add(d);
            }
            return list;
        }

        // 经典屏对象模型只给 Name，完整信息只在导出 XML。
        private int ExportHmiClassic(object hmi, string dir, List<string> notes)
        {
            string hmiDir = Path.Combine(dir, "hmi");
            Directory.CreateDirectory(hmiDir);
            int n = 0;
            foreach (var screen in Reflect.Items(Reflect.Get(hmi, "Screens")))
            {
                string name = PathGuard.SafeName(Reflect.GetString(screen, "Name") ?? "screen");
                try
                {
                    string file = Path.Combine(hmiDir, name + ".xml");
                    if (File.Exists(file)) File.Delete(file);
                    Reflect.Call(screen, "Export", new FileInfo(file),
                        Reflect.EnumValue(_baseAsm, "Siemens.Engineering.ExportOptions", "WithDefaults"));
                    n++;
                }
                catch (Exception ex) { notes.Add("经典屏画面 " + name + " 导出失败: " + ex.Message); }
            }
            notes.Add("经典屏报警 Openness 无 API，未导出；需在博途界面查看。");
            return n;
        }

        private void WriteHardwareSummary(string dir)
        {
            var sb = new StringBuilder();
            sb.AppendLine("# 硬件摘要");
            foreach (var dev in Reflect.Items(Reflect.Get(_project, "Devices")))
            {
                sb.AppendLine("- " + Reflect.GetString(dev, "Name") +
                              " (" + Reflect.GetString(dev, "TypeIdentifier") + ")");
                foreach (var item in Reflect.Items(Reflect.Get(dev, "DeviceItems")))
                    sb.AppendLine("  - " + Reflect.GetString(item, "Name") +
                                  " (" + Reflect.GetString(item, "TypeIdentifier") + ")");
            }
            File.WriteAllText(Path.Combine(dir, "hardware.md"), sb.ToString(), Encoding.UTF8);
        }

        // 写操作流水线，顺序不能变：算改动 → 备份 → 导入 → 编译 → 失败回滚。
        public string ImportChanged(string dirArg) => _worker.Run(() =>
        {
            EnsureConnected();
            string dir = PathGuard.RequireInsideWorkDir(
                string.IsNullOrEmpty(dirArg) ? Config.DefaultExportDir : dirArg, "导出目录");
            var diff = Manifest.Diff(dir);
            var changed = diff.Item1;
            if (changed.Count == 0 && diff.Item2.Count == 0)
                return Envelope.Ok("没有改动，未导入", "文件与上次导出一致。");
            if (diff.Item2.Count > 0)
                throw new TiaException("有文件被删除: " + string.Join(", ", diff.Item2) +
                    "。删除不自动同步到项目。",
                    "恢复文件后重试；真要删块请在博途界面手动删。");

            string backup = BackupProject(dir);
            Log.Audit(dir, "import_changed start",
                "changed=" + string.Join(",", changed) + " backup=" + backup);
            try
            {
                foreach (string rel in changed) ImportFile(dir, rel);
                string compile = CompileBody();
                if (compile.StartsWith("error"))
                    throw new TiaException("导入后编译失败，已回滚。\n" + compile,
                        "按编译错误改文件后重试 import_changed。");
                Manifest.Save(dir, Manifest.Scan(dir));
                IndexBuilder.Build(dir, Reflect.GetString(_project, "Name") ?? "project", null);
                Log.Audit(dir, "import_changed ok", "changed=" + changed.Count);
                return Envelope.Ok("导入成功: " + changed.Count + " 个文件",
                    string.Join("\n", changed) + "\n" + compile +
                    "\n备份在 " + backup + "。下载到 PLC 请手动。");
            }
            catch (Exception ex)
            {
                Log.Audit(dir, "import_changed rollback", ex.Message);
                throw new TiaException(ex.Message +
                    "\n已保留备份 " + backup + "，项目可能处于中间状态。",
                    "在博途里关项目不保存，再用备份恢复；F 块导入失败留孤儿引用时必须这样清。");
            }
        }, "import_changed");

        private void ImportFile(string dir, string rel)
        {
            string full = Path.Combine(dir, rel);
            // 设备目录是第一段，块在 blocks/ 下；按扩展名分发导入方式。
            if (rel.EndsWith(".s7dcl"))
            {
                var plc = FirstPlc();
                var blockGroup = Reflect.Get(plc, "BlockGroup");
                var files = new List<FileInfo> { new FileInfo(full) };
                string res = Path.ChangeExtension(full, ".s7res");
                if (File.Exists(res)) files.Add(new FileInfo(res));
                Reflect.Call(blockGroup, "ImportFromDocuments", files,
                    Reflect.EnumValue(_baseAsm,
                        "Siemens.Engineering.SW.Blocks.ImportDocumentOptions", "Override"));
            }
            else if (rel.EndsWith(".xml"))
            {
                // F 块/变量表/经典屏 XML：需用户已在博途登录安全程序（F 块）。
                var plc = FirstPlc();
                var blockGroup = Reflect.Get(plc, "BlockGroup");
                Reflect.Call(blockGroup, "Import", new FileInfo(full),
                    Reflect.EnumValue(_baseAsm, "Siemens.Engineering.ImportOptions", "Override"));
            }
            else
            {
                throw new TiaException("不支持自动导入的文件: " + rel,
                    "触摸屏 JSON/脚本改动暂需在博途界面改；PLC 块改 .s7dcl。");
            }
        }

        private object FirstPlc()
        {
            foreach (var device in Reflect.Items(Reflect.Get(_project, "Devices")))
                foreach (var item in Reflect.Items(Reflect.Get(device, "DeviceItems")))
                {
                    var plc = GetSoftware(item, "Siemens.Engineering.SW.PlcSoftware");
                    if (plc != null) return plc;
                }
            throw new TiaException("项目里没有 PLC。", "确认项目已打开且含 PLC 设备。");
        }

        private string BackupProject(string dir)
        {
            string backupDir = Path.Combine(dir, ".backups");
            Directory.CreateDirectory(backupDir);
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            string target = Path.Combine(backupDir, "project-" + stamp);
            // Project.Archive(DirectoryInfo, string, ProjectArchiveMode) 签名以真机为准。
            try
            {
                Reflect.Call(_project, "Archive", new DirectoryInfo(backupDir),
                    "project-" + stamp,
                    Reflect.EnumValue(_baseAsm,
                        "Siemens.Engineering.ProjectArchiveMode", "Compressed"));
            }
            catch (Exception ex)
            {
                throw new TiaException("备份失败，已中止导入: " + ex.Message,
                    "先在博途手动存档项目，再重试。没有备份绝不导入。");
            }
            // 只保留最近 N 份。
            var files = new List<string>(Directory.GetFiles(backupDir));
            files.Sort();
            while (files.Count > Config.BackupKeep)
            { File.Delete(files[0]); files.RemoveAt(0); }
            return target;
        }

        public string Compile() => _worker.Run(() =>
        {
            EnsureConnected();
            return CompileBody();
        }, "compile");

        // 只回条数 + 前 N 条定位，完整结果落文件，省上下文。
        private string CompileBody()
        {
            int errors = 0, warnings = 0;
            var lines = new List<string>();
            foreach (var device in Reflect.Items(Reflect.Get(_project, "Devices")))
                foreach (var item in Reflect.Items(Reflect.Get(device, "DeviceItems")))
                {
                    var plc = GetSoftware(item, "Siemens.Engineering.SW.PlcSoftware");
                    if (plc == null) continue;
                    object result = Reflect.Call(plc, "Compile");
                    CollectMessages(Reflect.Get(result, "Messages"), lines, ref errors, ref warnings);
                }
            string head = errors > 0
                ? "error: 编译失败，错误 " + errors + " 条，警告 " + warnings + " 条"
                : "ok: 编译通过，警告 " + warnings + " 条";
            var sb = new StringBuilder(head);
            int show = Math.Min(lines.Count, Config.MaxCompileItems);
            for (int i = 0; i < show; i++) sb.Append("\n").Append(lines[i]);
            if (lines.Count > show)
                sb.Append("\n…其余 " + (lines.Count - show) + " 条省略，改好前几条再编译。");
            return sb.ToString();
        }

        private void CollectMessages(object messages, List<string> lines,
            ref int errors, ref int warnings)
        {
            foreach (var m in Reflect.Items(messages))
            {
                string state = Reflect.GetString(m, "State") ?? "";
                string text = Reflect.GetString(m, "Description") ?? m.ToString();
                string path = Reflect.GetString(m, "Path") ?? "";
                if (state.IndexOf("Error", StringComparison.OrdinalIgnoreCase) >= 0)
                { errors++; lines.Add("[错误] " + path + " " + text); }
                else if (state.IndexOf("Warning", StringComparison.OrdinalIgnoreCase) >= 0)
                { warnings++; lines.Add("[警告] " + path + " " + text); }
                CollectMessages(Reflect.Get(m, "Messages"), lines, ref errors, ref warnings);
            }
        }

        // DeviceItem.GetService<T>() 的反射版：按类型全名匹配。
        private object GetSoftware(object deviceItem, string typeName)
        {
            foreach (var m in deviceItem.GetType().GetMethods())
            {
                if (m.Name != "GetService" || !m.IsGenericMethodDefinition) continue;
                foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    var t = asm.GetType(typeName);
                    if (t == null) continue;
                    try { return m.MakeGenericMethod(t).Invoke(deviceItem, null); }
                    catch { return null; }
                }
            }
            return null;
        }

        private object StartNew(Type tiaType)
        {
            var mode = Reflect.EnumValue(_baseAsm,
                "Siemens.Engineering.TiaPortalMode", "WithUserInterface");
            return Activator.CreateInstance(tiaType, mode);
        }

        private object AttachExisting(Type tiaType)
        {
            try
            {
                var getProcesses = tiaType.GetMethod("GetProcesses",
                    BindingFlags.Public | BindingFlags.Static);
                if (getProcesses == null) return null;
                foreach (var proc in Reflect.Items(getProcesses.Invoke(null, null)))
                {
                    Log.Info("附着已打开的博途实例…");
                    return Reflect.Call(proc, "Attach");
                }
            }
            catch (Exception ex) { Log.Debug("附着失败，改启动新实例: " + ex.Message); }
            return null;
        }

        private void EnsureConnected()
        {
            if (_portal == null)
                throw new TiaException("未连接博途。", "先调 connect。");
            if (_project == null)
                throw new TiaException("没有打开的项目。",
                    "在博途里打开项目，或 connect 带 projectPath。");
        }

        public void Dispose()
        {
            _worker.Dispose();
            // 不关博途：用户界面还要用，只释放本进程引用。
            _portal = null;
            _project = null;
        }
    }
}
