using System.Text;
using System.Text.RegularExpressions;
using CoreFrameWebAPI.Abstractions;
using SanTask.Application.Tools.Common;

namespace SanTask.Application.Tools.LogSplit;

/// <summary>日志拆分请求（JSON 文本）</summary>
public class LogSplitRequest
{
    /// <summary>日志全文</summary>
    public string LogText { get; set; }

    /// <summary>用于命名输出文件（默认 log）</summary>
    public string FileName { get; set; }
}

/// <summary>日志拆分结果</summary>
public class LogSplitResult
{
    public int RecordCount { get; set; }
    public int Skipped { get; set; }
    public string Sql { get; set; }
    public string SqlFile { get; set; }
}

public interface ILogSplitService
{
    ResultModel SplitLines(IEnumerable<string> lines, string originalFileName);
}

/// <summary>
/// 日志拆分：从日志中提取含 Success: 的行的时间戳与用户 ID，生成 INSERT SQL
/// （移植自 Demo MyTool.Log.LogSplit，逻辑保持一致）。
/// </summary>
public class LogSplitService : ILogSplitService
{
    private readonly ToolWorkspace _workspace;

    public LogSplitService(ToolWorkspace workspace)
    {
        _workspace = workspace;
    }

    public ResultModel SplitLines(IEnumerable<string> lines, string originalFileName)
    {
        var result = new ResultModel();
        try
        {
            var sqlLines = new List<string>();
            sqlLines.Add("CREATE TABLE IF NOT EXISTS user_operation_log (");
            sqlLines.Add("    id INTEGER PRIMARY KEY AUTOINCREMENT,");
            sqlLines.Add("    time TEXT NOT NULL,");
            sqlLines.Add("    userid TEXT");
            sqlLines.Add(");");
            sqlLines.Add("");
            sqlLines.Add("INSERT INTO user_operation_log (time, userid) VALUES");

            var values = new List<string>();
            int count = 0;
            int skipped = 0;

            foreach (string line in lines)
            {
                string trimmedLine = line?.Trim() ?? string.Empty;
                if (string.IsNullOrEmpty(trimmedLine)) continue;

                if (!Regex.IsMatch(trimmedLine, @"[Ss]uccess:")) continue;

                var timeMatch = Regex.Match(trimmedLine, @"(\d{4}-\d{2}-\d{2}\s+\d{2}:\d{2}:\d{2},\d{3})");
                if (!timeMatch.Success)
                {
                    skipped++;
                    continue;
                }
                string timeStr = timeMatch.Groups[1].Value;

                string userId = "";
                var userMatch = Regex.Match(trimmedLine, @"[Ss]uccess:\s*(\d+)");
                if (userMatch.Success)
                {
                    userId = userMatch.Groups[1].Value;
                }

                values.Add($"('{timeStr}', '{userId}')");
                count++;
            }

            if (count == 0)
            {
                ToolLog.Info("LogSplit", "SplitFile", $"未提取到有效数据: 文件={originalFileName} 跳过={skipped}");
                result.ResultCode = "10001";
                result.ResultMsg = "未提取到任何有效数据";
                result.Data = new LogSplitResult { RecordCount = 0, Skipped = skipped };
                return result;
            }

            for (int i = 0; i < values.Count; i++)
            {
                if (i == values.Count - 1)
                    sqlLines.Add(values[i] + ";");
                else
                    sqlLines.Add(values[i] + ",");
            }

            var baseName = Path.GetFileNameWithoutExtension(string.IsNullOrWhiteSpace(originalFileName) ? "log" : originalFileName);
            baseName = ToolWorkspace.SanitizeName(baseName);
            var outDir = _workspace.SplitDir;
            var outPath = Path.Combine(outDir, $"{DateTime.Now:yyyyMMdd_HHmmss}_{baseName}_output.sql");
            File.WriteAllLines(outPath, sqlLines, Encoding.UTF8);
            ToolLog.Info("LogSplit", "SplitFile", $"文件={originalFileName} 记录数={count} 跳过={skipped} 输出={Path.GetFileName(outPath)}");

            result.Data = new LogSplitResult
            {
                RecordCount = count,
                Skipped = skipped,
                Sql = string.Join(Environment.NewLine, sqlLines),
                SqlFile = outPath
            };
        }
        catch (Exception ex)
        {
            ToolLog.Error("LogSplit", "SplitFile", ex);
            result.ResultCode = "10001";
            result.ResultMsg = ex.Message;
        }

        return result;
    }
}