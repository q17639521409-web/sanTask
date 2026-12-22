using CoreFrameWebAPI.Abstractions;
using Microsoft.AspNetCore.Mvc;
using SanTask.Application.Tools.Jobs;

namespace SanTask.WebApi.Controllers;

/// <summary>
/// 任务查询与产物下载（异步任务的统一出口）。
/// </summary>
public class JobsController : BasicController
{
    private readonly JobManager _jobs;

    public JobsController(JobManager jobs)
    {
        _jobs = jobs;
    }

    /// <summary>查询任务状态（含最近 50 条进度日志、结果统计、产物文件列表）</summary>
    [HttpGet]
    public IActionResult Status([FromQuery] string id)
    {
        var snapshot = _jobs.Get(id);
        if (snapshot == null)
        {
            return Ok(new ResultModel { ResultCode = "10001", ResultMsg = $"任务不存在: {id}" });
        }

        return Ok(new ResultModel { Data = snapshot });
    }

    /// <summary>最近任务列表（不含进度与结果明细）</summary>
    [HttpGet]
    public IActionResult List()
    {
        return Ok(new ResultModel { Data = _jobs.List() });
    }

    /// <summary>下载任务登记的产物文件（只认该任务登记过的文件名）</summary>
    [HttpGet]
    public IActionResult Download([FromQuery] string jobId, [FromQuery] string name)
    {
        var path = _jobs.GetFilePath(jobId, name);
        if (string.IsNullOrWhiteSpace(path) || !System.IO.File.Exists(path))
        {
            return NotFound(new ResultModel { ResultCode = "10001", ResultMsg = "文件不存在或不属于该任务" });
        }

        return PhysicalFile(path, "application/octet-stream", Path.GetFileName(path));
    }
}