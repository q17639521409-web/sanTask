using Microsoft.AspNetCore.Mvc;
using SanTask.Application.Tools.Text;

namespace SanTask.WebApi.Controllers;

/// <summary>
/// 文本小工具（HTML 实体解码 + 去标签）。
/// </summary>
public class TextToolController : BasicController
{
    private readonly ITextToolService _service;

    public TextToolController(ITextToolService service)
    {
        _service = service;
    }

    /// <summary>循环解码 HTML 实体至稳定，并按需去除标签</summary>
    [HttpPost]
    public IActionResult HtmlDecode([FromBody] TextDecodeRequest request)
        => Ok(_service.HtmlDecode(request));
}