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
    // Openness 封装。全部 Openness 调用经 MtaWorker 串行队列（见 MtaWorker 注释）；
    // status/doctor 例外：只读快照+文件系统检查，绕队列，队列堵死时也能报状态。
    // 签名按官方 V21 文档对照修正（v0.4.0）：
    // - 设备软件走 GetService<SoftwareContainer>().Software 再转型分发，
    //   不是 GetService<PlcSoftware>()（不存在这种取法）。
    // - ExportAsDocuments(目录, 无扩展名) 两参数，查返回 State/Messages；
    //   ImportFromDocuments 在组合接收者上：BlockGroup.Blocks / TypeGroup.Types，
    //   枚举 Siemens.Engineering.SW.ImportDocumentOptions。
    // - XML 导入走 Blocks.Import / TagTables.Import / Screens.Import。
    // - 软件单元走 GetService<PlcUnitProvider>().UnitGroup.Units + SafetyUnits。
    // - 经典屏走 ScreenFolder.Screens/Folders 递归，另导 TagFolder/
    //   VBScriptFolder/TextLists 等 XML。
    // - 备份枚举 ProjectArchivationMode。
    // 仍未真机验证，联调时对照报错修正。安全边界：只读写离线项目，
    // 永不下载/在线/启停 CPU，不绕保护与安全密码。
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

        // status/doctor 快照：在 MTA 线程连接/导出后更新，读侧不碰 Openness 对象。
        private volatile bool _snapConnected;
        private volatile string _snapProject;
        private volatile string _snapDevices;
        private volatile bool _snapPortalOurs;

        // 入队前捕获 AsyncLocal 的进度/取消，在工作线程恢复（AsyncLocal 不跨队列）。
        private string RunQueued(Func<string> work, string what)
        {
            var sink = Progress.CurrentSink;
            var cancelled = Progress.CurrentCancelled;
            return _worker.Run(
                () => Progress.RunWith(sink, cancelled, work), what, cancelled, 0);
        }

        private void ClearState()
        {
            _portal = null;
            _project = null;
            _portalIsOurs = false;
            _projectIsOurs = false;
            _meta.Clear();
            _snapConnected = false;
            _snapProject = null;
            _snapDevices = null;
            _snapPortalOurs = false;
        }

        public string Connect(string projectPath) => RunQueued(() =>
        {
            bool wasConnected = _portal != null;
            try
            {
                return ConnectBody(projectPath);
            }
            catch (Exception)
            {
                // 新连接失败回滚全部状态，可直接重试；不 Dispose 用户的博途，
                // 只忘掉引用（自己启动的实例重试时会以附着方式找回）。
                // 已有好连接时参数不符之类失败不清状态（portal_lost 除外，
                // EnsurePortalAlive 已自行清状态）。
                if (!wasConnected) ClearState();
                throw;
            }
        }, "connect");

        private string ConnectBody(string projectPath)
        {
            if (_portal != null)
            {
                EnsurePortalAlive();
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
                if (_project == null) _project = SingleProjectOrNull();
                UpdateSnapshot();
                return Envelope.Ok("已连接（复用现有连接）", StatusBody());
            }
            _baseAsm = OpennessLoader.Load("Siemens.Engineering.Base");
            // V21 模块化程序集：PlcSoftware 在 Step7、HmiSoftware 在
            // WinCCUnified、HmiTarget 在 WinCC，不预加载找不到类型。
            OpennessLoader.LoadModular();
            var tiaType = _baseAsm.GetType("Siemens.Engineering.TiaPortal")
                ?? throw new TiaException("Siemens.Engineering.TiaPortal 类型不存在。",
                    "确认装的是博途 V21 且含 Openness 选项。", ErrorCodes.NotSupported);
            Progress.Report("连接博途（若弹授权窗请点允许）");
            Log.Info("正在连接博途，若弹 Openness 授权窗请点允许…");
            _portal = AttachExisting(tiaType);
            _portalIsOurs = _portal == null;
            if (_portal == null) _portal = StartNew(tiaType);

            // 多项目 fail-closed：不管带不带 projectPath，>1 个打开的项目就报错，
            // 绝不猜用户想操作哪个。
            var projects = Reflect.ItemList(Reflect.Get(_portal, "Projects"));
            if (projects.Count > 1)
                throw new TiaException(
                    "博途里打开了 " + projects.Count + " 个项目，无法确定操作哪个。",
                    "在博途里只留一个项目打开，再 connect。",
                    ErrorCodes.InvalidState);
            if (!string.IsNullOrEmpty(projectPath))
            {
                string full = PathGuard.RequireProjectFile(projectPath);
                if (projects.Count == 1)
                {
                    _project = projects[0];
                    if (!string.Equals(Reflect.GetString(_project, "Path") ?? "",
                            full, StringComparison.OrdinalIgnoreCase))
                        throw new TiaException("博途里已打开别的项目，一个实例只能开一个。",
                            "关掉当前项目再 connect，或不带 projectPath。",
                            ErrorCodes.InvalidState);
                }
                else
                {
                    // 只用 Open，绝不 OpenWithUpgrade（会原地改用户旧版项目）。
                    _project = Reflect.Call(Reflect.Get(_portal, "Projects"), "Open",
                        new FileInfo(full));
                    _projectIsOurs = true;
                }
            }
            else if (projects.Count == 1)
            {
                _project = projects[0];
            }
            UpdateSnapshot();
            return Envelope.Ok("连接成功", StatusBody());
        }

        private object SingleProjectOrNull()
        {
            var projects = Reflect.ItemList(Reflect.Get(_portal, "Projects"));
            if (projects.Count > 1)
                throw new TiaException(
                    "博途里打开了 " + projects.Count + " 个项目，无法确定操作哪个。",
                    "在博途里只留一个项目打开，再 connect。",
                    ErrorCodes.InvalidState);
            return projects.Count == 1 ? projects[0] : null;
        }

        // Doctor：绕队列读快照 + 真查目录可写（探针文件），有 [x] headline 非 ok。
        public string Doctor()
        {
            var sb = new StringBuilder();
            int bad = 0;
            void Line(bool ok, string okText, string badText)
            {
                if (ok) sb.AppendLine("[ok] " + okText);
                else { bad++; sb.AppendLine("[x] " + badText); }
            }
            Line(OpennessLoader.Available,
                "Openness 程序集: " + OpennessLoader.Dir,
                "Openness 程序集未找到: " + OpennessLoader.Dir +
                "。修复: 装博途 V21 并勾选 Openness，或设 TIA_V21_PUBLICAPI。");
            Line(InOpennessGroup(),
                "当前用户在 Siemens TIA Openness 组",
                "当前用户不在 Siemens TIA Openness 组。" +
                "修复: 计算机管理加组后注销重登录（最常见卡点）。");
            string workErr;
            Line(DirWritable(Config.WorkDir, out workErr),
                "工作目录可写: " + Config.WorkDir,
                "工作目录不可写: " + Config.WorkDir + "（" + workErr +
                "）。修复: 换可写目录或改 TIA_MCP_WORKDIR。");
            string exportErr;
            Line(DirWritable(Config.DefaultExportDir, out exportErr),
                "导出目录可写: " + Config.DefaultExportDir,
                "导出目录不可写: " + Config.DefaultExportDir + "（" + exportErr +
                "）。修复: 换可写目录或改 TIA_MCP_EXPORT_DIR。");
            sb.AppendLine(Config.ReadOnly
                ? "[!] 只读模式开着，import_changed 实跑会被拒"
                : "[ok] 读写模式");
            sb.AppendLine(_snapConnected
                ? "[ok] 已连接博途" + (_snapPortalOurs ? "（本程序启动）" : "（附着用户实例）")
                : "[!] 未连接。下一步调 connect；首次会弹授权窗点允许" +
                  "（V21 起 AllowList 与版本无关，批准一次各版本通用）；" +
                  "只能连同一 Windows 用户下的博途。");
            if (_snapProject != null)
                sb.AppendLine("[ok] 项目: " + _snapProject);
            else if (_snapConnected)
                sb.AppendLine("[!] 没有打开的项目（attach 缺产品包时集合为空也长这样）。" +
                              "在博途打开项目，或确认缺的选件包已安装。");
            sb.AppendLine("队列: " + (_worker.Busy ? "忙" : "空闲") +
                          "，排队 " + _worker.Queued + "（doctor/status 绕队列，不受影响）");
            return bad > 0
                ? Envelope.FailText("doctor 体检发现 " + bad + " 项问题",
                    sb.ToString(), ErrorCodes.InvalidState)
                : Envelope.Ok("doctor 体检通过", sb.ToString());
        }

        private static bool DirWritable(string dir, out string error)
        {
            error = null;
            string probe = null;
            try
            {
                Directory.CreateDirectory(dir);
                probe = Path.Combine(dir, ".tia-doctor-probe-" +
                                     Guid.NewGuid().ToString("N"));
                File.WriteAllText(probe, "ok");
                File.Delete(probe);
                return true;
            }
            catch (Exception ex)
            {
                error = Text.Truncate(ex.Message, 160);
                try { if (probe != null && File.Exists(probe)) File.Delete(probe); }
                catch { }
                return false;
            }
        }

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

        // status 绕队列读快照：导出/编译堵住队列时也能立刻报忙闲。
        public string Status()
        {
            if (!_snapConnected)
                return Envelope.Ok("未连接",
                    "Openness 程序集: " + (OpennessLoader.Available
                        ? "已找到 " + OpennessLoader.Dir
                        : "未找到（" + OpennessLoader.Dir + "）") +
                    "\n队列: " + (_worker.Busy ? "忙" : "空闲") +
                    "，排队 " + _worker.Queued +
                    "\n下一步: 调 connect。首次连接博途会弹授权窗，请点允许。");
            var sb = new StringBuilder();
            sb.AppendLine("工作目录: " + Config.WorkDir);
            sb.AppendLine("队列: " + (_worker.Busy ? "忙" : "空闲") +
                          "，排队 " + _worker.Queued +
                          (Config.ReadOnly ? "，只读模式" : ""));
            if (_snapProject == null)
                sb.AppendLine("当前没有打开的项目。下一步: 在博途打开项目，或 connect 带 projectPath。");
            else
            {
                sb.AppendLine("项目: " + _snapProject);
                sb.AppendLine("设备:\n" + (_snapDevices ?? "  （无）"));
            }
            return Envelope.Ok("已连接", sb.ToString());
        }

        private void UpdateSnapshot()
        {
            _snapConnected = _portal != null;
            _snapPortalOurs = _portalIsOurs;
            if (_project == null) { _snapProject = null; _snapDevices = null; return; }
            _snapProject = Reflect.GetString(_project, "Name");
            var sb = new StringBuilder();
            int n = 0;
            foreach (var dev in Reflect.Items(Reflect.Get(_project, "Devices")))
            {
                n++;
                sb.AppendLine("  - " + Reflect.GetString(dev, "Name") +
                              " (" + Reflect.GetString(dev, "TypeIdentifier") + ")");
            }
            if (n == 0)
                sb.AppendLine("  （无设备：可能缺产品包，attach 时不抛异常只给空集合，" +
                              "确认项目选件包已安装）");
            _snapDevices = sb.ToString().TrimEnd();
        }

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
            sb.AppendLine(_snapDevices ?? "  （无）");
            return sb.ToString();
        }

        // 一次导出全部到本地文件夹，Pi 读文件不逐块调工具。
        // PLC 块/DB/UDT 走 SIMATIC SD 文本（含 F 块 s7dcl 可读视图 + xml 写回件），
        // 变量表/监控表 XML，触摸屏经典屏 XML / Unified 直接读拼 JSON，硬件写摘要。
        // 导不出的逐项记入 index.md 导出说明，如实报告不静默跳过。
        // 零软件/零导出明确报错且不动旧树（不假成功、不清掉上次好导出）。
        public string ExportAll(string outDir) => RunQueued(() =>
        {
            EnsureConnected();
            string dir = PathGuard.RequireExportDir(
                string.IsNullOrEmpty(outDir) ? Config.DefaultExportDir : outDir);
            Directory.CreateDirectory(dir);
            // 用户改过未导入的文件：manifest 损坏直接停手（Load 抛错），
            // 只有首次导出（无 manifest）才当空处理。
            var userEdited = new List<string>();
            if (Manifest.Exists(dir))
                userEdited.AddRange(Manifest.Diff(dir).Item1);
            string staging = Path.Combine(dir, ".staging");
            try
            {
                if (Directory.Exists(staging)) Directory.Delete(staging, true);
                Directory.CreateDirectory(staging);
                _meta.Clear();
                var notes = new List<string>();
                int exported = 0;
                int softwareFound = 0;
                Progress.Report("导出全部程序");
                foreach (var device in Reflect.Items(Reflect.Get(_project, "Devices")))
                {
                    string devName = PathGuard.SafeName(
                        Reflect.GetString(device, "Name") ?? "device");
                    Progress.Report("导出设备 " + devName);
                    foreach (var item in Reflect.Items(Reflect.Get(device, "DeviceItems")))
                    {
                        // 官方取法：GetService<SoftwareContainer>().Software 转型分发。
                        object software = GetSoftware(item);
                        if (software == null) continue;
                        softwareFound++;
                        string devDir = Path.Combine(staging, devName);
                        if (IsType(software, "Siemens.Engineering.SW.PlcSoftware"))
                            exported += ExportPlc(software, devDir, devName, notes);
                        else if (IsType(software,
                                     "Siemens.Engineering.HmiUnified.HmiSoftware"))
                            exported += ExportHmiUnified(software, devDir, devName, notes);
                        else if (IsType(software, "Siemens.Engineering.Hmi.HmiTarget"))
                            exported += ExportHmiClassic(software, devDir, devName, notes);
                        else
                            notes.Add("设备 " + devName + " 的软件类型 " +
                                      software.GetType().FullName +
                                      " 不在本工具导出范围，已跳过。");
                    }
                }
                if (softwareFound == 0)
                    throw new TiaException(
                        "项目里没找到任何可导出的软件（PLC/HMI），未动旧导出树。",
                        "确认项目含 PLC/HMI 设备且选件包已安装；attach 缺产品包时设备集合为空。",
                        ErrorCodes.ExportFailed);
                if (exported == 0)
                    throw new TiaException(
                        "找到 " + softwareFound + " 个软件但一项都没导出来，未动旧导出树。",
                        "看博途里项目是否已编译、块是否被保护；修好再 export_all。",
                        ErrorCodes.ExportFailed);
                WriteHardwareSummary(staging);
                WriteNetworkSummary(staging, notes);
                var sync = ExportSync.Sync(staging, dir, userEdited);
                Manifest.SaveMeta(dir, _meta);
                string index = IndexBuilder.Build(dir,
                    Reflect.GetString(_project, "Name") ?? "project", notes);
                Manifest.Save(dir, Manifest.Scan(dir));
                DiffPreview.SaveBase(dir);
                UpdateSnapshot();
                Log.Audit(dir, "export_all", "files=" + exported +
                          " synced=" + sync.Changed +
                          " staleDeleted=" + sync.DeletedStale.Count +
                          " notes=" + notes.Count);
                var body = new StringBuilder();
                body.AppendLine("先读地图: " + index + "（交叉引用 xref.md）");
                body.AppendLine("本次同步变化文件 " + sync.Changed +
                                " 个，其余未变；删除陈旧文件 " +
                                sync.DeletedStale.Count + " 个。");
                var overwritten = new List<string>();
                foreach (string rel in userEdited)
                    if (!sync.PreservedEdited.Contains(rel)) overwritten.Add(rel);
                if (overwritten.Count > 0)
                    body.AppendLine("警告: 以下文件你改过未导入，已被本次导出覆盖: " +
                                    Text.JoinCapped(overwritten));
                if (sync.PreservedEdited.Count > 0)
                    body.AppendLine("警告: 以下陈旧文件你改过未导入，已从导出树移除，" +
                                    "副本保留在 " + sync.PreservedDir + ": " +
                                    Text.JoinCapped(sync.PreservedEdited));
                if (notes.Count > 0)
                    body.AppendLine("导不出/降级 " + notes.Count +
                                    " 项，清单在 index.md 导出说明。");
                return Envelope.Ok("导出完成: " + exported + " 项，目录 " + dir,
                    body.ToString());
            }
            finally
            {
                try
                {
                    if (Directory.Exists(staging)) Directory.Delete(staging, true);
                }
                catch { }
            }
        }, "export_all");

        // meta key 用真实相对路径；值 设备|类型|组路径|语言|安全|软件单元。
        private void RecordMeta(string rel, string device, string kind,
            string group, string lang, bool safety, string unit = "")
        {
            _meta[rel] = device + "|" + kind + "|" + group + "|" + lang + "|" +
                         (safety ? "F" : "-") + "|" + unit;
        }

        private int ExportPlc(object plc, string dir, string devName,
            List<string> notes)
        {
            int n = ExportPlcBody(plc, dir, devName, devName, "", notes);
            // 软件单元（官方）：GetService<PlcUnitProvider>().UnitGroup.Units
            // + SafetyUnits，块/类型在 unit 内，不导就漏读。
            foreach (var unit in PlcUnits(plc))
            {
                string unitName = PathGuard.SafeName(
                    Reflect.GetString(unit, "Name") ?? "unit");
                string unitDir = Path.Combine(dir, "units", unitName);
                string unitRel = devName + "/units/" + unitName;
                try
                {
                    n += ExportPlcBody(unit, unitDir, unitRel, devName,
                        unitName, notes);
                }
                catch (Exception ex)
                { notes.Add("软件单元 " + unitName + " 导出失败: " +
                            Text.Truncate(ex.Message, 200)); }
            }
            return n;
        }

        private List<object> PlcUnits(object plc)
        {
            var units = new List<object>();
            var provider = GetService(plc,
                "Siemens.Engineering.SW.Units.PlcUnitProvider");
            if (provider == null) return units;
            var unitGroup = Reflect.Get(provider, "UnitGroup");
            units.AddRange(Reflect.ItemList(Reflect.Get(unitGroup, "Units")));
            // SafetyUnits 可能挂在 UnitGroup 或 provider 上，两处都查。
            units.AddRange(Reflect.ItemList(Reflect.Get(unitGroup, "SafetyUnits")));
            units.AddRange(Reflect.ItemList(Reflect.Get(provider, "SafetyUnits")));
            return units;
        }

        // plcOrUnit: PlcSoftware 或软件单元，都有 BlockGroup/TypeGroup/
        // TagTableGroup/WatchTableGroup。目录镜像组结构，meta key=真实路径。
        private int ExportPlcBody(object plc, string dir, string relDir,
            string devName, string unitName, List<string> notes)
        {
            int n = 0;
            n += ExportBlockGroup(Reflect.Get(plc, "BlockGroup"),
                Path.Combine(dir, "blocks"), relDir + "/blocks",
                devName, unitName, "", notes);
            n += ExportTypeGroup(Reflect.Get(plc, "TypeGroup"),
                Path.Combine(dir, "types"), relDir + "/types",
                devName, unitName, "", notes);
            n += ExportTagGroup(Reflect.Get(plc, "TagTableGroup"),
                Path.Combine(dir, "tags"), relDir + "/tags",
                devName, unitName, "", notes);
            n += ExportWatchGroup(Reflect.Get(plc, "WatchTableGroup"),
                Path.Combine(dir, "watch"), relDir + "/watch",
                devName, unitName, "", notes);
            return n;
        }

        private int ExportBlockGroup(object group, string dir, string relDir,
            string devName, string unitName, string groupPath, List<string> notes)
        {
            int n = 0;
            if (group == null) return 0;
            Directory.CreateDirectory(dir);
            foreach (var block in Reflect.Items(Reflect.Get(group, "Blocks")))
            {
                string name = Reflect.GetString(block, "Name");
                string lang = Reflect.GetString(block, "ProgrammingLanguage") ?? "";
                bool isSafety = lang.StartsWith("F", StringComparison.OrdinalIgnoreCase);
                try
                {
                    string file = ExportDocuments(block, dir);
                    string rel = relDir + "/" + file;
                    string detected = IndexBuilder.DetectLanguage(
                        Path.Combine(dir, file));
                    RecordMeta(rel, devName, "block", groupPath, detected,
                        isSafety, unitName);
                    n++;
                    // .s7res 跟随件也记 meta，导入分类靠它认跟随关系。
                    string res = Path.GetFileNameWithoutExtension(file) + ".s7res";
                    if (File.Exists(Path.Combine(dir, res)))
                        RecordMeta(relDir + "/" + res, devName, "block-res",
                            groupPath, detected, isSafety, unitName);
                    if (isSafety)
                    {
                        // F 块写回只认 XML，文本只是可读视图，两件都导。
                        string xmlName = PathGuard.SafeName(name ?? "block") + ".xml";
                        ExportXml(block, Path.Combine(dir, xmlName));
                        RecordMeta(relDir + "/" + xmlName, devName, "fblock-xml",
                            groupPath, detected, true, unitName);
                    }
                }
                catch (Exception ex)
                {
                    notes.Add("块 " + name + " (" + lang + ") 导出失败: " +
                        Text.Truncate(ex.Message, 200) +
                        "。常见原因: Know-how 保护/未编译/安全密码未知。");
                }
            }
            foreach (var sub in Reflect.Items(Reflect.Get(group, "Groups")))
            {
                string subName = PathGuard.SafeName(
                    Reflect.GetString(sub, "Name") ?? "group");
                string subPath = groupPath.Length > 0
                    ? groupPath + "/" + subName : subName;
                n += ExportBlockGroup(sub, Path.Combine(dir, subName),
                    relDir + "/" + subName, devName, unitName, subPath, notes);
            }
            return n;
        }

        private int ExportTypeGroup(object group, string dir, string relDir,
            string devName, string unitName, string groupPath, List<string> notes)
        {
            int n = 0;
            if (group == null) return 0;
            Directory.CreateDirectory(dir);
            foreach (var type in Reflect.Items(Reflect.Get(group, "Types")))
            {
                string name = Reflect.GetString(type, "Name");
                try
                {
                    string file = ExportDocuments(type, dir);
                    RecordMeta(relDir + "/" + file, devName, "udt", groupPath,
                        "-", false, unitName);
                    n++;
                }
                catch (Exception ex)
                {
                    notes.Add("UDT " + name + " 导出失败: " +
                              Text.Truncate(ex.Message, 200));
                }
            }
            foreach (var sub in Reflect.Items(Reflect.Get(group, "Groups")))
            {
                string subName = PathGuard.SafeName(
                    Reflect.GetString(sub, "Name") ?? "group");
                string subPath = groupPath.Length > 0
                    ? groupPath + "/" + subName : subName;
                n += ExportTypeGroup(sub, Path.Combine(dir, subName),
                    relDir + "/" + subName, devName, unitName, subPath, notes);
            }
            return n;
        }

        private int ExportTagGroup(object group, string dir, string relDir,
            string devName, string unitName, string groupPath, List<string> notes)
        {
            int n = 0;
            if (group == null) return 0;
            Directory.CreateDirectory(dir);
            foreach (var table in Reflect.Items(Reflect.Get(group, "TagTables")))
            {
                string name = PathGuard.SafeName(
                    Reflect.GetString(table, "Name") ?? "tags");
                try
                {
                    ExportXml(table, Path.Combine(dir, name + ".xml"));
                    RecordMeta(relDir + "/" + name + ".xml", devName, "tags",
                        groupPath, "-", false, unitName);
                    n++;
                }
                catch (Exception ex)
                {
                    notes.Add("变量表 " + name + " 导出失败: " +
                              Text.Truncate(ex.Message, 200));
                }
            }
            foreach (var sub in Reflect.Items(Reflect.Get(group, "Groups")))
            {
                string subName = PathGuard.SafeName(
                    Reflect.GetString(sub, "Name") ?? "group");
                string subPath = groupPath.Length > 0
                    ? groupPath + "/" + subName : subName;
                n += ExportTagGroup(sub, Path.Combine(dir, subName),
                    relDir + "/" + subName, devName, unitName, subPath, notes);
            }
            return n;
        }

        private int ExportWatchGroup(object group, string dir, string relDir,
            string devName, string unitName, string groupPath, List<string> notes)
        {
            int n = 0;
            if (group == null) return 0;
            foreach (var table in Reflect.Items(Reflect.Get(group, "WatchTables")))
            {
                string name = PathGuard.SafeName(
                    Reflect.GetString(table, "Name") ?? "watch");
                try
                {
                    Directory.CreateDirectory(dir);
                    ExportXml(table, Path.Combine(dir, name + ".xml"));
                    RecordMeta(relDir + "/" + name + ".xml", devName, "watch",
                        groupPath, "-", false, unitName);
                    n++;
                }
                catch (Exception ex)
                {
                    notes.Add("监控表 " + name + " 导出失败（不一致表会被拒）: " +
                              Text.Truncate(ex.Message, 200));
                }
            }
            foreach (var sub in Reflect.Items(Reflect.Get(group, "Groups")))
            {
                string subName = PathGuard.SafeName(
                    Reflect.GetString(sub, "Name") ?? "group");
                string subPath = groupPath.Length > 0
                    ? groupPath + "/" + subName : subName;
                n += ExportWatchGroup(sub, Path.Combine(dir, subName),
                    relDir + "/" + subName, devName, unitName, subPath, notes);
            }
            return n;
        }

        // 官方签名 ExportAsDocuments(DirectoryInfo, string 无扩展名)，
        // 返回结果查 State/Messages（不抛异常≠成功）；目标文件已存在会抛错先清。
        // 返回实际生成的文件名（以磁盘为准，meta key 才真实）。
        private string ExportDocuments(object obj, string dir)
        {
            string name = Reflect.GetString(obj, "Name") ?? "block";
            string safe = PathGuard.SafeName(name);
            foreach (string ext in new[] { ".s7dcl", ".s7res" })
                foreach (string baseName in new[] { name, safe })
                {
                    string f = Path.Combine(dir, baseName + ext);
                    if (File.Exists(f)) File.Delete(f);
                }
            object result = Reflect.Call(obj, "ExportAsDocuments",
                new DirectoryInfo(dir), name);
            CheckResult(result, "导出 " + name, requireResult: false);
            foreach (string baseName in new[] { name, safe })
                if (File.Exists(Path.Combine(dir, baseName + ".s7dcl")))
                    return baseName + ".s7dcl";
            throw new TiaException("导出 " + name + " 后没找到 .s7dcl 文件。",
                "块可能未编译或被保护；先在博途编译再导出。",
                ErrorCodes.ExportFailed);
        }

        private void ExportXml(object obj, string file)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            if (File.Exists(file)) File.Delete(file);
            Reflect.Call(obj, "Export", new FileInfo(file),
                Reflect.EnumValue(_baseAsm,
                    "Siemens.Engineering.ExportOptions", "WithDefaults"));
            if (!File.Exists(file))
                throw new TiaException("XML 导出后文件不存在: " + file,
                    "对象可能不一致/未编译；先在博途处理再导出。",
                    ErrorCodes.ExportFailed);
        }

        // Unified 屏无导出方法：对象模型逐控件直接读，拼 JSON 给 Pi（只读视图）。
        private int ExportHmiUnified(object hmi, string dir, string devName,
            List<string> notes)
        {
            string hmiDir = Path.Combine(dir, "hmi");
            Directory.CreateDirectory(hmiDir);
            int n = 0;
            var json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            foreach (var screen in Reflect.Items(Reflect.Get(hmi, "Screens")))
            {
                string name = PathGuard.SafeName(
                    Reflect.GetString(screen, "Name") ?? "screen");
                try
                {
                    var data = new Dictionary<string, object>
                    {
                        ["name"] = Reflect.GetString(screen, "Name"),
                        ["items"] = ReadScreenItems(screen)
                    };
                    File.WriteAllText(Path.Combine(hmiDir, name + ".json"),
                        json.Serialize(data), Encoding.UTF8);
                    RecordMeta(devName + "/hmi/" + name + ".json", devName,
                        "hmi-unified-screen", "", "-", false);
                    n++;
                }
                catch (Exception ex)
                {
                    notes.Add("Unified 画面 " + name + " 读取失败: " +
                              Text.Truncate(ex.Message, 200));
                }
            }
            foreach (var script in Reflect.Items(Reflect.Get(hmi, "Scripts")))
            {
                string name = PathGuard.SafeName(
                    Reflect.GetString(script, "Name") ?? "script");
                string code = Reflect.GetString(script, "ScriptCode");
                if (code == null)
                {
                    notes.Add("Unified 脚本 " + name +
                              " 未读到源码（属性名待真机核实）。");
                    continue;
                }
                File.WriteAllText(Path.Combine(hmiDir, name + ".js"), code,
                    Encoding.UTF8);
                RecordMeta(devName + "/hmi/" + name + ".js", devName,
                    "hmi-unified-script", "", "-", false);
                n++;
            }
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
                    var tags = new List<string>();
                    foreach (var t in Reflect.Items(Reflect.Get(item, "Tags")))
                        tags.Add(Reflect.GetString(t, "Name"));
                    if (tags.Count > 0) d["tags"] = tags;
                    items.Add(d);
                }
            }
            catch (Exception ex)
            {
                notes.Add("HMI " + prop + " 读取失败: " +
                          Text.Truncate(ex.Message, 200));
                return 0;
            }
            if (items.Count == 0) return 0;
            var json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            File.WriteAllText(Path.Combine(hmiDir, kind + ".json"),
                json.Serialize(items), Encoding.UTF8);
            RecordMeta(devName + "/hmi/" + kind + ".json", devName, kind,
                "", "-", false);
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
        // 画面走 ScreenFolder.Screens/Folders 递归；另补 TagFolder/
        // VBScriptFolder/TextLists 等文件夹的 XML 导出（只读，导入明确拒绝，
        // 画面 XML 可经 Screens.Import 写回）。
        private int ExportHmiClassic(object hmi, string dir, string devName,
            List<string> notes)
        {
            int n = 0;
            n += ExportClassicFolder(Reflect.Get(hmi, "ScreenFolder"),
                Path.Combine(dir, "hmi", "screens"),
                devName + "/hmi/screens", devName, "hmi-classic-screen",
                new[] { "Screens" }, "", notes);
            n += ExportClassicFolder(FirstProp(hmi, "TagFolder"),
                Path.Combine(dir, "hmi", "tags"),
                devName + "/hmi/tags", devName, "hmi-classic-tags",
                new[] { "TagTables", "Tags" }, "", notes);
            n += ExportClassicFolder(FirstProp(hmi, "VBScriptFolder", "ScriptFolder"),
                Path.Combine(dir, "hmi", "scripts"),
                devName + "/hmi/scripts", devName, "hmi-classic-scripts",
                new[] { "Scripts", "VBScripts" }, "", notes);
            n += ExportClassicFolder(
                FirstProp(hmi, "TextListFolder", "TextListsFolder"),
                Path.Combine(dir, "hmi", "textlists"),
                devName + "/hmi/textlists", devName, "hmi-classic-textlists",
                new[] { "TextLists" }, "", notes);
            // TextLists 也可能直接挂在 HmiTarget 上。
            foreach (var tl in Reflect.Items(Reflect.Get(hmi, "TextLists")))
            {
                string name = PathGuard.SafeName(
                    Reflect.GetString(tl, "Name") ?? "textlist");
                try
                {
                    ExportXml(tl, Path.Combine(dir, "hmi", "textlists",
                        name + ".xml"));
                    RecordMeta(devName + "/hmi/textlists/" + name + ".xml",
                        devName, "hmi-classic-textlists", "", "-", false);
                    n++;
                }
                catch (Exception ex)
                {
                    notes.Add("经典屏文本列表 " + name + " 导出失败: " +
                              Text.Truncate(ex.Message, 200));
                }
            }
            notes.Add("经典屏报警 Openness 无 API，未导出；需在博途界面查看。");
            return n;
        }

        private static object FirstProp(object obj, params string[] props)
        {
            foreach (string p in props)
            {
                var v = Reflect.Get(obj, p);
                if (v != null) return v;
            }
            return null;
        }

        private int ExportClassicFolder(object folder, string dir, string relDir,
            string devName, string kind, string[] collections, string folderPath,
            List<string> notes)
        {
            int n = 0;
            if (folder == null) return 0;
            foreach (string coll in collections)
            {
                foreach (var item in Reflect.Items(Reflect.Get(folder, coll)))
                {
                    string name = PathGuard.SafeName(
                        Reflect.GetString(item, "Name") ?? "item");
                    if (!Reflect.HasMethod(item, "Export"))
                    {
                        notes.Add("经典屏 " + kind + " " + name +
                                  " 无 Export 方法，未导出。");
                        continue;
                    }
                    try
                    {
                        ExportXml(item, Path.Combine(dir, name + ".xml"));
                        RecordMeta(relDir + "/" + name + ".xml", devName, kind,
                            folderPath, "-", false);
                        n++;
                    }
                    catch (Exception ex)
                    {
                        notes.Add("经典屏 " + kind + " " + name + " 导出失败: " +
                                  Text.Truncate(ex.Message, 200));
                    }
                }
            }
            foreach (var sub in Reflect.Items(Reflect.Get(folder, "Folders")))
            {
                string subName = PathGuard.SafeName(
                    Reflect.GetString(sub, "Name") ?? "folder");
                string subPath = folderPath.Length > 0
                    ? folderPath + "/" + subName : subName;
                n += ExportClassicFolder(sub, Path.Combine(dir, subName),
                    relDir + "/" + subName, devName, kind, collections,
                    subPath, notes);
            }
            return n;
        }

        private void WriteHardwareSummary(string dir)
        {
            var sb = new StringBuilder();
            sb.AppendLine("# 硬件摘要（只读生成物，改动不导入）");
            foreach (var dev in Reflect.Items(Reflect.Get(_project, "Devices")))
            {
                sb.AppendLine("- " + Reflect.GetString(dev, "Name") +
                              " (" + Reflect.GetString(dev, "TypeIdentifier") + ")");
                foreach (var item in Reflect.Items(Reflect.Get(dev, "DeviceItems")))
                    sb.AppendLine("  - " + Reflect.GetString(item, "Name") +
                                  " (" + Reflect.GetString(item, "TypeIdentifier") + ")");
            }
            File.WriteAllText(Path.Combine(dir, "hardware.md"), sb.ToString(),
                Encoding.UTF8);
        }

        private void WriteNetworkSummary(string dir, List<string> notes)
        {
            var sb = new StringBuilder();
            sb.AppendLine("# 网络摘要（只读生成物，改动不导入）");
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
            File.WriteAllText(Path.Combine(dir, "network.md"), sb.ToString(),
                Encoding.UTF8);
        }

        // 写操作流水线，顺序不能变：算改动 → 分类（跳过/拒绝明示）→ 预览/冲突检查
        // → 备份 → 按 meta 路由依依赖顺序导入 → 查导入结果 → 编译 → 失败回滚 → 保存。
        public string ImportChanged(string dirArg, bool dryRun, bool force, bool save)
            => RunQueued(() =>
        {
            EnsureConnected();
            string dir = PathGuard.RequireExportDir(
                string.IsNullOrEmpty(dirArg) ? Config.DefaultExportDir : dirArg);
            var diff = Manifest.Diff(dir); // manifest/meta 损坏在此停手抛错
            var meta = Manifest.LoadMeta(dir);
            if (diff.Item1.Count == 0 && diff.Item2.Count == 0)
                return Envelope.Ok("没有改动，未导入", "文件与上次导出一致。");
            if (diff.Item2.Count > 0)
                throw new TiaException("有文件被删除: " +
                    Text.JoinCapped(diff.Item2) + "。删除不自动同步到项目。",
                    "恢复文件后重试；真要删块请在博途界面手动删。",
                    ErrorCodes.InvalidState);

            var plan = ImportPlan.Classify(diff.Item1, meta);
            var importable = OrderForImport(
                ImportPlan.Rels(plan, ImportPlan.Verdict.Importable), meta);
            var skipped = ImportPlan.Describe(plan, ImportPlan.Verdict.Skipped,
                "跳过（不导入）");
            var rejected = ImportPlan.Describe(plan, ImportPlan.Verdict.Rejected,
                "拒绝（不自动导入）");
            string planNote = string.Join("\n",
                new[] { skipped, rejected }).Trim();

            if (dryRun)
            {
                Log.Audit(dir, "import_changed dryRun",
                    "importable=" + importable.Count);
                string preview = importable.Count > 0
                    ? DiffPreview.Preview(dir, importable) : "（无可导入文件）";
                return Envelope.Ok("dryRun 预览: " + importable.Count +
                    " 个文件将导入（未动项目）",
                    preview +
                    (planNote.Length > 0 ? "\n" + planNote : "") +
                    "\n确认无误后 import_changed 不带 dryRun 实跑。");
            }
            if (rejected.Length > 0)
                throw new TiaException("有改动本工具不自动导入，已停手未动项目:\n" +
                    rejected,
                    "按上面原因处理（恢复文件/改 F 块 XML/在博途界面改）后重试。",
                    ErrorCodes.NotSupported);
            if (importable.Count == 0)
            {
                // 只有只读生成物被改：接受为新基线（下次导出覆盖），不备份不编译。
                Manifest.Save(dir, Manifest.Scan(dir));
                DiffPreview.SaveBase(dir);
                Log.Audit(dir, "import_changed skipped-only",
                    "changed=" + diff.Item1.Count);
                return Envelope.Ok("没有可导入的改动，未动项目",
                    planNote + "\n只读生成物的改动已记为基线，下次 export_all 会覆盖。");
            }

            // 冲突检查：项目在博途里有未保存改动时，导入可能覆盖别人的工作。
            object modified = Reflect.Get(_project, "IsModified");
            if (modified is bool && (bool)modified && !force)
                throw new TiaException("项目在博途里有未保存改动，导入可能覆盖。",
                    "先在博途保存或撤销；确认要覆盖再 force=true。",
                    ErrorCodes.StateChanged);

            Progress.Report("备份项目");
            string backup = BackupProject(dir);
            Log.Audit(dir, "import_changed start",
                "changed=" + string.Join(",", importable) + " backup=" + backup);
            try
            {
                int i = 0;
                foreach (string rel in importable)
                {
                    Progress.Report("导入 " + (++i) + "/" + importable.Count +
                                    " " + rel);
                    ImportFile(dir, rel, meta);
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
                IndexBuilder.Build(dir,
                    Reflect.GetString(_project, "Name") ?? "project", null);
                UpdateSnapshot();
                Log.Audit(dir, "import_changed ok", "changed=" + importable.Count);
                return Envelope.Ok("导入成功: " + importable.Count +
                    " 个文件，" + saved,
                    Text.JoinCapped(importable, "\n") + "\n" + compile +
                    (planNote.Length > 0 ? "\n" + planNote : "") +
                    "\n备份在 " + backup + "。下载到 PLC 请手动。");
            }
            catch (Exception ex)
            {
                Log.Audit(dir, "import_changed rollback", ex.Message);
                if (Reflect.IsPortalLost(ex) ||
                    (ex is TiaException &&
                     ((TiaException)ex).Code == ErrorCodes.PortalLost))
                    ClearState();
                var tia = ex as TiaException;
                throw new TiaException(ex.Message +
                    "\n已保留备份 " + backup + "，项目可能处于中间状态。",
                    "在博途里关项目不保存，再用备份恢复；F 块导入失败留孤儿引用时必须这样清。",
                    tia != null ? tia.Code : ErrorCodes.ImportFailed);
            }
        }, "import_changed");

        // 依赖顺序：UDT → 变量表 → 块文本 → F XML → 经典屏画面。
        private static List<string> OrderForImport(List<string> importable,
            Dictionary<string, string> meta)
        {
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
            var sorted = new List<string>(importable);
            sorted.Sort((a, b) =>
            {
                int r = Rank(a).CompareTo(Rank(b));
                return r != 0 ? r : string.Compare(a, b, StringComparison.Ordinal);
            });
            return sorted;
        }

        // meta 解析：设备|类型|组路径|语言|安全|软件单元。
        // 无 meta 的新增文件按路径推断（设备/blocks|types|tags/组…），
        // 但设备必须真实存在，找不到 fail-closed，绝不回退到第一个 PLC。
        private sealed class MetaInfo
        {
            public string Device, Kind, Group, Unit;
            public bool Safety;
        }

        private static MetaInfo ParseMeta(string rel,
            Dictionary<string, string> meta)
        {
            string m;
            if (meta.TryGetValue(rel, out m))
            {
                var p = m.Split('|');
                return new MetaInfo
                {
                    Device = p.Length > 0 ? p[0] : "",
                    Kind = p.Length > 1 ? p[1] : "",
                    Group = p.Length > 2 ? p[2] : "",
                    Safety = p.Length > 4 && p[4] == "F",
                    Unit = p.Length > 5 ? p[5] : ""
                };
            }
            var seg = rel.Split('/');
            var info = new MetaInfo { Device = seg[0], Kind = "", Group = "", Unit = "" };
            int idx = 1;
            if (seg.Length > 3 && seg[1] == "units")
            {
                info.Unit = seg[2];
                idx = 3;
            }
            if (seg.Length > idx + 1)
            {
                string area = seg[idx];
                info.Kind = area == "blocks" ? "block"
                    : area == "types" ? "udt"
                    : area == "tags" ? "tags" : "";
                if (seg.Length > idx + 2)
                    info.Group = string.Join("/",
                        seg, idx + 1, seg.Length - idx - 2);
            }
            if (rel.EndsWith(".xml") && info.Kind == "block")
                info.Kind = "fblock-xml";
            return info;
        }

        private void ImportFile(string dir, string rel,
            Dictionary<string, string> meta)
        {
            string full = Path.Combine(dir,
                rel.Replace('/', Path.DirectorySeparatorChar));
            var info = ParseMeta(rel, meta);

            if (info.Kind == "hmi-classic-screen")
            {
                object hmi = SoftwareByDevice(info.Device,
                    "Siemens.Engineering.Hmi.HmiTarget", rel);
                object folder = NavigateFolders(
                    Reflect.Get(hmi, "ScreenFolder"), info.Group, rel);
                object screens = Reflect.Get(folder, "Screens");
                if (screens == null)
                    throw new TiaException("经典屏画面文件夹无 Screens 组合: " + rel,
                        "在博途界面导入该画面 XML。", ErrorCodes.NotSupported);
                object result = Reflect.Call(screens, "Import",
                    new FileInfo(full),
                    Reflect.EnumValue(_baseAsm,
                        "Siemens.Engineering.ImportOptions", "Override"));
                CheckResult(result, "导入 " + rel, requireResult: false);
                return;
            }

            object plc = SoftwareByDevice(info.Device,
                "Siemens.Engineering.SW.PlcSoftware", rel);
            object owner = plc;
            if (!string.IsNullOrEmpty(info.Unit))
            {
                owner = null;
                foreach (var unit in PlcUnits(plc))
                    if (string.Equals(PathGuard.SafeName(
                            Reflect.GetString(unit, "Name") ?? ""), info.Unit,
                            StringComparison.OrdinalIgnoreCase))
                        owner = unit;
                if (owner == null)
                    throw new TiaException(
                        "软件单元不存在: " + info.Unit + "（文件 " + rel + "）。",
                        "重新 export_all 刷新目录结构，或恢复该文件。",
                        ErrorCodes.NotFound);
            }

            if (rel.EndsWith(".s7dcl"))
            {
                bool isUdt = info.Kind == "udt";
                object group = NavigateGroups(
                    Reflect.Get(owner, isUdt ? "TypeGroup" : "BlockGroup"),
                    info.Group, rel);
                // 组合接收者：BlockGroup.Blocks / TypeGroup.Types；
                // 枚举 Siemens.Engineering.SW.ImportDocumentOptions。
                object receiver = Reflect.Get(group, isUdt ? "Types" : "Blocks");
                if (receiver == null)
                    throw new TiaException("导入接收者不存在: " + rel,
                        "把这条报错发给维护者对照 V21 API。",
                        ErrorCodes.NotSupported);
                object result = Reflect.Call(receiver, "ImportFromDocuments",
                    new DirectoryInfo(Path.GetDirectoryName(full)),
                    Path.GetFileNameWithoutExtension(full),
                    Reflect.EnumValue(_baseAsm,
                        "Siemens.Engineering.SW.ImportDocumentOptions",
                        "Override"));
                CheckResult(result, "导入 " + rel, requireResult: true);
            }
            else if (rel.EndsWith(".xml"))
            {
                bool isTags = info.Kind == "tags";
                object group = NavigateGroups(
                    Reflect.Get(owner, isTags ? "TagTableGroup" : "BlockGroup"),
                    info.Group, rel);
                // XML 导入组合接收者：Blocks.Import / TagTables.Import。
                object receiver = Reflect.Get(group,
                    isTags ? "TagTables" : "Blocks");
                if (receiver == null)
                    throw new TiaException("XML 导入接收者不存在: " + rel,
                        "把这条报错发给维护者对照 V21 API。",
                        ErrorCodes.NotSupported);
                object result = Reflect.Call(receiver, "Import",
                    new FileInfo(full),
                    Reflect.EnumValue(_baseAsm,
                        "Siemens.Engineering.ImportOptions", "Override"));
                CheckResult(result, "导入 " + rel, requireResult: false);
            }
            else
            {
                throw new TiaException("不支持自动导入的文件: " + rel,
                    "PLC 块改 .s7dcl，F 块改 .xml，变量表改 tags 下 XML。",
                    ErrorCodes.NotSupported);
            }
        }

        // 按 meta 组路径逐级下钻 Groups，任一级找不到 fail-closed。
        private static object NavigateGroups(object group, string groupPath,
            string rel)
        {
            if (group == null)
                throw new TiaException("目标组不存在（文件 " + rel + "）。",
                    "重新 export_all 刷新目录结构。", ErrorCodes.NotFound);
            if (string.IsNullOrEmpty(groupPath)) return group;
            foreach (string seg in groupPath.Split('/'))
            {
                object next = null;
                foreach (var sub in Reflect.Items(Reflect.Get(group, "Groups")))
                    if (string.Equals(PathGuard.SafeName(
                            Reflect.GetString(sub, "Name") ?? ""), seg,
                            StringComparison.OrdinalIgnoreCase))
                        next = sub;
                if (next == null)
                    throw new TiaException(
                        "组路径不存在: " + groupPath + "（文件 " + rel + "）。",
                        "组可能被改名/删除；重新 export_all 或恢复该文件。",
                        ErrorCodes.NotFound);
                group = next;
            }
            return group;
        }

        private static object NavigateFolders(object folder, string folderPath,
            string rel)
        {
            if (folder == null)
                throw new TiaException("经典屏画面文件夹不存在（文件 " + rel + "）。",
                    "重新 export_all 刷新目录结构。", ErrorCodes.NotFound);
            if (string.IsNullOrEmpty(folderPath)) return folder;
            foreach (string seg in folderPath.Split('/'))
            {
                object next = null;
                foreach (var sub in Reflect.Items(Reflect.Get(folder, "Folders")))
                    if (string.Equals(PathGuard.SafeName(
                            Reflect.GetString(sub, "Name") ?? ""), seg,
                            StringComparison.OrdinalIgnoreCase))
                        next = sub;
                if (next == null)
                    throw new TiaException(
                        "画面文件夹不存在: " + folderPath + "（文件 " + rel + "）。",
                        "重新 export_all 或恢复该文件。", ErrorCodes.NotFound);
                folder = next;
            }
            return folder;
        }

        // 结果状态白名单：只有明确成功/警告才算过，未知状态 fail-closed。
        private static void CheckResult(object result, string what,
            bool requireResult)
        {
            if (result == null)
            {
                if (requireResult)
                    throw new TiaException(what + " 无返回结果，无法确认成功。",
                        "在博途界面确认该对象状态；把这条报错发给维护者。",
                        ErrorCodes.ImportFailed);
                return;
            }
            // XML Import（Blocks/TagTables/Screens）可能返回导入对象列表
            // 而非带 State 的结果：列表即成功；无 State 属性且不要求结果时放行。
            // 带 State 的结果（文档导入/导出）严格走白名单。
            if (result is System.Collections.IEnumerable) return;
            if (!Reflect.HasProperty(result, "State"))
            {
                if (requireResult)
                    throw new TiaException(what + " 返回结果无 State，无法确认成功。",
                        "在博途界面确认该对象状态；把这条报错发给维护者。",
                        ErrorCodes.ImportFailed);
                return;
            }
            string state = Reflect.GetString(result, "State") ?? "";
            bool ok = state.IndexOf("Success", StringComparison.OrdinalIgnoreCase) >= 0 ||
                      state.IndexOf("Succeeded", StringComparison.OrdinalIgnoreCase) >= 0 ||
                      state.IndexOf("Completed", StringComparison.OrdinalIgnoreCase) >= 0 ||
                      state.IndexOf("Warning", StringComparison.OrdinalIgnoreCase) >= 0;
            if (!ok)
            {
                var msgs = new List<string>();
                foreach (var msg in Reflect.Items(Reflect.Get(result, "Messages")))
                    msgs.Add(Text.Truncate(
                        Reflect.GetString(msg, "Description") ?? msg.ToString(),
                        200));
                throw new TiaException(what + " 失败（State=" +
                    (state.Length > 0 ? state : "空") + "）: " +
                    Text.JoinCapped(msgs, "; ", 10),
                    "看消息定位：pragma/NETWORK 成对、END_RUNG、.s7res 同目录、" +
                    "F 块先登录安全程序。",
                    ErrorCodes.ImportFailed);
            }
        }

        // 按设备名找指定类型软件，找不到/同名多义 fail-closed（删 FirstPlc 回退）。
        private object SoftwareByDevice(string deviceName, string typeName,
            string rel)
        {
            object found = null;
            int matches = 0;
            foreach (var device in Reflect.Items(Reflect.Get(_project, "Devices")))
            {
                if (!string.Equals(PathGuard.SafeName(
                        Reflect.GetString(device, "Name") ?? ""), deviceName,
                        StringComparison.OrdinalIgnoreCase)) continue;
                matches++;
                foreach (var item in Reflect.Items(
                             Reflect.Get(device, "DeviceItems")))
                {
                    object software = GetSoftware(item);
                    if (software != null && IsType(software, typeName))
                        found = software;
                }
            }
            if (matches == 0)
                throw new TiaException(
                    "设备不存在: " + deviceName + "（文件 " + rel + "）。",
                    "设备可能被改名/删除；重新 export_all 或恢复该文件。" +
                    "不会自动导到别的设备。",
                    ErrorCodes.NotFound);
            if (matches > 1)
                throw new TiaException(
                    "设备名 " + deviceName + " 对应多个设备，无法确定导入目标。",
                    "在博途里改成唯一设备名后重新 export_all。",
                    ErrorCodes.InvalidState);
            if (found == null)
                throw new TiaException(
                    "设备 " + deviceName + " 上没有 " + typeName + " 软件。",
                    "确认设备类型与选件包；重新 export_all。",
                    ErrorCodes.NotFound);
            return found;
        }

        private string BackupProject(string dir)
        {
            string backupDir = Path.Combine(dir, ".backups");
            Directory.CreateDirectory(backupDir);
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            string target = Path.Combine(backupDir, "project-" + stamp);
            // 官方枚举 ProjectArchivationMode（不是 ProjectArchiveMode）。
            try
            {
                Reflect.Call(_project, "Archive", new DirectoryInfo(backupDir),
                    "project-" + stamp,
                    Reflect.EnumValue(_baseAsm,
                        "Siemens.Engineering.ProjectArchivationMode",
                        "Compressed"));
            }
            catch (Exception ex)
            {
                throw new TiaException("备份失败，已中止导入: " +
                    Text.Truncate(ex.Message, 300),
                    "先在博途手动存档项目，再重试。没有备份绝不导入。",
                    ErrorCodes.InvalidState);
            }
            bool backupOk = false;
            foreach (string bf in Directory.GetFiles(backupDir))
                if (Path.GetFileName(bf).StartsWith("project-" + stamp) &&
                    new FileInfo(bf).Length > 0) backupOk = true;
            if (!backupOk)
                throw new TiaException("备份归档未生成，已中止导入。",
                    "先在博途手动存档项目，再重试。没有备份绝不导入。",
                    ErrorCodes.InvalidState);
            var files = new List<string>(Directory.GetFiles(backupDir));
            files.Sort();
            while (files.Count > Config.BackupKeep)
            { File.Delete(files[0]); files.RemoveAt(0); }
            return target;
        }

        public string Compile(string device) => RunQueued(() =>
        {
            EnsureConnected();
            return CompileBody(device);
        }, "compile");

        // 条数以 CompilerResult.ErrorCount/WarningCount 为准（官方），
        // Messages 只取定位；错误优先、单条截断、封顶。实际编译数必须 >0，
        // 指定 device 无匹配明确报错，禁止零编译假成功。
        private string CompileBody(string onlyDevice)
        {
            int errors = 0, warnings = 0, compiled = 0;
            bool deviceMatched = string.IsNullOrEmpty(onlyDevice);
            var errorLines = new List<string>();
            var warningLines = new List<string>();
            foreach (var device in Reflect.Items(Reflect.Get(_project, "Devices")))
            {
                if (!string.IsNullOrEmpty(onlyDevice) &&
                    !string.Equals(Reflect.GetString(device, "Name"), onlyDevice,
                        StringComparison.OrdinalIgnoreCase)) continue;
                deviceMatched = true;
                foreach (var item in Reflect.Items(Reflect.Get(device, "DeviceItems")))
                {
                    object software = GetSoftware(item);
                    if (software == null) continue;
                    // 官方 Compiling a project：GetService<ICompilable>().Compile()，
                    // PlcSoftware/HmiTarget 本身没有 Compile 方法。
                    var compilable = GetService(software,
                        "Siemens.Engineering.Compiler.ICompilable");
                    if (compilable == null) continue;
                    object result = Reflect.Call(compilable, "Compile");
                    compiled++;
                    errors += IntProp(result, "ErrorCount");
                    warnings += IntProp(result, "WarningCount");
                    CollectMessages(Reflect.Get(result, "Messages"),
                        errorLines, warningLines);
                }
            }
            if (!deviceMatched)
                throw new TiaException("设备不存在: " + onlyDevice + "。",
                    "用 status 看设备清单，device 传准确设备名。",
                    ErrorCodes.NotFound);
            if (compiled == 0)
                throw new TiaException(
                    "没有实际编译任何软件" +
                    (string.IsNullOrEmpty(onlyDevice) ? "" : "（设备 " + onlyDevice + "）") +
                    "，不报假成功。",
                    "确认项目含 PLC/HMI 且选件包已安装；先 doctor/status。",
                    ErrorCodes.CompileFailed);
            // ErrorCount 缺失（属性读不到）时用消息条数兜底，不把错误吞成 0。
            if (errors == 0 && errorLines.Count > 0) errors = errorLines.Count;
            if (warnings == 0 && warningLines.Count > 0)
                warnings = warningLines.Count;
            string head = errors > 0
                ? "error: 编译失败，错误 " + errors + " 条，警告 " + warnings +
                  " 条（编译 " + compiled + " 个软件）"
                : "ok: 编译通过，警告 " + warnings + " 条（编译 " + compiled +
                  " 个软件）";
            var lines = new List<string>();
            lines.AddRange(errorLines);
            lines.AddRange(warningLines);
            var sb = new StringBuilder(head);
            int show = Math.Min(lines.Count,
                Math.Min(Config.MaxCompileItems, Text.MaxListItems));
            for (int i = 0; i < show; i++) sb.Append("\n").Append(lines[i]);
            if (lines.Count > show)
                sb.Append("\n…其余 " + (lines.Count - show) +
                          " 条省略，改好前几条再编译。");
            return sb.ToString();
        }

        private static int IntProp(object obj, string prop)
        {
            object v = Reflect.Get(obj, prop);
            if (v == null) return 0;
            try { return Convert.ToInt32(v); } catch { return 0; }
        }

        private void CollectMessages(object messages, List<string> errorLines,
            List<string> warningLines)
        {
            foreach (var m in Reflect.Items(messages))
            {
                string state = Reflect.GetString(m, "State") ?? "";
                string text = Reflect.GetString(m, "Description") ?? m.ToString();
                string path = Reflect.GetString(m, "Path") ?? "";
                string line = Text.Truncate(
                    (path.Length > 0 ? path + " " : "") + text, 200);
                if (state.IndexOf("Error", StringComparison.OrdinalIgnoreCase) >= 0)
                    errorLines.Add("[错误] " + line);
                else if (state.IndexOf("Warning",
                             StringComparison.OrdinalIgnoreCase) >= 0)
                    warningLines.Add("[警告] " + line);
                CollectMessages(Reflect.Get(m, "Messages"),
                    errorLines, warningLines);
            }
        }

        // 官方取软件：deviceItem.GetService<SoftwareContainer>().Software。
        private object GetSoftware(object deviceItem)
        {
            var container = GetService(deviceItem,
                "Siemens.Engineering.SoftwareContainer");
            if (container == null) return null;
            return Reflect.Get(container, "Software");
        }

        private static bool IsType(object obj, string typeName)
        {
            if (obj == null) return false;
            var t = Reflect.FindType(typeName);
            if (t != null) return t.IsInstanceOfType(obj);
            for (var cur = obj.GetType(); cur != null; cur = cur.BaseType)
                if (cur.FullName == typeName) return true;
            return false;
        }

        // GetService<T>() 反射版：T 按全名/简单名查找，找不到返回 null
        // （该设备项没有这种服务是正常情况，如纯硬件模块）。
        private object GetService(object obj, string typeName)
        {
            if (obj == null) return null;
            var target = Reflect.FindType(typeName);
            if (target == null) return null;
            foreach (var m in obj.GetType().GetMethods())
            {
                if (m.Name != "GetService" || !m.IsGenericMethodDefinition)
                    continue;
                if (m.GetParameters().Length != 0) continue;
                try { return m.MakeGenericMethod(target).Invoke(obj, null); }
                catch (TargetInvocationException ex)
                {
                    var inner = ex.InnerException ?? ex;
                    if (Reflect.IsPortalLost(inner)) throw Reflect.Unwrap(ex);
                    return null;
                }
                catch { return null; }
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
            catch (Exception ex)
            { Log.Debug("附着失败，改启动新实例: " + ex.Message); }
            return null;
        }

        // 探活：portal 对象还在但博途已关时，访问 Projects 会抛；
        // 一旦确认丢失就清状态，后续 connect 可干净重试。
        private void EnsurePortalAlive()
        {
            try
            {
                var projects = Reflect.Get(_portal, "Projects");
                if (projects == null) throw new InvalidOperationException(
                    "portal Projects 为空，连接可能已丢失");
                // 枚举一次才真触发 IPC。
                foreach (var _ in Reflect.Items(projects)) break;
            }
            catch (Exception ex)
            {
                ClearState();
                throw new TiaException("与博途的连接已丢失: " +
                    Text.Truncate(ex.Message, 200),
                    "确认博途还开着，重新调 connect。",
                    ErrorCodes.PortalLost);
            }
        }

        private void EnsureConnected()
        {
            if (_portal == null)
                throw new TiaException("未连接博途。", "先调 connect。",
                    ErrorCodes.InvalidState);
            EnsurePortalAlive();
            if (_project == null)
                throw new TiaException("没有打开的项目。",
                    "在博途里打开项目，或 connect 带 projectPath。",
                    ErrorCodes.InvalidState);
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
