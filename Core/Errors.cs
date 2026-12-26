using System;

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

    public static class Envelope
    {
        // 统一返回信封：ok 一行结论 + 摘要正文。失败同样结构，附 code 与下一步。
        public static string Ok(string headline, string body = null) =>
            "ok: " + headline + (string.IsNullOrEmpty(body) ? "" : "\n" + body.TrimEnd());

        public static string Fail(Exception ex)
        {
            var tia = ex as TiaException;
            string s = "error[" + (tia != null ? tia.Code : "internal") + "]: " + ex.Message;
            if (tia != null && tia.NextStep != null) s += "\n下一步: " + tia.NextStep;
            return s;
        }
    }
}
