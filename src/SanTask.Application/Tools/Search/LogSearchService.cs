using CoreFrameWebAPI.Abstractions;
using SanTask.Application.Tools.Common;
using SanTask.Application.Tools.Jobs;
using SanTask.Application.Tools.SharePull;

namespace SanTask.Application.Tools.Search;

/// <summary>日志搜索请求</summary>
public class LogSearchRequest
{
    /// <summary>要扫描的路径（目录或具体文件；绝对路径，或相对工作区 Root 的路径）</summary>
    public List<string> SearchPaths { get; set; }

    /// <summary>可选：直接复用某个拉取任务（单组/批量）的全部本地镜像目录</summary>
    public string PullJobId { get; set; }

    /// <summary>搜索文本（普通文本或正则）</summary>
    public string SearchText { get; set; }

    public bool IgnoreCase { get; set; } = true;
    public bool UseRegex { get; set; } = false;
    public bool ScanZipFiles { get; set; } = true;
    public bool IncludeNoExtension { get; set; } = true;
    public bool IncludeNumericExtensions { get; set; } = true;
    public bool ScanAllUnknownAsText { get; set; } = true;

    /// <summary>文本文件扩展名白名单；不传用默认（.txt .xml .log .config .json .csv）</summary>
    public List<string> FileExtensions { get; set; }

    /// <summary>压缩包扩展名；不传默认 .zip</summary>
    public List<string> ZipExtensions { get; set; }

    /// <summary>是否记录详细进度日志（默认 true，便于在任务进度里看到）</summary>
    public bool EnableConsoleLog { get; set; } = true;
}

/// <summary>搜索任务结果汇总（匹配明细在 CSV 文件里）</summary>
public class LogSearchJobResult
{
    public int TotalMatchCount { get; set; }
    public int TotalFileScanned { get; set; }
    public int TotalZipScanned { get; set; }
    public double ElapsedSeconds { get; set; }
    public List<FolderStat> FolderStats { get; set; } = new();
    public List<string> SearchPaths { get; set; } = new();
    public string CsvFile { get; set; }
}

public interface ILogSearchService
{
    ResultModel Search(LogSearchRequest request);

    /// <summary>在已启动的任务上下文内执行搜索并导出 CSV（供流水线复用）</summary>
    LogSearchJobResult RunInJob(LogSearchRequest request, List<string> paths, JobContext ctx);
}

public class LogSearchService : ILogSearchService
{
    private readonly JobManager _jobs;
    private readonly ToolWorkspace _workspace;

    public LogSearchService(JobManager jobs, ToolWorkspace workspace)
    {
        _jobs = jobs;
        _workspace = workspace;
    }

    public ResultModel Search(LogSearchRequest request)
    {
        var result = new ResultModel();
        try
        {
            if (request == null || string.IsNullOrWhiteSpace(request.SearchText))
            {
                throw new ArgumentException("SearchText 不能为空");
            }

            var paths = ResolvePaths(request);
            if (paths.Count == 0)
            {
                throw new ArgumentException("至少需要提供一个存在的搜索路径（SearchPaths 或 PullJobId）");
            }

            var jobId = _jobs.Start("LogSearch.Search", ctx =>
            {
                var jobResult = RunInJob(request, paths, ctx);
                return Task.FromResult<object>(jobResult);
            });

            result.Data = new { jobId };
        }
        catch (Exception ex)
        {
            ToolLog.Error("LogSearch", "Search", ex);
            result.ResultCode = "10001";
            result.ResultMsg = ex.Message;
        }

        return result;
    }

