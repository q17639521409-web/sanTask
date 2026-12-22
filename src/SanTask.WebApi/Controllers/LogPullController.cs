using Microsoft.AspNetCore.Mvc;
using SanTask.Application.Tools.SharePull;

namespace SanTask.WebApi.Controllers;

/// <summary>
/// SMB 共享日志拉取：单组 Pull / 批量 BatchPull，均为异步任务。
/// </summary>
public class LogPullController : BasicController
{
    private readonly ILogPullService _service;

    public LogPullController(ILogPullService service)
    {
        _service = service;
    }

    /// <summary>单组拉取（一个 Host + 一个日期）</summary>
    [HttpPost]
    public IActionResult Pull([FromBody] LogPullRequest request)
        => Ok(_service.Pull(request));

    /// <summary>批量拉取（Hosts × 日期范围）</summary>
    [HttpPost]
    public IActionResult BatchPull([FromBody] LogPullBatchRequest request)
        => Ok(_service.BatchPull(request));
}