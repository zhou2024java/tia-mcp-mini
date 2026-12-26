using System;
using System.Collections.Generic;

namespace Zdtx.Core
{
    // 错误分类（学 BetterTIA PortalErrorCode / Czarnak 类别）：
    // 模型靠 code 判断下一步，不靠猜西门子原文。
    public static class ErrorCodes
    {
        public const string NotFound = "not_found";
        public const string InvalidParams = "invalid_params";
        public const string InvalidState = "invalid_state";
        public const string ExportFailed = "export_failed";
        public const string ImportFailed = "import_failed";
        public const string CompileFailed = "compile_failed";
        public const string NotSupported = "not_supported";
        public const string WriteDisabled = "write_disabled";
        public const string StateChanged = "state_changed";
        public const string AccessDenied = "access_denied";
        public const string PortalLost = "portal_lost";
        public const string Timeout = "timeout";
        public const string Cancelled = "cancelled";
    }

    // 带「下一步怎么办」的错误。模型看到错误能自己纠正，不用用户介入。
    public sealed class TiaException : Exception
    {
        public string NextStep { get; }
        public string Code { get; }
        public TiaException(string message, string nextStep = null,
            string code = ErrorCodes.InvalidState) : base(message)
        {
            NextStep = nextStep;
            Code = code;
        }
    }

    // 省上下文的截断工具：清单封顶、单条截断，截了必须明示省略了多少。
    public static class Text
    {
        public const int MaxListItems = 30;

        public static string Truncate(string s, int max)
        {
            if (string.IsNullOrEmpty(s) || s.Length <= max) return s ?? "";
            return s.Substring(0, max) + "…（截断，原长 " + s.Length + " 字符）";
        }

        // 清单最多列 cap 条，其余报数不列。
        public static string JoinCapped(IList<string> items, string sep = ", ",
            int cap = MaxListItems)
        {
            if (items == null || items.Count == 0) return "";
            int show = Math.Min(items.Count, cap);
            var parts = new List<string>();
            for (int i = 0; i < show; i++) parts.Add(items[i]);
            string s = string.Join(sep, parts);
            if (items.Count > show)
                s += sep + "…其余 " + (items.Count - show) + " 项省略";
            return s;
        }
    }

    public static class Envelope
    {
        // 统一返回信封：ok 一行结论 + 摘要正文。失败同样结构，附 code 与下一步。
        // 错误消息截断：西门子原文可能极长，不能整段塞进上下文。
        public static string Ok(string headline, string body = null) =>
            "ok: " + Text.Truncate(headline, 300) +
            (string.IsNullOrEmpty(body) ? "" : "\n" + body.TrimEnd());

        public static string Fail(Exception ex)
        {
            var tia = ex as TiaException;
            string s = "error[" + (tia != null ? tia.Code : "internal") + "]: " +
                       Text.Truncate(ex.Message, 600);
            if (tia != null && tia.NextStep != null)
                s += "\n下一步: " + Text.Truncate(tia.NextStep, 300);
            return s;
        }

        // 有正文的失败结论（如 doctor 有 [x] 项）：headline 非 ok，正文保留逐项清单。
        public static string FailText(string headline, string body, string code) =>
            "error[" + code + "]: " + Text.Truncate(headline, 300) +
            (string.IsNullOrEmpty(body) ? "" : "\n" + body.TrimEnd());
    }
}
