using CoreFrameWebAPI.Abstractions;
using SanTask.Application.Tools.Common;
using SanTask.Domain.Orders;

namespace SanTask.Application.Orders;

/// <summary>
/// 订单应用服务。Service 必须有接口，Autofac 按 AsImplementedInterfaces 注册。
/// </summary>
public interface IOrderDemoAppService
{
    Task<ResultModel> Get(BasicSearchModel searchModel);

    Task<ResultModel> Post(OrderDemo entity);

    Task<ResultModel> Put(OrderDemo entity);

    Task<ResultModel> Delete(List<OrderDemo> list);
}

/// <summary>
/// 订单应用服务实现。返回码约定：成功 "100000"、失败 "10001"。
/// </summary>
public class OrderDemoAppService : IOrderDemoAppService
{
    private readonly IDbContext<OrderDemo> _dal;
    private readonly IUnitOfWork _unitOfWork;

    public OrderDemoAppService(IDbContext<OrderDemo> dal, IUnitOfWork unitOfWork)
    {
        _dal = dal;
        _unitOfWork = unitOfWork;
    }

    public async Task<ResultModel> Get(BasicSearchModel searchModel)
    {
        var result = new ResultModel();
        try
        {
            var pageIndex = searchModel?.PageIndex > 0 ? searchModel.PageIndex : 1;
            var pageSize = searchModel?.PageSize > 0 ? searchModel.PageSize : 100;

            var list = await _dal.QueryPage(x => x.Id != null, pageIndex, pageSize);
            result.Data = new ReturnPageModel<OrderDemo>
            {
                List = list,
                Count = list.Count,
                PageIndex = pageIndex,
                PageSize = pageSize
            };
        }
        catch (Exception ex)
        {
            ToolLog.Error("OrderDemo", "Get", ex);
            result.ResultCode = "10001";
            result.ResultMsg = ex.Message;
        }

        return result;
    }

    /// <summary>
    /// 新增：事务内落库 → 登记聚合根事件 → 提交时派发事件。
    /// 事件处理器与业务共用同一 SqlSugarClient，任一处理器失败即整体回滚。
    /// </summary>
    public async Task<ResultModel> Post(OrderDemo entity)
    {
        var result = new ResultModel();
        var order = OrderDemo.Create(entity?.OrderName);

        _unitOfWork.BeginTran();
        try
        {
            if (!await _dal.Insert(order))
            {
                throw new InvalidOperationException("订单插入失败");
            }

            _unitOfWork.Stage(order);
            await _unitOfWork.CommitTranAsync();
            result.Data = order;
        }
        catch (Exception ex)
        {
            // CommitTranAsync 内部已回滚；插入阶段异常时才需要这里兜底
            TryRollback();
            ToolLog.Error("OrderDemo", "Post", ex);
            result.ResultCode = "10001";
            result.ResultMsg = ex.Message;
        }

        return result;
    }

    public async Task<ResultModel> Put(OrderDemo entity)
    {
        var result = new ResultModel();
        try
        {
            entity.ModDatetime = DateTime.Now;
            if (!await _dal.Update(entity))
            {
                result.ResultCode = "10001";
                result.ResultMsg = "更新失败";
            }
        }
        catch (Exception ex)
        {
            ToolLog.Error("OrderDemo", "Put", ex);
            result.ResultCode = "10001";
            result.ResultMsg = ex.Message;
        }

        return result;
    }

    public async Task<ResultModel> Delete(List<OrderDemo> list)
    {
        var result = new ResultModel();
        try
        {
            if (!await _dal.Delete(list))
            {
                result.ResultCode = "10001";
                result.ResultMsg = "删除失败";
            }
        }
        catch (Exception ex)
        {
            ToolLog.Error("OrderDemo", "Delete", ex);
            result.ResultCode = "10001";
            result.ResultMsg = ex.Message;
        }

        return result;
    }

    private void TryRollback()
    {
        try
        {
            _unitOfWork.RollbackTran();
        }
        catch (Exception ex)
        {
            // 事务可能已随 CommitTranAsync 回滚，忽略重复回滚异常，仅记轻量日志
            ToolLog.Info("OrderDemo", "TryRollback", ex.Message);
        }
    }
}