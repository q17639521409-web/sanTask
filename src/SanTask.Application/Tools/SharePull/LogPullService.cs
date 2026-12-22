using CoreFrameWebAPI.Abstractions;
using SanTask.Application.Tools.Common;
using SanTask.Application.Tools.Jobs;

namespace SanTask.Application.Tools.SharePull;

/// <summary>单组拉取请求：一个 Host + 一个日期</summary>
public class LogPullRequest
{
    /// <summary>日志主机名，如 csj-mp-ees21</summary>
    public string Host { get; set; }

    /// <summary>日志日期 yyyy-MM-dd</summary>
    public string Date { get; set; }

    /// <summary>日期目录下的子目录，默认 SEE</summary>
    public string SubFolder { get; set; } = "SEE";

    /// <summary>远端根目录；留空使用配置的 DefaultRemoteRoot</summary>
    public string RemoteRoot { get; set; }

    /// <summary>只拉取这些扩展名，默认 .zip .txt</summary>
    public List<string> PullExtensions { get; set; }

    public bool Recursive { get; set; } = true;
    public bool Incremental { get; set; } = true;
    public int MaxDegreeOfParallelism { get; set; } = 16;
    public bool EnableConsoleLog { get; set; } = true;
}

/// <summary>批量拉取请求：Hosts × [StartDate, EndDate]</summary>
public class LogPullBatchRequest
{
    public List<string> Hosts { get; set; }
    public DateTime StartDate { get; set; }
    public DateTime EndDate { get; set; }
    public string SubFolder { get; set; } = "SEE";
    public string RemoteRoot { get; set; }
    public List<string> PullExtensions { get; set; }
    public bool Recursive { get; set; } = true;
    public bool Incremental { get; set; } = true;
    public int MaxDegreeOfParallelism { get; set; } = 16;
    public bool EnableConsoleLog { get; set; } = true;
}

public interface ILogPullService
{
    ResultModel Pull(LogPullRequest request);
    ResultModel BatchPull(LogPullBatchRequest request);
}

/// <summary>
/// 共享日志拉取应用服务：LocalRoot 固定为工作区 share_cache，不接受客户端指定。
/// </summary>
public class LogPullService : ILogPullService
{
    private readonly JobManager _jobs;
    private readonly ToolWorkspace _workspace;

    public LogPullService(JobManager jobs, ToolWorkspace workspace)
    {
        _jobs = jobs;
        _workspace = workspace;
    }

    public ResultModel Pull(LogPullRequest request)
    {
        var result = new ResultModel();
        try
        {
            if (request == null || string.IsNullOrWhiteSpace(request.Host))
            {
                throw new ArgumentException("Host 不能为空");
            }

            if (!DateTime.TryParse(request.Date, out var date))
            {
                throw new ArgumentException("Date 格式非法，应为 yyyy-MM-dd");
            }

            if (request.MaxDegreeOfParallelism < 1)
            {
                request.MaxDegreeOfParallelism = 1;
            }

            var options = new PullOptions
            {
                RemoteRoot = ResolveRemoteRoot(request.RemoteRoot),
                Host = request.Host.Trim(),
                Date = date.ToString("yyyy-MM-dd"),
                SubFolder = string.IsNullOrWhiteSpace(request.SubFolder) ? "SEE" : request.SubFolder,
                LocalRoot = _workspace.ShareCacheDir,
                PullExtensions = NormalizeExtensions(request.PullExtensions),
                Recursive = request.Recursive,
                Incremental = request.Incremental,
                MaxDegreeOfParallelism = request.MaxDegreeOfParallelism,
                EnableConsoleLog = request.EnableConsoleLog
            };

            var jobId = _jobs.Start("LogPull.Pull", ctx =>
            {
                var puller = new SharePuller(ctx.Log, ctx.LogError);
                var pullResult = puller.Pull(options);
                return Task.FromResult<object>(pullResult);
            });

            result.Data = new { jobId };
        }
        catch (Exception ex)
        {
            ToolLog.Error("LogPull", "Pull", ex);
            result.ResultCode = "10001";
            result.ResultMsg = ex.Message;
        }

        return result;
    }

    public ResultModel BatchPull(LogPullBatchRequest request)
    {
        var result = new ResultModel();
        try
        {
            if (request == null || request.Hosts == null || request.Hosts.Count == 0)
            {
                throw new ArgumentException("Hosts（服务器名称列表）不能为空");
            }

            if (request.StartDate == default || request.EndDate == default)
            {
                throw new ArgumentException("StartDate / EndDate 不能为空");
            }

            if (request.StartDate.Date > request.EndDate.Date)
            {
                throw new ArgumentException("StartDate 不能大于 EndDate");
            }

            if (request.MaxDegreeOfParallelism < 1)
            {
                request.MaxDegreeOfParallelism = 1;
            }

            var param = new BatchPullParam
            {
                RemoteRoot = ResolveRemoteRoot(request.RemoteRoot),
                Hosts = request.Hosts.Where(h => !string.IsNullOrWhiteSpace(h)).Select(h => h.Trim()).ToList(),
                StartDate = request.StartDate.Date,
                EndDate = request.EndDate.Date,
                SubFolder = string.IsNullOrWhiteSpace(request.SubFolder) ? "SEE" : request.SubFolder,
                LocalRoot = _workspace.ShareCacheDir,
                PullExtensions = NormalizeExtensions(request.PullExtensions),
                Recursive = request.Recursive,
                Incremental = request.Incremental,
                MaxDegreeOfParallelism = request.MaxDegreeOfParallelism,
                EnableConsoleLog = request.EnableConsoleLog
            };

            if (param.Hosts.Count == 0)
            {
                throw new ArgumentException("Hosts（服务器名称列表）不能为空");
            }

            var jobId = _jobs.Start("LogPull.BatchPull", ctx =>
            {
                var puller = new SharePuller(ctx.Log, ctx.LogError);
                var batchResult = puller.BatchPull(param);
                return Task.FromResult<object>(batchResult);
            });

            result.Data = new { jobId };
        }
        catch (Exception ex)
        {
            ToolLog.Error("LogPull", "BatchPull", ex);
            result.ResultCode = "10001";
            result.ResultMsg = ex.Message;
        }

        return result;
    }

    private string ResolveRemoteRoot(string remoteRoot)
    {
        return string.IsNullOrWhiteSpace(remoteRoot) ? _workspace.Options.DefaultRemoteRoot : remoteRoot.Trim();
    }

    private static List<string> NormalizeExtensions(List<string> extensions)
    {
        if (extensions == null || extensions.Count == 0)
        {
            return new List<string> { ".zip", ".txt" };
        }

        return extensions
            .Where(e => !string.IsNullOrWhiteSpace(e))
            .Select(e => e.Trim().ToLowerInvariant())
            .Select(e => e.StartsWith('.') ? e : "." + e)
            .Distinct()
            .ToList();
    }
}