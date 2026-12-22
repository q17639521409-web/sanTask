using System.Text;
using CoreFrameWebAPI.Abstractions;
using Microsoft.AspNetCore.Mvc;
using SanTask.Application.Tools.LogSplit;

namespace SanTask.WebApi.Controllers;

/// <summary>
/// 日志拆分：提取 Success 记录生成 SQL，同步返回。
/// </summary>
public class LogSplitController : BasicController
{
    private readonly ILogSplitService _service;

    public LogSplitController(ILogSplitService service)
    {
        _service = service;
    }

    /// <summary>按 JSON 日志文本拆分</summary>
    [HttpPost]
    public IActionResult Split([FromBody] LogSplitRequest request)
    {
        if (request == null || string.IsNullOrEmpty(request.LogText))
        {
            return Ok(new ResultModel { ResultCode = "10001", ResultMsg = "LogText 不能为空" });
        }

        var normalized = request.LogText.Replace("\r\n", "\n").Replace('\r', '\n');
        var lines = normalized.Split('\n');
        return Ok(_service.SplitLines(lines, request.FileName));
    }

    /// <summary>上传日志文件拆分（multipart 字段名 file）</summary>
    [HttpPost]
    public async Task<IActionResult> SplitFile([FromForm] IFormFile file)
    {
        if (file == null || file.Length == 0)
        {
            return Ok(new ResultModel { ResultCode = "10001", ResultMsg = "请上传日志文件（表单字段名 file）" });
        }

        var lines = new List<string>();
        using (var reader = new StreamReader(file.OpenReadStream(), Encoding.UTF8))
        {
            string line;
            while ((line = await reader.ReadLineAsync()) != null)
            {
                lines.Add(line);
            }
        }

        return Ok(_service.SplitLines(lines, file.FileName));
    }
}