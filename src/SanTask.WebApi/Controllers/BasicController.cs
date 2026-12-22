using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace SanTask.WebApi.Controllers;

/// <summary>
/// 控制器基类：统一路由模板与权限策略。业务控制器继承本类即可。
/// </summary>
[ApiController]
[Route("api/[controller]/[action]")]
[Authorize("Permission")]
public class BasicController : ControllerBase
{
}