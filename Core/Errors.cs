using System;

namespace Zdtx.Core
{
    // 带「下一步怎么办」的错误。模型看到错误能自己纠正，不用用户介入。
    public sealed class TiaException : Exception
    {
        public string NextStep { get; }
        public TiaException(string message, string nextStep = null) : base(message)
        {
            NextStep = nextStep;
        }
    }

    public static class Envelope
    {
        // 统一返回信封：ok 一行结论 + 摘要正文。失败同样结构，附下一步。
        public static string Ok(string headline, string body = null) =>
            "ok: " + headline + (string.IsNullOrEmpty(body) ? "" : "\n" + body.TrimEnd());

        public static string Fail(Exception ex)
        {
            var tia = ex as TiaException;
            string s = "error: " + ex.Message;
            if (tia != null && tia.NextStep != null) s += "\n下一步: " + tia.NextStep;
            return s;
        }
    }
}
