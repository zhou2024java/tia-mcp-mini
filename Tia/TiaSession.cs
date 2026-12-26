using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Security.Principal;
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
        // 所有权分开记（官方 session-and-project）：附着用户的博途绝不能 Dispose，
        // V21 对 GetProcesses 句柄 Dispose 会拆掉用户正在运行的实例。
        private bool _portalIsOurs;
        private bool _projectIsOurs;
        private readonly Dictionary<string, string> _meta =
            new Dictionary<string, string>();

        public string Connect(string projectPath) => _worker.Run(() =>
        {
            if (_portal != null)
            {
                // 已连接但要求换项目：一个实例只能开一个项目，fail-closed 不偷换。
                if (!string.IsNullOrEmpty(projectPath) && _project != null)
                {
                    string want = PathGuard.RequireProjectFile(projectPath);
                    string cur = Reflect.GetString(_project, "Path") ?? "";
                    if (!string.Equals(cur, want, StringComparison.OrdinalIgnoreCase))
                        throw new TiaException(
                            "已打开别的项目: " + cur + "，一个博途实例只能开一个项目。",
                            "先在博途关掉当前项目再 connect，或不带 projectPath 复用。",
                            ErrorCodes.InvalidState);
                }
                return Envelope.Ok("已连接（复用现有连接）", StatusBody());
            }
            _baseAsm = OpennessLoader.Load("Siemens.Engineering.Base");
            // V21 模块化程序集：PlcSoftware 在 Step7、HmiSoftware 在
            // WinCCUnified、HmiTarget 在 WinCC，不预加载 GetService 找不到类型。
            OpennessLoader.LoadModular();
            var tiaType = _baseAsm.GetType("Siemens.Engineering.TiaPortal")
                ?? throw new TiaException("Siemens.Engineering.TiaPortal 类型不存在。",
                    "确认装的是博途 V21 且含 Openness 选项。", ErrorCodes.NotSupported);
            Progress.Report("连接博途（若弹授权窗请点允许）");
            Log.Info("正在连接博途，若弹 Openness 授权窗请点允许…");
            _portal = AttachExisting(tiaType);
            _portalIsOurs = _portal == null;
            if (_portal == null) _portal = StartNew(tiaType);
            if (!string.IsNullOrEmpty(projectPath))
            {
                string full = PathGuard.RequireProjectFile(projectPath);
                foreach (var p in Reflect.Items(Reflect.Get(_portal, "Projects")))
                    _project = p;
                if (_project != null &&
                    !string.Equals(Reflect.GetString(_project, "Path") ?? "", full,
                        StringComparison.OrdinalIgnoreCase))
                    throw new TiaException("博途里已打开别的项目，一个实例只能开一个。",
                        "关掉当前项目再 connect，或不带 projectPath。",
                        ErrorCodes.InvalidState);
                if (_project == null)
                {
                    // 只用 Open，绝不 OpenWithUpgrade（会原地改用户旧版项目）。
                    _project = Reflect.Call(Reflect.Get(_portal, "Projects"), "Open",
                        new FileInfo(full));
                    _projectIsOurs = true;
                }
            }
            else
            {
                foreach (var p in Reflect.Items(Reflect.Get(_portal, "Projects")))
                { _project = p; break; }
            }
            return Envelope.Ok("连接成功", StatusBody());
        }, "connect");

        // Doctor（学 bulaofen0036 Doctor）：逐项体检 + 修复方法，连不上先调它。
        public string Doctor() => _worker.Run(() =>
        {
            var sb = new StringBuilder();
            sb.AppendLine(OpennessLoader.Available
                ? "[ok] Openness 程序集: " + OpennessLoader.Dir
                : "[x] Openness 程序集未找到: " + OpennessLoader.Dir +
                  "。修复: 装博途 V21 并勾选 Openness，或设 TIA_V21_PUBLICAPI。");
            sb.AppendLine(InOpennessGroup()
                ? "[ok] 当前用户在 Siemens TIA Openness 组"
                : "[x] 当前用户不在 Siemens TIA Openness 组。" +
                  "修复: 计算机管理加组后注销重登录（最常见卡点）。");
            sb.AppendLine("[ok] 工作目录: " + Config.WorkDir +
                          "（项目副本放这里，路径白名单只允许目录内）");
            sb.AppendLine("[ok] 导出目录: " + Config.DefaultExportDir);
            sb.AppendLine(Config.ReadOnly
                ? "[!] 只读模式开着，import_changed 实跑会被拒"
                : "[ok] 读写模式");
            sb.AppendLine(_portal != null
                ? "[ok] 已连接博途" + (_portalIsOurs ? "（本程序启动）" : "（附着用户实例）")
                : "[!] 未连接。下一步调 connect；首次会弹授权窗点允许" +
                  "（V21 起 AllowList 与版本无关，批准一次各版本通用）；" +
                  "只能连同一 Windows 用户下的博途。");
            if (_project != null)
                sb.AppendLine("[ok] 项目: " + Reflect.GetString(_project, "Name"));
            else if (_portal != null)
                sb.AppendLine("[!] 没有打开的项目（attach 缺产品包时集合为空也长这样）。" +
                              "在博途打开项目，或确认缺的选件包已安装。");
            return Envelope.Ok("doctor 体检", sb.ToString());
        }, "doctor");

        private static bool InOpennessGroup()
        {
            try
            {
                using (var id = WindowsIdentity.GetCurrent())
                {
                    foreach (var g in id.Groups)
                    {
                        var name = g.Translate(typeof(NTAccount)).Value;
                        if (name.EndsWith("Siemens TIA Openness",
                            StringComparison.OrdinalIgnoreCase)) return true;
                    }
                }
            }
            catch { }
            return false;
        }

        public string Search(string dirArg, string query, int limit)
        {
            string dir = PathGuard.RequireInsideWorkDir(
                string.IsNullOrEmpty(dirArg) ? Config.DefaultExportDir : dirArg, "导出目录");
            return SourceSearch.Search(dir, query, limit);
        }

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
            sb.AppendLine("队列: " + (_worker.Busy ? "忙" : "空闲") +
                          "，排队 " + _worker.Queued +
                          (Config.ReadOnly ? "，只读模式" : ""));
            if (_project == null)
            {
                sb.AppendLine("当前没有打开的项目。下一步: 在博途打开项目，或 connect 带 projectPath。");
                return sb.ToString();
            }
            sb.AppendLine("项目: " + Reflect.GetString(_project, "Name"));
            sb.AppendLine("路径: " + Reflect.GetString(_project, "Path"));
            sb.AppendLine("设备:");
            int devCount = 0;
            foreach (var dev in Reflect.Items(Reflect.Get(_project, "Devices")))
            {
                devCount++;
                sb.AppendLine("  - " + Reflect.GetString(dev, "Name") +
                              " (" + Reflect.GetString(dev, "TypeIdentifier") + ")");
            }
            if (devCount == 0)
                sb.AppendLine("  （无设备：可能缺产品包，attach 时不抛异常只给空集合，" +
                              "确认项目选件包已安装）");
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
            // 增量同步（学 rickgaiser）：先导到暂存区，只同步变化文件；
            // 用户改过未导入的文件会被覆盖，必须列出警告不静默吞。
            var userEdited = new List<string>();
            try
            {
                var d = Manifest.Diff(dir);
                userEdited.AddRange(d.Item1);
            }
            catch { /* 首次导出无 manifest */ }
            string staging = Path.Combine(dir, ".staging");
            if (Directory.Exists(staging)) Directory.Delete(staging, true);
            Directory.CreateDirectory(staging);
            _meta.Clear();
            var notes = new List<string>();
            int exported = 0;
            Progress.Report("导出全部程序");
            foreach (var device in Reflect.Items(Reflect.Get(_project, "Devices")))
            {
                string devName = PathGuard.SafeName(Reflect.GetString(device, "Name") ?? "device");
                Progress.Report("导出设备 " + devName);
                foreach (var item in Reflect.Items(Reflect.Get(device, "DeviceItems")))
                {
                    var plc = GetSoftware(item, "Siemens.Engineering.SW.PlcSoftware");
                    if (plc != null)
                        exported += ExportPlc(plc, Path.Combine(staging, devName), devName, notes);
                    var hmiUnified = GetSoftware(item, "Siemens.Engineering.HmiUnified.HmiSoftware");
                    if (hmiUnified != null)
                        exported += ExportHmiUnified(hmiUnified, Path.Combine(staging, devName), devName, notes);
                    var hmiClassic = GetSoftware(item, "Siemens.Engineering.Hmi.HmiTarget");
                    if (hmiClassic != null)
                        exported += ExportHmiClassic(hmiClassic, Path.Combine(staging, devName), devName, notes);
                }
            }
            WriteHardwareSummary(staging);
            WriteNetworkSummary(staging, notes);
            int changedFiles = SyncStaging(staging, dir);
            Directory.Delete(staging, true);
            Manifest.SaveMeta(dir, _meta);
            string index = IndexBuilder.Build(dir,
                Reflect.GetString(_project, "Name") ?? "project", notes);
            Manifest.Save(dir, Manifest.Scan(dir));
            DiffPreview.SaveBase(dir);
            Log.Audit(dir, "export_all", "files=" + exported + " synced=" + changedFiles +
                      " notes=" + notes.Count);
            var body = new StringBuilder();
            body.AppendLine("先读地图: " + index + "（交叉引用 xref.md）");
            body.AppendLine("本次同步变化文件 " + changedFiles + " 个，其余未变。");
            if (userEdited.Count > 0)
                body.AppendLine("警告: 以下文件你改过未导入，已被本次导出覆盖: " +
                                string.Join(", ", userEdited));
            if (notes.Count > 0)
                body.AppendLine("导不出/降级 " + notes.Count + " 项，清单在 index.md 导出说明。");
            return Envelope.Ok("导出完成: " + exported + " 项，目录 " + dir, body.ToString());
        }, "export_all");

        private static int SyncStaging(string staging, string dir)
        {
            int changed = 0;
            foreach (string f in Directory.GetFiles(staging, "*", SearchOption.AllDirectories))
            {
                string rel = Manifest.Relative(staging, f);
                string dst = Path.Combine(dir, rel.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(dst));
                if (File.Exists(dst) && Manifest.HashFile(dst) == Manifest.HashFile(f))
                    continue;
                File.Copy(f, dst, true);
                changed++;
            }
            return changed;
        }

        private void RecordMeta(string rel, string device,
            string kind, string group, string lang, bool safety)
        {
            _meta[rel] = device + "|" + kind + "|" + group + "|" + lang + "|" +
                         (safety ? "F" : "-");
        }

        private int ExportPlc(object plc, string dir, string devName, List<string> notes)
        {
            int n = 0;
            n += ExportPlcBody(plc, dir, devName, "", notes);
            // 软件单元（SW-Unit）：块/类型在 unit 内，不导就漏读（官方 blocks 技能警告）。
            foreach (var unit in Reflect.Items(Reflect.Get(plc, "Units")))
            {
                string unitName = PathGuard.SafeName(
                    Reflect.GetString(unit, "Name") ?? "unit");
                string unitDir = Path.Combine(dir, "units", unitName);
                Directory.CreateDirectory(unitDir);
                try { n += ExportPlcBody(unit, unitDir, devName, "unit:" + unitName, notes); }
                catch (Exception ex)
                { notes.Add("软件单元 " + unitName + " 导出失败: " + ex.Message); }
            }
            return n;
        }

        private int ExportPlcBody(object plc, string dir, string devName,
            string groupPrefix, List<string> notes)
        {
            int n = 0;
            string blocksDir = Path.Combine(dir, "blocks");
            Directory.CreateDirectory(blocksDir);
            n += ExportBlockGroup(Reflect.Get(plc, "BlockGroup"), blocksDir,
                devName, groupPrefix, notes);
            // UDT（PLC 数据类型）：V21 才有 ExportAsDocuments，递归类型组。
            string typesDir = Path.Combine(dir, "types");
            Directory.CreateDirectory(typesDir);
            n += ExportTypeGroup(Reflect.Get(plc, "TypeGroup"), typesDir,
                devName, groupPrefix, notes);
            // 变量表无 SD API，导 XML，递归变量组。
            string tagsDir = Path.Combine(dir, "tags");
            Directory.CreateDirectory(tagsDir);
            n += ExportTagGroup(Reflect.Get(plc, "TagTableGroup"), tagsDir,
                devName, groupPrefix, notes);
            // 监控表：XML 导出（force 表只读不导，学 paurieravila）。
            string watchDir = Path.Combine(dir, "watch");
            foreach (var table in Reflect.Items(Reflect.Get(plc, "WatchTableGroup") is object wg
                         ? Reflect.Get(wg, "WatchTables") : null))
            {
                string name = PathGuard.SafeName(Reflect.GetString(table, "Name") ?? "watch");
                try
                {
                    Directory.CreateDirectory(watchDir);
                    string file = Path.Combine(watchDir, name + ".xml");
                    if (File.Exists(file)) File.Delete(file);
                    Reflect.Call(table, "Export", new FileInfo(file),
                        Reflect.EnumValue(_baseAsm, "Siemens.Engineering.ExportOptions", "WithDefaults"));
                    RecordMeta(devName + "/watch/" + name + ".xml", devName,
                        "watch", groupPrefix, "-", false);
                    n++;
                }
                catch (Exception ex)
                { notes.Add("监控表 " + name + " 导出失败（不一致表会被拒）: " + ex.Message); }
            }
            return n;
        }

        private int ExportTypeGroup(object group, string dir, string devName,
            string groupPrefix, List<string> notes)
        {
            int n = 0;
            if (group == null) return 0;
            foreach (var type in Reflect.Items(Reflect.Get(group, "Types")))
            {
                string name = Reflect.GetString(type, "Name");
                try
                {
                    ExportDocuments(type, dir);
                    RecordMeta(devName + "/types/" + PathGuard.SafeName(name) + ".s7dcl",
                        devName, "udt", groupPrefix, "-", false);
                    n++;
                }
                catch (Exception ex) { notes.Add("UDT " + name + " 导出失败: " + ex.Message); }
            }
            foreach (var sub in Reflect.Items(Reflect.Get(group, "Groups")))
                n += ExportTypeGroup(sub, dir, devName, groupPrefix, notes);
            return n;
        }

        private int ExportTagGroup(object group, string dir, string devName,
            string groupPrefix, List<string> notes)
        {
            int n = 0;
            if (group == null) return 0;
            foreach (var table in Reflect.Items(Reflect.Get(group, "TagTables")))
            {
                string name = PathGuard.SafeName(Reflect.GetString(table, "Name") ?? "tags");
                try
                {
                    string file = Path.Combine(dir, name + ".xml");
                    if (File.Exists(file)) File.Delete(file);
                    Reflect.Call(table, "Export", new FileInfo(file),
                        Reflect.EnumValue(_baseAsm, "Siemens.Engineering.ExportOptions", "WithDefaults"));
                    RecordMeta(devName + "/tags/" + name + ".xml", devName,
                        "tags", groupPrefix, "-", false);
                    n++;
                }
                catch (Exception ex) { notes.Add("变量表 " + name + " 导出失败: " + ex.Message); }
            }
            foreach (var sub in Reflect.Items(Reflect.Get(group, "Groups")))
                n += ExportTagGroup(sub, dir, devName, groupPrefix, notes);
            return n;
        }

        private int ExportBlockGroup(object group, string dir, string devName,
            string groupPath, List<string> notes)
        {
            int n = 0;
            if (group == null) return 0;
            foreach (var block in Reflect.Items(Reflect.Get(group, "Blocks")))
            {
                string name = Reflect.GetString(block, "Name");
                string lang = Reflect.GetString(block, "ProgrammingLanguage") ?? "";
                bool isSafety = lang.StartsWith("F", StringComparison.OrdinalIgnoreCase);
                string safe = PathGuard.SafeName(name ?? "block");
                try
                {
                    ExportDocuments(block, dir);
                    string relDir = devName + "/blocks" +
                        (groupPath.Length > 0 && !groupPath.StartsWith("unit:")
                            ? "/" + groupPath : "");
                    string detected = IndexBuilder.DetectLanguage(
                        Path.Combine(dir, safe + ".s7dcl"));
                    RecordMeta(relDir + "/" + safe + ".s7dcl", devName,
                        "block", groupPath, detected, isSafety);
                    n++;
                    if (isSafety)
                    {
                        // F 块写回走 XML，文本只是可读视图，两件都导。
                        string xml = Path.Combine(dir, safe + ".xml");
                        if (File.Exists(xml)) File.Delete(xml);
                        Reflect.Call(block, "Export", new FileInfo(xml),
                            Reflect.EnumValue(_baseAsm, "Siemens.Engineering.ExportOptions", "WithDefaults"));
                        RecordMeta(relDir + "/" + safe + ".xml", devName,
                            "fblock-xml", groupPath, detected, true);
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
                string subName = PathGuard.SafeName(Reflect.GetString(sub, "Name") ?? "group");
                string subDir = Path.Combine(dir, subName);
                Directory.CreateDirectory(subDir);
                string subPath = groupPath.Length > 0 && !groupPath.StartsWith("unit:")
                    ? groupPath + "/" + subName : subName;
                n += ExportBlockGroup(sub, subDir, devName, subPath, notes);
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
        private int ExportHmiUnified(object hmi, string dir, string devName, List<string> notes)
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
            // HMI 变量/报警/文本列表：对象模型读名字与关键属性拼 JSON（补官方 VCI 缺口）。
            n += ExportHmiCollection(hmi, hmiDir, devName, "TagTables", "hmi-tags", notes);
            n += ExportHmiCollection(hmi, hmiDir, devName, "Alarms", "hmi-alarms", notes);
            n += ExportHmiCollection(hmi, hmiDir, devName, "TextLists", "hmi-textlists", notes);
            n += ExportHmiCollection(hmi, hmiDir, devName, "Connections", "hmi-connections", notes);
            return n;
        }

        private int ExportHmiCollection(object hmi, string hmiDir, string devName,
            string prop, string kind, List<string> notes)
        {
            var items = new List<object>();
            try
            {
                foreach (var item in Reflect.Items(Reflect.Get(hmi, prop)))
                {
                    var d = new Dictionary<string, object>
                    {
                        ["name"] = Reflect.GetString(item, "Name"),
                        ["type"] = item.GetType().Name
                    };
                    foreach (string pr in new[] { "DataType", "Connection", "Address",
                        "TriggerTag", "Text", "AlarmClass" })
                    {
                        var v = Reflect.Get(item, pr);
                        if (v != null) d[pr.ToLowerInvariant()] = v.ToString();
                    }
                    // 变量表下钻一层变量名。
                    var tags = new List<string>();
                    foreach (var t in Reflect.Items(Reflect.Get(item, "Tags")))
                        tags.Add(Reflect.GetString(t, "Name"));
                    if (tags.Count > 0) d["tags"] = tags;
                    items.Add(d);
                }
            }
            catch (Exception ex)
            {
                notes.Add("HMI " + prop + " 读取失败: " + ex.Message);
                return 0;
            }
            if (items.Count == 0) return 0;
            var json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            File.WriteAllText(Path.Combine(hmiDir, kind + ".json"),
                json.Serialize(items), Encoding.UTF8);
            RecordMeta(devName + "/hmi/" + kind + ".json", devName, kind, "", "-", false);
            return 1;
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
        private int ExportHmiClassic(object hmi, string dir, string devName, List<string> notes)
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

        // 网络拓扑摘要：子网与 IO 系统（只读，硬件结构改动不在本工具范围）。
        private void WriteNetworkSummary(string dir, List<string> notes)
        {
            var sb = new StringBuilder();
            sb.AppendLine("# 网络摘要");
            int n = 0;
            foreach (string prop in new[] { "Subnets", "IoSystems" })
            {
                foreach (var item in Reflect.Items(Reflect.Get(_project, prop)))
                {
                    sb.AppendLine("- " + prop + ": " + Reflect.GetString(item, "Name"));
                    n++;
                }
            }
            if (n == 0)
            {
                sb.AppendLine("- （未读到子网/IO 系统，属性名待真机核实）");
                notes.Add("网络拓扑未读到，见 network.md。");
            }
            File.WriteAllText(Path.Combine(dir, "network.md"), sb.ToString(), Encoding.UTF8);
        }

        // 写操作流水线，顺序不能变：算改动 → 预览/冲突检查 → 备份 →
        // 按依赖顺序导入 → 查导入结果 → 编译 → 失败回滚 → 保存。
        public string ImportChanged(string dirArg, bool dryRun, bool force, bool save)
            => _worker.Run(() =>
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
                    "恢复文件后重试；真要删块请在博途界面手动删。",
                    ErrorCodes.InvalidState);
            changed = OrderForImport(dir, changed);
            string preview = DiffPreview.Preview(dir, changed);
            if (dryRun)
            {
                Log.Audit(dir, "import_changed dryRun", "changed=" + changed.Count);
                return Envelope.Ok("dryRun 预览: " + changed.Count + " 个文件将导入（未动项目）",
                    preview + "\n确认无误后 import_changed 不带 dryRun 实跑。");
            }
            // 冲突检查（学 rickgaiser manifest 冲突 / Czarnak state_changed）：
            // 项目在博途里有未保存改动时，导入可能覆盖别人的工作。
            object modified = Reflect.Get(_project, "IsModified");
            if (modified is bool && (bool)modified && !force)
                throw new TiaException("项目在博途里有未保存改动，导入可能覆盖。",
                    "先在博途保存或撤销；确认要覆盖再 force=true。",
                    ErrorCodes.StateChanged);

            Progress.Report("备份项目");
            string backup = BackupProject(dir);
            Log.Audit(dir, "import_changed start",
                "changed=" + string.Join(",", changed) + " backup=" + backup);
            try
            {
                int i = 0;
                foreach (string rel in changed)
                {
                    Progress.Report("导入 " + (++i) + "/" + changed.Count + " " + rel);
                    ImportFile(dir, rel);
                }
                Progress.Report("编译验证");
                string compile = CompileBody(null);
                if (compile.StartsWith("error"))
                    throw new TiaException("导入后编译失败。\n" + compile,
                        "按编译错误改文件后重试 import_changed。",
                        ErrorCodes.CompileFailed);
                string saved = "未保存（save=false，保存键留给你）";
                if (save)
                {
                    Reflect.Call(_project, "Save");
                    saved = "项目已保存";
                }
                Manifest.Save(dir, Manifest.Scan(dir));
                DiffPreview.SaveBase(dir);
                IndexBuilder.Build(dir, Reflect.GetString(_project, "Name") ?? "project", null);
                Log.Audit(dir, "import_changed ok", "changed=" + changed.Count);
                return Envelope.Ok("导入成功: " + changed.Count + " 个文件，" + saved,
                    string.Join("\n", changed) + "\n" + compile +
                    "\n备份在 " + backup + "。下载到 PLC 请手动。");
            }
            catch (Exception ex)
            {
                Log.Audit(dir, "import_changed rollback", ex.Message);
                var tia = ex as TiaException;
                throw new TiaException(ex.Message +
                    "\n已保留备份 " + backup + "，项目可能处于中间状态。",
                    "在博途里关项目不保存，再用备份恢复；F 块导入失败留孤儿引用时必须这样清。",
                    tia != null ? tia.Code : ErrorCodes.ImportFailed);
            }
        }, "import_changed");

        // 依赖顺序（官方 blocks 技能）：UDT → 变量表 → FB/FC → OB/DB → 其余。
        private static List<string> OrderForImport(string dir, List<string> changed)
        {
            var meta = Manifest.LoadMeta(dir);
            int Rank(string rel)
            {
                string m;
                string kind = meta.TryGetValue(rel, out m) ? m.Split('|')[1] : "";
                if (kind == "udt") return 0;
                if (kind == "tags") return 1;
                if (rel.EndsWith(".s7dcl")) return 2;
                if (kind == "fblock-xml") return 3;
                return 4;
            }
            var sorted = new List<string>(changed);
            sorted.Sort((a, b) =>
            {
                int r = Rank(a).CompareTo(Rank(b));
                return r != 0 ? r : string.Compare(a, b, StringComparison.Ordinal);
            });
            // .s7res 跟随同名 .s7dcl 一起导入，不单独处理。
            sorted.RemoveAll(r => r.EndsWith(".s7res") &&
                changed.Contains(r.Substring(0, r.Length - 6) + ".s7dcl"));
            return sorted;
        }

        private void ImportFile(string dir, string rel)
        {
            string full = Path.Combine(dir, rel.Replace('/', Path.DirectorySeparatorChar));
            var meta = Manifest.LoadMeta(dir);
            string m;
            string device = meta.TryGetValue(rel, out m) ? m.Split('|')[0]
                : rel.Split('/')[0];
            var plc = PlcByDevice(device);
            if (rel.EndsWith(".s7dcl"))
            {
                bool isUdt = meta.TryGetValue(rel, out m) && m.Split('|')[1] == "udt";
                object group = Reflect.Get(plc, isUdt ? "TypeGroup" : "BlockGroup");
                // 官方 simatic-sd：ImportFromDocuments(dir, nameWithoutExt, Override)，
                // 且不抛异常≠成功，必须查返回 State/Messages。
                object result = Reflect.Call(group, "ImportFromDocuments",
                    new DirectoryInfo(Path.GetDirectoryName(full)),
                    Path.GetFileNameWithoutExtension(full),
                    Reflect.EnumValue(_baseAsm,
                        "Siemens.Engineering.SW.Blocks.ImportDocumentOptions", "Override"));
                CheckImportResult(result, rel);
            }
            else if (rel.EndsWith(".xml"))
            {
                // F 块/变量表 XML：F 块需用户已在博途登录安全程序。
                bool isTags = meta.TryGetValue(rel, out m) && m.Split('|')[1] == "tags";
                object group = Reflect.Get(plc, isTags ? "TagTableGroup" : "BlockGroup");
                object result = Reflect.Call(group, "Import", new FileInfo(full),
                    Reflect.EnumValue(_baseAsm, "Siemens.Engineering.ImportOptions", "Override"));
                CheckImportResult(result, rel);
            }
            else
            {
                throw new TiaException("不支持自动导入的文件: " + rel,
                    "触摸屏 JSON/脚本改动暂需在博途界面改；PLC 块改 .s7dcl。",
                    ErrorCodes.NotSupported);
            }
        }

        private static void CheckImportResult(object result, string rel)
        {
            if (result == null) return;
            string state = Reflect.GetString(result, "State") ?? "";
            if (state.IndexOf("Fail", StringComparison.OrdinalIgnoreCase) >= 0 ||
                state.IndexOf("Error", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                var msgs = new List<string>();
                foreach (var msg in Reflect.Items(Reflect.Get(result, "Messages")))
                    msgs.Add(Reflect.GetString(msg, "Description") ?? msg.ToString());
                throw new TiaException("导入 " + rel + " 失败（" + state + "）: " +
                    string.Join("; ", msgs),
                    "看消息定位：pragma/NETWORK 成对、END_RUNG、.s7res 同目录。",
                    ErrorCodes.ImportFailed);
            }
        }

        private object PlcByDevice(string deviceName)
        {
            foreach (var device in Reflect.Items(Reflect.Get(_project, "Devices")))
            {
                if (!string.Equals(PathGuard.SafeName(
                        Reflect.GetString(device, "Name") ?? ""), deviceName,
                        StringComparison.OrdinalIgnoreCase)) continue;
                foreach (var item in Reflect.Items(Reflect.Get(device, "DeviceItems")))
                {
                    var plc = GetSoftware(item, "Siemens.Engineering.SW.PlcSoftware");
                    if (plc != null) return plc;
                }
            }
            return FirstPlc();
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
            // 备份验证：归档文件不存在或为 0 字节视为失败，中止导入。
            bool backupOk = false;
            foreach (string bf in Directory.GetFiles(backupDir))
                if (Path.GetFileName(bf).StartsWith("project-" + stamp) &&
                    new FileInfo(bf).Length > 0) backupOk = true;
            if (!backupOk)
                throw new TiaException("备份归档未生成，已中止导入。",
                    "先在博途手动存档项目，再重试。没有备份绝不导入。",
                    ErrorCodes.InvalidState);
            // 只保留最近 N 份。
            var files = new List<string>(Directory.GetFiles(backupDir));
            files.Sort();
            while (files.Count > Config.BackupKeep)
            { File.Delete(files[0]); files.RemoveAt(0); }
            return target;
        }

        public string Compile(string device) => _worker.Run(() =>
        {
            EnsureConnected();
            return CompileBody(device);
        }, "compile");

        // 只回条数 + 前 N 条定位，完整结果落文件，省上下文。
        private string CompileBody(string onlyDevice)
        {
            int errors = 0, warnings = 0;
            var lines = new List<string>();
            foreach (var device in Reflect.Items(Reflect.Get(_project, "Devices")))
            {
                if (!string.IsNullOrEmpty(onlyDevice) &&
                    !string.Equals(Reflect.GetString(device, "Name"), onlyDevice,
                        StringComparison.OrdinalIgnoreCase)) continue;
                foreach (var item in Reflect.Items(Reflect.Get(device, "DeviceItems")))
                {
                    // 官方 Compiling a project：编译走 GetService<ICompilable>().Compile()，
                    // PlcSoftware/HmiTarget 本身没有 Compile 方法。PLC 与 HMI 都编译。
                    foreach (string swType in new[]
                    {
                        "Siemens.Engineering.SW.PlcSoftware",
                        "Siemens.Engineering.Hmi.HmiTarget",
                        "Siemens.Engineering.HmiUnified.HmiSoftware",
                    })
                    {
                        var sw = GetSoftware(item, swType);
                        if (sw == null) continue;
                        var compilable = GetService(sw,
                            "Siemens.Engineering.Compiler.ICompilable");
                        if (compilable == null) continue;
                        object result = Reflect.Call(compilable, "Compile");
                        // CompilerResult.State/ErrorCount/WarningCount（官方），
                        // Messages 树逐条收集定位。
                        CollectMessages(Reflect.Get(result, "Messages"),
                            lines, ref errors, ref warnings);
                    }
                }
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

        // GetService<T>() 的反射版：按类型全名匹配（DeviceItem 取软件、
        // 软件取 ICompilable 都走这里）。
        private object GetService(object obj, string typeName) =>
            GetSoftware(obj, typeName);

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
            // 所有权：附着用户的博途/项目绝不关、不 Dispose（会拆用户实例）；
            // 自己启动的也不强关界面，只释放引用，进程退出由系统回收。
            Log.Info("退出：博途" + (_portalIsOurs ? "（本程序启动）" : "（用户实例）") +
                     "保持原样，未关闭。");
            _portal = null;
            _project = null;
        }
    }
}
