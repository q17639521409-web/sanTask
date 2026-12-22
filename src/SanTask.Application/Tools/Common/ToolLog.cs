using System.Text.RegularExpressions;
using CoreFrameWebAPI.Core;

namespace SanTask.Application.Tools.Common;

/// <summary>
/// 工具模块日志薄封装：统一调用 CoreFrame 内置 LogHelper 落盘到 {程序目录}/log/{yyyy-MM-dd}/{name}_{yyyyMMdd}.txt。
/// 额外做三件事：进程内串行写入避免并发写同一文件冲突；吞掉日志自身 IO 异常，避免日志失败影响业务；
/// 写入错误日志前对 Password/Pwd 等口令做统一脱敏，避免连接串泄露到日志文件。
/// </summary>
public static class ToolLog
{
    private static readonly object Gate = new();
    private static readonly Regex SecretPattern = new(@"(?i)(password|pwd)\s*=\s*[^;]*", RegexOptions.Compiled);

    public static void Info(string name, string methodName, params string[] dataParas)
    {
        try
        {
            lock (Gate)
            {
                LogHelper.WriteLog(name, methodName, dataParas ?? Array.Empty<string>());
            }
        }
        catch
        {
            // 日志写盘失败不影响主流程（此处禁止再调用 ToolLog/LogHelper，避免递归）
        }
    }

    public static void Error(string name, string methodName, Exception ex)
    {
        try
        {
            var text = SecretPattern.Replace(ex?.ToString() ?? string.Empty, "$1=***");
            lock (Gate)
            {
                LogHelper.WriteErrorLog(name, methodName, new LoggedException(text));
            }
        }
        catch
        {
            // 日志写盘失败不影响主流程（此处禁止再调用 ToolLog/LogHelper，避免递归）
        }
    }

    /// <summary>承载已脱敏异常文本的轻量异常壳，ToString 直接返回脱敏后的原文。</summary>
    private sealed class LoggedException : Exception
    {
        private readonly string _text;

        public LoggedException(string text) => _text = text;

        public override string ToString() => _text;
    }
}