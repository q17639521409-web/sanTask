using Microsoft.AspNetCore.Mvc;
using SanTask.Application.Tools.Search;

namespace SanTask.WebApi.Controllers;

/// <summary>
/// 本地日志搜索（支持 zip 内搜索、正则、CSV 报告），异步任务。
/// </summary>
public class LogSearchController : BasicController
{
    private readonly ILogSearchService _service;

    public LogSearchController(ILogSearchService service)
    {
        _service = service;
    }

    /// <summary>启动搜索任务</summary>
    [HttpPost]
    public IActionResult Search([FromBody] LogSearchRequest request)
        => Ok(_service.Search(request));
}