    public LogSearchJobResult RunInJob(LogSearchRequest request, List<string> paths, JobContext ctx)
    {
        var options = BuildOptions(request, paths);
        var searcher = new SearchCode(ctx.Log, ctx.LogError);
        var searchResult = searcher.Search(options);

        var reportDir = _workspace.GetJobDir("reports", ctx.JobId);
        var csvName = BuildReportName(paths);
        var csvPath = Path.Combine(reportDir, csvName);
        var actualCsvPath = searcher.ExportReportToFile(searchResult, options, csvPath);
        if (string.IsNullOrWhiteSpace(actualCsvPath) || !File.Exists(actualCsvPath))
        {
            throw new InvalidOperationException("CSV 报告导出失败");
        }

        var csvFile = ctx.AddFile(actualCsvPath);

        return new LogSearchJobResult
        {
            TotalMatchCount = searchResult.TotalMatchCount,
            TotalFileScanned = searchResult.TotalFileScanned,
            TotalZipScanned = searchResult.TotalZipScanned,
            ElapsedSeconds = Math.Round(searchResult.ElapsedTime.TotalSeconds, 2),
            FolderStats = searchResult.FolderStats,
            SearchPaths = paths,
            CsvFile = csvFile
        };
    }

    private List<string> ResolvePaths(LogSearchRequest request)
    {
        var paths = new List<string>();
        if (request.SearchPaths != null)
        {
            paths.AddRange(request.SearchPaths
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Select(p => _workspace.ResolveReadPath(p.Trim())));
        }

        if (!string.IsNullOrWhiteSpace(request.PullJobId))
        {
            var snap = _jobs.Get(request.PullJobId.Trim());
            if (snap == null)
            {
                throw new ArgumentException($"拉取任务不存在: {request.PullJobId}");
            }

            if (!string.Equals(snap.Status, "Succeeded", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException($"拉取任务未成功完成（状态 {snap.Status}），无法用于搜索: {request.PullJobId}");
            }

            var pullPaths = ExtractPullLocalFolders(snap.Result);
            if (pullPaths.Count == 0)
            {
                throw new ArgumentException($"拉取任务没有可用的本地目录: {request.PullJobId}");
            }

            paths.AddRange(pullPaths);
        }

        return paths.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static List<string> ExtractPullLocalFolders(object pullResult)
    {
        var list = new List<string>();
        switch (pullResult)
        {
            case PullResult single when !string.IsNullOrWhiteSpace(single.LocalFolder):
                list.Add(single.LocalFolder);
                break;
            case BatchPullResult batch when batch.Pulls != null:
                list.AddRange(batch.Pulls
                    .Where(p => !string.IsNullOrWhiteSpace(p.LocalFolder))
                    .Select(p => p.LocalFolder));
                break;
        }
        return list;
    }

    public static SearchOptions BuildOptions(LogSearchRequest request, List<string> paths)
    {
        return new SearchOptions
        {
            SearchPaths = paths,
            SearchText = request.SearchText,
            IgnoreCase = request.IgnoreCase,
            UseRegex = request.UseRegex,
            ScanZipFiles = request.ScanZipFiles,
            IncludeNoExtension = request.IncludeNoExtension,
            IncludeNumericExtensions = request.IncludeNumericExtensions,
            ScanAllUnknownAsText = request.ScanAllUnknownAsText,
            EnableConsoleLog = request.EnableConsoleLog,
            FileExtensions = NormalizeExtensions(request.FileExtensions,
                new List<string> { ".txt", ".xml", ".log", ".config", ".json", ".csv" }),
            ZipExtensions = NormalizeExtensions(request.ZipExtensions, new List<string> { ".zip" })
        };
    }

    private static List<string> NormalizeExtensions(List<string> extensions, List<string> defaults)
    {
        if (extensions == null || extensions.Count == 0)
        {
            return defaults;
        }

        return extensions
            .Where(e => !string.IsNullOrWhiteSpace(e))
            .Select(e => e.Trim().ToLowerInvariant())
            .Select(e => e.StartsWith('.') ? e : "." + e)
            .Distinct()
            .ToList();
    }

    /// <summary>CSV 命名规则沿用 Demo Program.cs：首目录末 3 段 + 等 N 组</summary>
    public static string BuildReportName(List<string> searchPaths)
    {
        var segments = searchPaths[0].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        string lastName = string.Join("_", segments.TakeLast(3)).Replace("-", "_");
        string reportName = searchPaths.Count > 1 ? $"{lastName}_等{searchPaths.Count}组" : lastName;
        return ToolWorkspace.SanitizeName($"res_report_{reportName}") + ".csv";
    }
}