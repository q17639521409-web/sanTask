using System.Diagnostics;
using System.Text;
using CoreFrameWebAPI.Abstractions;
using SanTask.Application.Tools.Common;
using SanTask.Application.Tools.Jobs;
using SanTask.Application.Tools.Search;
using SanTask.Application.Tools.SharePull;

namespace SanTask.Application.Tools.Pipeline;

/// <summary>一键流水线请求：拉取 → 搜索 → CSV → Python 分析报告</summary>
public class LogPipelineRequest
{
    /// <summary>拉取参数（Hosts × 日期范围）</summary>
    public LogPullBatchRequest Pull { get; set; }

    /// <summary>搜索参数（SearchPaths / PullJobId 被忽略，统一使用拉取结果目录）</summary>
    public LogSearchRequest Search { get; set; }

    /// <summary>是否调用 Python 生成分析报告（默认 true；未配置脚本时自动跳过）</summary>
    public bool Analyze { get; set; } = true;
}

/// <summary>流水线任务结果</summary>
public class LogPipelineJobResult
{
    public BatchPullResult Pull { get; set; }
    public LogSearchJobResult Search { get; set; }
    public string CsvFile { get; set; }
    public string AnalysisFile { get; set; }
    public bool AnalysisSkipped { get; set; }
    public string AnalysisError { get; set; }
    public int? AnalysisExitCode { get; set; }
    public string AnalysisOutput { get; set; }
}

public interface ILogPipelineService
{
    ResultModel Run(LogPipelineRequest request);
}

/// <summary>
/// 一键流水线应用服务：沿用 Demo Program.cs 的流程（BatchPull → SearchCode → CSV → _gen_report.py）。
/// </summary>
public class LogPipelineService : ILogPipelineService
{
    private readonly JobManager _jobs;
    private readonly ToolWorkspace _workspace;
    private readonly ILogSearchService _searchService;

    public LogPipelineService(JobManager jobs, ToolWorkspace workspace, ILogSearchService searchService)
    {
        _jobs = jobs;
        _workspace = workspace;
        _searchService = searchService;
    }

    public ResultModel Run(LogPipelineRequest request)
    {
        var result = new ResultModel();
        try
        {
            if (request == null || request.Pull == null)
            {
                throw new ArgumentException("Pull 拉取参数不能为空");
            }

            if (request.Search == null || string.IsNullOrWhiteSpace(request.Search.SearchText))
            {
                throw new ArgumentException("Search.SearchText 搜索文本不能为空");
            }

            var pull = request.Pull;
            if (pull.Hosts == null || pull.Hosts.Count == 0)
            {
                throw new ArgumentException("Pull.Hosts（服务器名称列表）不能为空");
            }

            if (pull.StartDate == default || pull.EndDate == default)
            {
                throw new ArgumentException("Pull.StartDate / Pull.EndDate 不能为空");
            }

            if (pull.StartDate.Date > pull.EndDate.Date)
            {
                throw new ArgumentException("Pull.StartDate 不能大于 Pull.EndDate");
            }

            var hosts = pull.Hosts.Where(h => !string.IsNullOrWhiteSpace(h)).Select(h => h.Trim()).ToList();
            if (hosts.Count == 0)
            {
                throw new ArgumentException("Pull.Hosts（服务器名称列表）不能为空");
            }

            if (pull.MaxDegreeOfParallelism < 1) pull.MaxDegreeOfParallelism = 1;

            var param = new BatchPullParam
            {
                RemoteRoot = string.IsNullOrWhiteSpace(pull.RemoteRoot) ? _workspace.Options.DefaultRemoteRoot : pull.RemoteRoot.Trim(),
                Hosts = hosts,
                StartDate = pull.StartDate.Date,
                EndDate = pull.EndDate.Date,
                SubFolder = string.IsNullOrWhiteSpace(pull.SubFolder) ? "SEE" : pull.SubFolder,
                LocalRoot = _workspace.ShareCacheDir,
                PullExtensions = NormalizeExtensions(pull.PullExtensions),
                Recursive = pull.Recursive,
                Incremental = pull.Incremental,
                MaxDegreeOfParallelism = pull.MaxDegreeOfParallelism,
                EnableConsoleLog = pull.EnableConsoleLog
            };

            var searchRequest = request.Search;
            var analyze = request.Analyze;

            var jobId = _jobs.Start("LogPipeline.Run", async ctx =>
            {
                return await Task.Run(() => RunPipeline(param, searchRequest, analyze, ctx));
            });

            result.Data = new { jobId };
        }
        catch (Exception ex)
        {
            ToolLog.Error("LogPipeline", "Run", ex);
            result.ResultCode = "10001";
            result.ResultMsg = ex.Message;
        }

        return result;
    }

