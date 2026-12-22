using SanTask.Domain.Orders;
using Xunit;

namespace SanTask.Tests;

public class OrderDemoTests
{
    [Fact(DisplayName = "Create 生成主键并登记领域事件")]
    public void Create_GeneratesIdAndRaisesEvent()
    {
        var order = OrderDemo.Create("测试订单");

        Assert.False(string.IsNullOrWhiteSpace(order.Id));
        Assert.Equal("测试订单", order.OrderName);
        Assert.NotNull(order.CrtDatetime);

        var @event = Assert.Single(order.DomainEvents);
        var created = Assert.IsType<OrderDemoCreatedEvent>(@event);
        Assert.Equal(order.Id, created.OrderId);
    }
}