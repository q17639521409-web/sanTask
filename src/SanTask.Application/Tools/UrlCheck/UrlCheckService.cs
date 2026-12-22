using CoreFrameWebAPI.Abstractions;
using SanTask.Application.Tools.Common;
using SanTask.Application.Tools.Jobs;

namespace SanTask.Application.Tools.UrlCheck;

public interface IUrlCheckService
{
    ResultModel Check(UrlCheckRequest request);
    ResultModel CheckExcel(UrlCheckExcelRequest request);
}

/// <summary>
/// URL 批量可用性检测应用服务：JSON items 或上传 Excel 两种入口，产物为结果 xlsx。
/// </summary>
public class UrlCheckService : IUrlCheckService
{
    private readonly JobManager _jobs;
    private readonly ToolWorkspace _workspace;
    private readonly IHttpClientFactory _httpClientFactory;

    public UrlCheckService(JobManager jobs, ToolWorkspace workspace, IHttpClientFactory httpClientFactory)
    {
        _jobs = jobs;
        _workspace = workspace;
        _httpClientFactory = httpClientFactory;
    }

    public ResultModel Check(UrlCheckRequest request)
    {
        var result = new ResultModel();
        try
        {
            if (request == null || request.Items == null || request.Items.Count == 0)
            {
                throw new ArgumentException("Items 不能为空");
            }

            var inputs = request.Items;
            var jobId = _jobs.Start("UrlCheck.Check", async ctx =>
            {
                var records = inputs.Select(i => new UrlCheckResultItem
                {
                    Name = i?.Name?.Trim() ?? "",
                    Url = i?.Url?.Trim() ?? ""
                }).ToList();

                var summaryFile = await RunCheck(records, request, ctx, "urlcheck_result.xlsx");
                return (object)summaryFile;
            });

            result.Data = new { jobId };
        }
        catch (Exception ex)
        {
            ToolLog.Error("UrlCheck", "Check", ex);
            result.ResultCode = "10001";
            result.ResultMsg = ex.Message;
        }

        return result;
    }

    public ResultModel CheckExcel(UrlCheckExcelRequest request)
    {
        var result = new ResultModel();
        try
        {
            if (request == null || string.IsNullOrWhiteSpace(request.FilePath))
            {
                throw new ArgumentException("上传文件不能为空");
            }

            if (!File.Exists(request.FilePath))
            {
                throw new ArgumentException("上传文件不存在或已失效");
            }

            var filePath = request.FilePath;
            var originalName = request.OriginalName;
            var jobId = _jobs.Start("UrlCheck.CheckExcel", async ctx =>
            {
                List<UrlCheckResultItem> records;
                try
                {
                    ctx.Log($"读取 Excel: {Path.GetFileName(filePath)}，工作表: {(string.IsNullOrWhiteSpace(request.SheetName) ? "(第一个)" : request.SheetName)}");
                    records = UrlChecker.ReadExcel(filePath, request.SheetName);
                }
                finally
                {
                    TryCleanupUpload(filePath);
                }

                ctx.Log($"读取到 {records.Count} 条记录，开始检测");
                var baseName = Path.GetFileNameWithoutExtension(originalName ?? "upload");
                var outputName = $"{ToolWorkspace.SanitizeName(baseName)}_result.xlsx";
                var summaryFile = await RunCheck(records, request, ctx, outputName);
                return (object)summaryFile;
            });

            result.Data = new { jobId };
        }
        catch (Exception ex)
        {
            ToolLog.Error("UrlCheck", "CheckExcel", ex);
            result.ResultCode = "10001";
            result.ResultMsg = ex.Message;
        }

        return result;
    }

    private async Task<UrlCheckSummary> RunCheck(
        List<UrlCheckResultItem> records, UrlCheckOptions options, JobContext ctx, string outputFileName)
    {
        var clientName = options.IgnoreCertificateErrors ? "UrlCheck" : "UrlCheckStrict";
        var client = _httpClientFactory.CreateClient(clientName);
        var checker = new UrlChecker(client, ctx.Log);
        await checker.CheckAsync(records, options);

        var dir = _workspace.GetJobDir("urlcheck", ctx.JobId);
        var outputPath = Path.Combine(dir, ToolWorkspace.SanitizeName(outputFileName));
        UrlChecker.WriteExcel(outputPath, records);
        var outputFile = ctx.AddFile(outputPath);

        var summary = new UrlCheckSummary
        {
            Total = records.Count,
            Ok = records.Count(x => x.Status == "OK"),
            Fail = records.Count(x => x.Status != "OK"),
            OutputFile = outputFile,
            Items = records
        };

        ctx.Log($"完成！总数 {summary.Total}，成功 {summary.Ok}，失败 {summary.Fail}");
        return summary;
    }

    private static void TryCleanupUpload(string filePath)
    {
        try
        {
            if (File.Exists(filePath))
            {
                File.Delete(filePath);
            }

            var dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
            {
                Directory.Delete(dir);
            }
        }
        catch (Exception ex)
        {
            // 清理上传临时文件失败不影响任务结果，仅记轻量日志
            ToolLog.Info("UrlCheck", "CleanupUpload", $"{filePath}: {ex.Message}");
        }
    }
}