using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Zdtx.Core;

namespace Zdtx.Tia
{
    // 反射小工具：统一拆 TargetInvocationException，把西门子笼统报错翻译成可读信息，
    // 并按参数个数+类型匹配重载，避免 AmbiguousMatch。
    // 枚举/类型找不到一律 fail-closed 抛错：传 null 进 Openness 只会换来
    // 更难懂的异常或静默走错重载，宁可在这里报清哪个签名对不上。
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

        public static bool HasProperty(object obj, string prop) =>
            obj != null && obj.GetType().GetProperty(prop) != null;

        public static bool HasMethod(object obj, string method)
        {
            if (obj == null) return false;
            foreach (var m in obj.GetType().GetMethods())
                if (m.Name == method) return true;
            return false;
        }

        public static object Call(object obj, string method, params object[] args)
        {
            if (obj == null)
                throw new TiaException("Openness 对象为空，无法调用 " + method + "。",
                    "先 connect 并确认项目/设备存在。", ErrorCodes.InvalidState);
            MethodInfo best = null;
            int bestScore = -1;
            foreach (var m in obj.GetType().GetMethods())
            {
                if (m.Name != method || m.IsGenericMethodDefinition) continue;
                var ps = m.GetParameters();
                if (ps.Length != args.Length) continue;
                int score = 0;
                bool ok = true;
                for (int i = 0; i < ps.Length; i++)
                {
                    if (args[i] == null) { score += 1; continue; }
                    if (ps[i].ParameterType == args[i].GetType()) score += 4;
                    else if (ps[i].ParameterType.IsInstanceOfType(args[i])) score += 2;
                    else { ok = false; break; }
                }
                if (ok && score > bestScore) { best = m; bestScore = score; }
            }
            if (best == null)
                throw new TiaException(
                    "Openness 方法不存在: " + obj.GetType().FullName + "." + method +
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

        public static List<object> ItemList(object collection)
        {
            var list = new List<object>();
            foreach (var item in Items(collection)) list.Add(item);
            return list;
        }

        // 按全名找类型；全名找不到再按简单名扫 Siemens.Engineering* 程序集
        // （V21 模块化拆分后命名空间易记错，简单名兜底但同名多义时报错）。
        public static Type FindType(string typeName)
        {
            Type simpleMatch = null;
            foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
            {
                var t = a.GetType(typeName);
                if (t != null) return t;
            }
            string simple = typeName.Substring(typeName.LastIndexOf('.') + 1);
            foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (!a.GetName().Name.StartsWith("Siemens.Engineering")) continue;
                Type[] types;
                try { types = a.GetTypes(); }
                catch (ReflectionTypeLoadException ex)
                { types = Array.FindAll(ex.Types, t => t != null); }
                foreach (var t in types)
                {
                    if (t.Name != simple) continue;
                    if (simpleMatch != null && simpleMatch != t)
                        throw new TiaException(
                            "类型名 " + simple + " 在多个 Openness 程序集里同名: " +
                            simpleMatch.FullName + " / " + t.FullName,
                            "把这条报错发给维护者，写死正确全名。",
                            ErrorCodes.NotSupported);
                    simpleMatch = t;
                }
            }
            return simpleMatch;
        }

        // 枚举值 fail-closed：类型或值找不到直接抛错，绝不返回 null 降级。
        public static object EnumValue(Assembly asm, string typeName, string value)
        {
            var t = asm?.GetType(typeName) ?? FindType(typeName);
            if (t == null || !t.IsEnum)
                throw new TiaException(
                    "Openness 枚举不存在: " + typeName,
                    "确认博途是 V21；把这条报错发给维护者对照 V21 API 签名。",
                    ErrorCodes.NotSupported);
            try { return Enum.Parse(t, value); }
            catch
            {
                throw new TiaException(
                    "Openness 枚举 " + typeName + " 没有值 " + value +
                    "（合法值: " + string.Join(", ", Enum.GetNames(t)) + "）。",
                    "把这条报错发给维护者对照 V21 API 签名。",
                    ErrorCodes.NotSupported);
            }
        }

        public static bool IsPortalLost(Exception ex)
        {
            string s = (ex.GetType().FullName + " " + ex.Message).ToLowerInvariant();
            return s.Contains("disposed") || s.Contains("process has exited") ||
                   s.Contains("connection closed") || s.Contains("not connected") ||
                   s.Contains("remoting") || s.Contains("portal_lost") ||
                   s.Contains("no longer available");
        }

        public static Exception Unwrap(TargetInvocationException ex)
        {
            var inner = ex.InnerException ?? ex;
            string msg = Text.Truncate(inner.Message, 400);
            // 常见错误翻译：给模型下一步，不只给西门子原文。
            if (IsPortalLost(inner))
                return new TiaException("与博途的连接已丢失: " + msg,
                    "确认博途还开着，重新调 connect。",
                    ErrorCodes.PortalLost);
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
