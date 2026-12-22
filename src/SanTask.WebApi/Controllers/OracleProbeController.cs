using Microsoft.AspNetCore.Mvc;
using SanTask.Application.Tools.Oracle;

namespace SanTask.WebApi.Controllers;

/// <summary>
/// Oracle 无主键表唯一索引探测，异步任务。
/// </summary>
public class OracleProbeController : BasicController
{
    private readonly IOracleProbeService _service;

    public OracleProbeController(IOracleProbeService service)
    {
        _service = service;
    }

    /// <summary>启动 Oracle 唯一索引探测任务</summary>
    [HttpPost]
    public IActionResult Run([FromBody] OracleProbeRequest request)
        => Ok(_service.Run(request));
}