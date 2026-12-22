using CoreFrameWebAPI.Abstractions;
using Microsoft.AspNetCore.Mvc;
using SanTask.Application.Tools.Forward;

namespace SanTask.WebApi.Controllers;

/// <summary>
/// HTTP 转发（语义与 Demo HttpClientDemo 一致）：
/// URL 非法 400、目标请求失败 502、超时 504。
/// </summary>
public class ForwardController : BasicController
{
    private readonly IForwardService _service;

    public ForwardController(IForwardService service)
    {
        _service = service;
    }

    /// <summary>向指定 URL 发送 HTTP 请求（GET/POST/PUT/DELETE...）</summary>
    [HttpPost]
    public async Task<IActionResult> Send([FromBody] ForwardRequest request)
    {
        var outcome = await _service.SendAsync(request);
        return ToActionResult(outcome);
    }

    /// <summary>快捷方式：GET 请求指定 URL</summary>
    [HttpGet]
    public async Task<IActionResult> Get([FromQuery] string url)
    {
        var outcome = await _service.SendAsync(new ForwardRequest { Url = url, Method = "GET" });
        return ToActionResult(outcome);
    }

    private IActionResult ToActionResult(ForwardOutcome outcome)
    {
        switch (outcome.Kind)
        {
            case ForwardOutcomeKind.Ok:
                return Ok(new ResultModel { Data = outcome.Response });
            case ForwardOutcomeKind.InvalidUrl:
                return BadRequest(new ResultModel { ResultCode = "10001", ResultMsg = outcome.Message });
            case ForwardOutcomeKind.Timeout:
                return StatusCode(504, new ResultModel { ResultCode = "10001", ResultMsg = outcome.Message });
            default:
                return StatusCode(502, new ResultModel { ResultCode = "10001", ResultMsg = outcome.Message });
        }
    }
}