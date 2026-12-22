using Microsoft.AspNetCore.Mvc;
using SanTask.Application.Tools.Pipeline;

namespace SanTask.WebApi.Controllers;

/// <summary>
/// 一键流水线：共享日志拉取 → 本地搜索 → CSV → Python 分析报告，异步任务。
/// </summary>
public class LogPipelineController : BasicController
{
    private readonly ILogPipelineService _service;

    public LogPipelineController(ILogPipelineService service)
    {
        _service = service;
    }

    /// <summary>启动流水线任务</summary>
    [HttpPost]
    public IActionResult Run([FromBody] LogPipelineRequest request)
        => Ok(_service.Run(request));
}