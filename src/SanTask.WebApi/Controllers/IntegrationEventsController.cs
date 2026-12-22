using CoreFrameWebAPI.Abstractions;
using CoreFrameWebAPI.Core;
using SanTask.Domain.Orders;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;

namespace SanTask.WebApi.Controllers;

/// <summary>
/// 跨服务事件接收端。发送方可能重试，接收方必须按 EventId 幂等。
/// </summary>
[ApiController]
[Route("api/[controller]/[action]")]
[AllowAnonymous]
public class IntegrationEventsController : ControllerBase
{
    private static readonly TimeSpan DedupWindow = TimeSpan.FromHours(24);
    private const string CacheKeyPrefix = "integration-event:";

    private readonly IMemoryCache _cache;

    public IntegrationEventsController(IMemoryCache cache)
    {
        _cache = cache;
    }

    [HttpPost]
    public IActionResult Receive([FromBody] IntegrationEventEnvelope envelope)
    {
        var result = new ResultModel();

        if (envelope == null || string.IsNullOrWhiteSpace(envelope.EventId) || string.IsNullOrWhiteSpace(envelope.EventType))
        {
            result.ResultCode = "10001";
            result.ResultMsg = "事件信封不合法";
            return Ok(result);
        }

        var cacheKey = CacheKeyPrefix + envelope.EventId;
        if (_cache.TryGetValue(cacheKey, out _))
        {
            // 重复投递：按幂等语义直接返回成功
            return Ok(result);
        }

        try
        {
            switch (envelope.EventType)
            {
                case nameof(OrderDemoSyncIntegrationEvent):
                    // 示例：在这里执行本地处理。处理成功后写幂等标记，失败则让异常落到 catch
                    LogHelper.WriteLog("IntegrationEvents", envelope.EventType, $"收到来自 {envelope.Source} 的订单同步事件");
                    _cache.Set(cacheKey, true, DedupWindow);
                    return Ok(result);

                default:
                    LogHelper.WriteLog("IntegrationEvents", envelope.EventType, $"未注册的集成事件类型，忽略。Source={envelope.Source}");
                    result.ResultCode = "10001";
                    result.ResultMsg = $"未注册的事件类型：{envelope.EventType}";
                    return Ok(result);
            }
        }
        catch (Exception ex)
        {
            LogHelper.WriteErrorLog("IntegrationEvents", envelope.EventType, ex);
            result.ResultCode = "10001";
            result.ResultMsg = ex.Message;
            return Ok(result);
        }
    }
}