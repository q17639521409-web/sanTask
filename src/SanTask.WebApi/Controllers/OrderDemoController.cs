using CoreFrameWebAPI.Abstractions;
using SanTask.Application.Orders;
using SanTask.Domain.Orders;
using Microsoft.AspNetCore.Mvc;

namespace SanTask.WebApi.Controllers;

/// <summary>
/// 订单接口。动词约定：POST 查 / POST 增 / PUT 改 / DELETE 删。
/// </summary>
public class OrderDemoController : BasicController
{
    private readonly IOrderDemoAppService _service;

    public OrderDemoController(IOrderDemoAppService service)
    {
        _service = service;
    }

    [HttpPost]
    public async Task<IActionResult> Get([FromBody] BasicSearchModel searchModel)
        => Ok(await _service.Get(searchModel));

    [HttpPost]
    public async Task<IActionResult> Post([FromBody] OrderDemo entity)
        => Ok(await _service.Post(entity));

    [HttpPut]
    public async Task<IActionResult> Put([FromBody] OrderDemo entity)
        => Ok(await _service.Put(entity));

    [HttpDelete]
    public async Task<IActionResult> Delete([FromBody] List<OrderDemo> list)
        => Ok(await _service.Delete(list));
}