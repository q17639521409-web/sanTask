using Microsoft.AspNetCore.Mvc;
using SanTask.Application.Tools;
using SanTask.Application.Tools.UrlCheck;

namespace SanTask.WebApi.Controllers;

/// <summary>URL 批量检测 POST 表单（CheckExcel 上传）</summary>
public class UrlCheckExcelForm
{
    public IFormFile File { get; set; }
    public string SheetName { get; set; }
    public int? TimeoutSeconds { get; set; }
    public int? MaxParallel { get; set; }
    public int? RetryCount { get; set; }
    public int? RetryDelayMs { get; set; }
    public bool? TreatRedirectAsOk { get; set; }
    public bool? IgnoreCertificateErrors { get; set; }
}

/// <summary>
/// URL 批量可用性检测：JSON items 或上传 Excel，结果生成 xlsx，异步任务。
/// </summary>
public class UrlCheckController : BasicController
{
    private readonly IUrlCheckService _service;
    private readonly ToolWorkspace _workspace;

    public UrlCheckController(IUrlCheckService service, ToolWorkspace workspace)
    {
        _service = service;
        _workspace = workspace;
    }

    /// <summary>按 JSON items 检测</summary>
    [HttpPost]
    public IActionResult Check([FromBody] UrlCheckRequest request)
        => Ok(_service.Check(request));

    /// <summary>上传 Excel 检测（第1列 Name、第2列 URL，首行表头）</summary>
    [HttpPost]
    public async Task<IActionResult> CheckExcel([FromForm] UrlCheckExcelForm form)
    {
        if (form?.File == null || form.File.Length == 0)
        {
            return Ok(new CoreFrameWebAPI.Abstractions.ResultModel { ResultCode = "10001", ResultMsg = "请上传 xlsx 文件（表单字段名 file）" });
        }

        // 先落盘到 uploads/{guid}/，再由服务在任务内读取并清理
        var token = Guid.NewGuid().ToString("N");
        var uploadDir = Path.Combine(_workspace.UploadsDir, token);
        Directory.CreateDirectory(uploadDir);
        var safeName = ToolWorkspace.SanitizeName(Path.GetFileName(form.File.FileName));
        var filePath = Path.Combine(uploadDir, safeName);
        await using (var fs = System.IO.File.Create(filePath))
        {
            await form.File.CopyToAsync(fs);
        }

        var defaults = new UrlCheckOptions();
        var request = new UrlCheckExcelRequest
        {
            FilePath = filePath,
            OriginalName = safeName,
            SheetName = form.SheetName,
            TimeoutSeconds = form.TimeoutSeconds ?? defaults.TimeoutSeconds,
            MaxParallel = form.MaxParallel ?? defaults.MaxParallel,
            RetryCount = form.RetryCount ?? defaults.RetryCount,
            RetryDelayMs = form.RetryDelayMs ?? defaults.RetryDelayMs,
            TreatRedirectAsOk = form.TreatRedirectAsOk ?? defaults.TreatRedirectAsOk,
            IgnoreCertificateErrors = form.IgnoreCertificateErrors ?? defaults.IgnoreCertificateErrors
        };

        return Ok(_service.CheckExcel(request));
    }
}