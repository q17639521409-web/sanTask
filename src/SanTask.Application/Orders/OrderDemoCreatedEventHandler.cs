using CoreFrameWebAPI.Abstractions;
using SanTask.Domain.Orders;
using Microsoft.Extensions.Logging;

namespace SanTask.Application.Orders;

/// <summary>
/// 订单创建领域事件处理器（进程内）。由 AutofacModuleRegister 自动注册，无需手工登记。
/// 该处理器与业务处于同一事务：此处写库失败会导致整笔业务回滚。
/// </summary>
public class OrderDemoCreatedEventHandler : IEventHandler<OrderDemoCreatedEvent>
{
    private readonly ILogger<OrderDemoCreatedEventHandler> _logger;

    public OrderDemoCreatedEventHandler(ILogger<OrderDemoCreatedEventHandler> logger)
    {
        _logger = logger;
    }

    public int Order => 0;

    public Task HandleAsync(OrderDemoCreatedEvent @event, CancellationToken ct = default)
    {
        _logger.LogInformation("订单已创建：{OrderId} {OrderName}", @event.OrderId, @event.OrderName);
        return Task.CompletedTask;
    }
}