    private LogPipelineJobResult RunPipeline(BatchPullParam pullParam, LogSearchRequest searchRequest, bool analyze, JobContext ctx)
    {
        // 1) 批量拉取
        var puller = new SharePuller(ctx.Log, ctx.LogError);
        var batchResult = puller.BatchPull(pullParam);

        var searchPaths = batchResult.Pulls
            .Select(p => p.LocalFolder)
            .Where(p => !string.IsNullOrWhiteSpace(p) && Directory.Exists(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (searchPaths.Count == 0)
        {
            throw new InvalidOperationException("没有成功拉取到任何目录，无法继续搜索");
        }

        // 2) 搜索 + CSV
        ctx.Log($"[流水线] 拉取阶段完成，开始搜索 {searchPaths.Count} 个本地目录");
        var searchResult = _searchService.RunInJob(searchRequest, searchPaths, ctx);
        ctx.Log($"[流水线] 搜索完成，匹配总数={searchResult.TotalMatchCount}");

        var pipelineResult = new LogPipelineJobResult
        {
            Pull = batchResult,
            Search = searchResult,
            CsvFile = searchResult.CsvFile
        };

        // 3) Python 分析报告
        if (!analyze)
        {
            pipelineResult.AnalysisSkipped = true;
            ctx.Log("[流水线] Analyze=false，跳过分析报告步骤");
            return pipelineResult;
        }

        RunAnalysis(pipelineResult, ctx);
        return pipelineResult;
    }

    private void RunAnalysis(LogPipelineJobResult pipelineResult, JobContext ctx)
    {
        var python = _workspace.Options.Python ?? new PythonOptions();
        var script = python.AnalyzeScript?.Trim();
        if (string.IsNullOrWhiteSpace(script))
        {
            pipelineResult.AnalysisSkipped = true;
            ctx.Log("[流水线] 未配置 Python:AnalyzeScript，跳过分析报告步骤");
            return;
        }

        if (!File.Exists(script))
        {
            pipelineResult.AnalysisError = $"分析脚本不存在: {script}";
            ctx.LogError(pipelineResult.AnalysisError);
            return;
        }

        var reportDir = _workspace.GetJobDir("reports", ctx.JobId);
        var csvPath = Path.Combine(reportDir, pipelineResult.CsvFile);
        if (!File.Exists(csvPath))
        {
            pipelineResult.AnalysisError = $"CSV 文件不存在: {csvPath}";
            ctx.LogError(pipelineResult.AnalysisError);
            return;
        }

        // 脚本默认把报告写到 CSV 同目录的 markdownRes 下，但不会自动创建目录，这里先建好
        var mdDir = Path.Combine(reportDir, "markdownRes");
        Directory.CreateDirectory(mdDir);
        var expectedMdPath = Path.Combine(mdDir, Path.GetFileNameWithoutExtension(csvPath) + "_分析报告.md");

        var executable = string.IsNullOrWhiteSpace(python.Executable) ? "python" : python.Executable.Trim();
        var timeoutSeconds = python.TimeoutSeconds > 0 ? python.TimeoutSeconds : 120;

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = executable,
                WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(script)) ?? reportDir,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            psi.ArgumentList.Add(script);
            psi.ArgumentList.Add(csvPath);

            ctx.Log($"[流水线] 调用 Python: {executable} \"{script}\" \"{csvPath}\"");

            using var process = new Process { StartInfo = psi };
            if (!process.Start())
            {
                pipelineResult.AnalysisError = "Python 进程启动失败";
                ctx.LogError(pipelineResult.AnalysisError);
                return;
            }

            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
            bool timedOut = false;
            try
            {
                process.WaitForExitAsync(cts.Token).GetAwaiter().GetResult();
            }
            catch (OperationCanceledException)
            {
                timedOut = true;
                try { process.Kill(entireProcessTree: true); }
                catch (Exception killEx) { ctx.Log($"[流水线] 终止 Python 进程失败: {killEx.Message}"); }
            }

            var stdout = SafeResult(stdoutTask);
            var stderr = SafeResult(stderrTask);
            var output = string.Join(Environment.NewLine,
                new[] { stdout, stderr }.Where(s => !string.IsNullOrWhiteSpace(s))).Trim();
            pipelineResult.AnalysisOutput = output.Length > 4000 ? output[..4000] : output;

            if (timedOut)
            {
                pipelineResult.AnalysisError = $"Python 执行超时（{timeoutSeconds}s）";
                ctx.LogError(pipelineResult.AnalysisError);
                return;
            }

            pipelineResult.AnalysisExitCode = process.ExitCode;

            if (process.ExitCode != 0)
            {
                var err = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
                pipelineResult.AnalysisError = $"Python 退出码 {process.ExitCode}: {Truncate(err, 1000)}";
                ctx.LogError(pipelineResult.AnalysisError);
                return;
            }

            if (!File.Exists(expectedMdPath))
            {
                pipelineResult.AnalysisError = $"脚本执行成功但未找到分析报告: {expectedMdPath}";
                ctx.LogError(pipelineResult.AnalysisError);
                return;
            }

            pipelineResult.AnalysisFile = ctx.AddFile(expectedMdPath);
            ctx.Log($"[流水线] 分析报告已生成: {expectedMdPath}");
        }
        catch (Exception ex)
        {
            pipelineResult.AnalysisError = $"调用 Python 失败: {ex.Message}";
            ctx.LogError(pipelineResult.AnalysisError);
        }
    }

    private static string SafeResult(Task<string> task)
    {
        try
        {
            return task.GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            ToolLog.Info("LogPipeline", "ReadProcessOutput", ex.Message);
            return string.Empty;
        }
    }

    private static string Truncate(string value, int max)
    {
        if (string.IsNullOrEmpty(value) || value.Length <= max)
        {
            return value;
        }

        return value[..max];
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