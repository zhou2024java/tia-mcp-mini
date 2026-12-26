using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Zdtx.Core;

namespace Zdtx.Tia
{
    // 反射小工具：统一拆 TargetInvocationException，把西门子笼统报错翻译成可读信息，
    // 并按参数个数+类型匹配重载，避免 AmbiguousMatch。
    public static class Reflect
    {
        public static object Get(object obj, string prop)
        {
            if (obj == null) return null;
            var p = obj.GetType().GetProperty(prop);
            if (p == null) return null;
            try { return p.GetValue(obj); }
            catch (TargetInvocationException ex) { throw Unwrap(ex); }
        }

        public static string GetString(object obj, string prop) =>
            Get(obj, prop)?.ToString();

        public static object Call(object obj, string method, params object[] args)
        {
            MethodInfo best = null;
            foreach (var m in obj.GetType().GetMethods())
            {
                if (m.Name != method) continue;
                var ps = m.GetParameters();
                if (ps.Length != args.Length) continue;
                bool ok = true;
                for (int i = 0; i < ps.Length; i++)
                {
                    if (args[i] == null) continue;
                    if (!ps[i].ParameterType.IsInstanceOfType(args[i]) &&
                        !ps[i].ParameterType.IsEnum) { ok = false; break; }
                }
                if (ok) { best = m; break; }
            }
            if (best == null)
                throw new TiaException(
                    "Openness 方法不存在: " + obj.GetType().Name + "." + method +
                    "（参数 " + args.Length + " 个）。",
                    "确认博途是 V21 且装了 Openness 选项；把这条报错发给维护者对照 V21 API。",
                    ErrorCodes.NotSupported);
            try { return best.Invoke(obj, args); }
            catch (TargetInvocationException ex) { throw Unwrap(ex); }
        }

        public static IEnumerable<object> Items(object collection)
        {
            if (collection is IEnumerable e)
                foreach (var item in e) yield return item;
        }

        // 按类型名找枚举值，找不到返回 null 让调用方降级。
        public static object EnumValue(Assembly asm, string typeName, string value)
        {
            // V21 模块化：枚举可能不在 Base 里（如 Step7/WinCC 程序集），
            // 先查传入程序集，再扫所有已加载的 Siemens.Engineering*。
            var t = asm?.GetType(typeName);
            if (t == null)
                foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (!a.GetName().Name.StartsWith("Siemens.Engineering"))
                        continue;
                    t = a.GetType(typeName);
                    if (t != null) break;
                }
            if (t == null || !t.IsEnum) return null;
            try { return Enum.Parse(t, value); } catch { return null; }
        }

        public static Exception Unwrap(TargetInvocationException ex)
        {
            var inner = ex.InnerException ?? ex;
            string msg = inner.Message;
            // 常见错误翻译：给模型下一步，不只给西门子原文。
            if (msg.IndexOf("EngineeringSecurity", StringComparison.OrdinalIgnoreCase) >= 0 ||
                inner.GetType().Name.IndexOf("Security", StringComparison.OrdinalIgnoreCase) >= 0)
                return new TiaException("Openness 授权被拒: " + msg,
                    "确认 Windows 用户在本地组 Siemens TIA Openness 且已注销重登录；博途弹窗点允许。",
                    ErrorCodes.AccessDenied);
            if (msg.IndexOf("already exists", StringComparison.OrdinalIgnoreCase) >= 0)
                return new TiaException("目标已存在: " + msg, "导出前先删旧文件，或换空目录。",
                    ErrorCodes.StateChanged);
            if (inner.GetType().Name.IndexOf("License", StringComparison.OrdinalIgnoreCase) >= 0)
                return new TiaException("许可证缺失: " + msg,
                    "把缺的产品名告诉用户（如 STEP 7 Safety），装好许可证再重试。",
                    ErrorCodes.AccessDenied);
            if (inner.GetType().Name.IndexOf("MissingProducts", StringComparison.OrdinalIgnoreCase) >= 0)
                return new TiaException("项目用了本机没装的产品包: " + msg,
                    "安装缺的选件包，或换项目。", ErrorCodes.NotSupported);
            return new TiaException(inner.GetType().Name + ": " + msg);
        }
    }
}
