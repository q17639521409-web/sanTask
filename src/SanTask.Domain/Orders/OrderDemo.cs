using CoreFrameWebAPI.Abstractions;
using SqlSugar;

namespace SanTask.Domain.Orders;

/// <summary>
/// 示例聚合根。创建逻辑走 <see cref="Create"/>，领域事件随聚合根一起登记。
/// </summary>
[SugarTable("plat.demo_order")]
public class OrderDemo : AggregateRoot<string>
{
    [SugarColumn(IsPrimaryKey = true, ColumnName = "order_id")]
    public override string Id { get; set; }

    [SugarColumn(ColumnName = "order_name")]
    public string OrderName { get; set; }

    [SugarColumn(ColumnName = "crt_datetime", IsOnlyIgnoreUpdate = true)]
    public DateTime? CrtDatetime { get; set; }

    [SugarColumn(ColumnName = "mod_datetime", IsOnlyIgnoreInsert = true)]
    public DateTime? ModDatetime { get; set; }

    /// <summary>
    /// 创建订单：生成主键、打创建时间，并登记领域事件。
    /// </summary>
    public static OrderDemo Create(string orderName)
    {
        var order = new OrderDemo
        {
            Id = Guid.NewGuid().ToString("N"),
            OrderName = orderName,
            CrtDatetime = DateTime.Now
        };

        order.AddDomainEvent(new OrderDemoCreatedEvent(order.Id, order.OrderName));
        return order;
    }
}