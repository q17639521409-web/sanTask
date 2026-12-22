using CoreFrameWebAPI.Abstractions;

namespace SanTask.Domain.Orders;

/// <summary>
/// 订单创建领域事件。只在本服务进程内处理，由工作单元提交时派发。
/// </summary>
public sealed record OrderDemoCreatedEvent(string OrderId, string OrderName) : IEvent;