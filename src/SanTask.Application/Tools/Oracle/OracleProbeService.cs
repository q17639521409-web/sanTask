using System.Text.RegularExpressions;
using CoreFrameWebAPI.Abstractions;
using SanTask.Application.Tools.Common;
using SanTask.Application.Tools.Jobs;

namespace SanTask.Application.Tools.Oracle;

/// <summary>Oracle 唯一索引探测请求</summary>
public class OracleProbeRequest
{
    /// <summary>Oracle 连接串（只从请求传入，不落配置、不写日志）</summary>
    public string ConnectionString { get; set; }

    /// <summary>待探测的表名集合</summary>
    public List<string> Tables { get; set; }

    /// <summary>schema / owner，为空则使用登录用户默认 schema</summary>
    public string Schema { get; set; } = "";

    /// <summary>候选字段关键词；不传用默认</summary>
    public List<string> Keywords { get; set; }

    public int MaxColumns { get; set; } = 3;
    public int MaxAttemptsPerTable { get; set; } = 12;
    public int ThreadCount { get; set; } = 1;
    public int SleepMsBetweenSql { get; set; } = 1000;
    public long SampleSize { get; set; } = 500000;
    public bool EnableConsoleLog { get; set; } = true;
}

/// <summary>Oracle 探测任务结果</summary>
public class OracleProbeJobResult
{
    public int TableCount { get; set; }
    public List<OracleUniqueFinder.TableResult> Tables { get; set; } = new();
    public string ResultFile { get; set; }
}

public interface IOracleProbeService
{
    ResultModel Run(OracleProbeRequest request);
}

public class OracleProbeService : IOracleProbeService
{
    private readonly JobManager _jobs;
    private readonly ToolWorkspace _workspace;

    public OracleProbeService(JobManager jobs, ToolWorkspace workspace)
    {
        _jobs = jobs;
        _workspace = workspace;
    }

    public ResultModel Run(OracleProbeRequest request)
    {
        var result = new ResultModel();
        try
        {
            if (request == null || string.IsNullOrWhiteSpace(request.ConnectionString))
            {
                throw new ArgumentException("ConnectionString 不能为空");
            }

            var tables = request.Tables?
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .Select(t => t.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (tables == null || tables.Count == 0)
            {
                throw new ArgumentException("Tables 不能为空");
            }

            var secrets = ExtractSecrets(request.ConnectionString);

            var jobId = _jobs.Start("OracleProbe.Run", async ctx =>
            {
                var dir = _workspace.GetJobDir("oracle", ctx.JobId);
                var param = new OracleUniqueFinderParam
                {
                    ConnectionString = request.ConnectionString,
                    Tables = tables,
                    Schema = request.Schema ?? "",
                    Keywords = request.Keywords != null && request.Keywords.Count > 0
                        ? request.Keywords.Where(k => !string.IsNullOrWhiteSpace(k)).ToList()
                        : new List<string> { "TIME_STAMP", "TIME", "LOT_ID", "LOTID", "MAG_ID", "MAGID" },
                    MaxColumns = request.MaxColumns > 0 ? request.MaxColumns : 3,
                    MaxAttemptsPerTable = request.MaxAttemptsPerTable > 0 ? request.MaxAttemptsPerTable : 12,
                    ThreadCount = request.ThreadCount > 0 ? request.ThreadCount : 1,
                    SleepMsBetweenSql = Math.Max(0, request.SleepMsBetweenSql),
                    EnableConsoleLog = request.EnableConsoleLog,
                    SampleSize = Math.Max(0, request.SampleSize),
                    OutputPath = Path.Combine(dir, $"unique_{DateTime.Now:yyyyMMddHHmmss}.txt")
                };

                Action<string> log = msg => ctx.Log(Scrub(msg, secrets));
                Action<string> logError = msg => ctx.LogError(Scrub(msg, secrets));

                var finder = new OracleUniqueFinder(msg =>
                {
                    if (!string.IsNullOrEmpty(msg) && msg.StartsWith("[错误]", StringComparison.Ordinal))
                    {
                        logError(msg);
                    }
                    else
                    {
                        log(msg);
                    }
                });

                List<OracleUniqueFinder.TableResult> tableResults;
                try
                {
                    tableResults = await finder.RunAsync(param);
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException(Scrub($"探测失败: {ex.Message}", secrets));
                }

                // 结果里的错误信息同样脱敏
                tableResults = tableResults
                    .Select(r => new OracleUniqueFinder.TableResult(
                        r.Table,
                        r.Result,
                        Scrub(r.History, secrets),
                        r.Error == null ? null : Scrub(r.Error, secrets)))
                    .ToList();

                string resultFile = null;
                if (!string.IsNullOrWhiteSpace(param.OutputPath) && File.Exists(param.OutputPath))
                {
                    resultFile = ctx.AddFile(param.OutputPath);
                }

                return new OracleProbeJobResult
                {
                    TableCount = tableResults.Count,
                    Tables = tableResults,
                    ResultFile = resultFile
                };
            });

            result.Data = new { jobId };
        }
        catch (Exception ex)
        {
            ToolLog.Error("OracleProbe", "Run", ex);
            result.ResultCode = "10001";
            result.ResultMsg = ex.Message;
        }

        return result;
    }

    private static List<string> ExtractSecrets(string connectionString)
    {
        var secrets = new List<string>();
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return secrets;
        }

        foreach (Match m in Regex.Matches(connectionString, @"(?i)(?:Password|Pwd)\s*=\s*([^;]+)"))
        {
            var value = m.Groups[1].Value.Trim().Trim('"');
            if (!string.IsNullOrEmpty(value))
            {
                secrets.Add(value);
            }
        }

        return secrets;
    }

    private static string Scrub(string text, List<string> secrets)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }

        var result = Regex.Replace(text, @"(?i)(Password|Pwd)\s*=\s*[^;\)\r\n]+", "$1=***");
        foreach (var secret in secrets)
        {
            if (!string.IsNullOrEmpty(secret))
            {
                result = result.Replace(secret, "***");
            }
        }

        return result;
    }
}