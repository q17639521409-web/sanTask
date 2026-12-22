using System.Net;
using System.Text.RegularExpressions;
using CoreFrameWebAPI.Abstractions;
using SanTask.Application.Tools.Common;

namespace SanTask.Application.Tools.Text;

public class TextDecodeRequest
{
    /// <summary>待解码文本（可能包含多层嵌套 HTML 实体）</summary>
    public string Text { get; set; }

    /// <summary>解码完成后是否去除 HTML/XML 标签（默认 true）</summary>
    public bool StripTags { get; set; } = true;
}

public class TextDecodeResult
{
    public string Decoded { get; set; }
}

public interface ITextToolService
{
    ResultModel HtmlDecode(TextDecodeRequest request);
}

/// <summary>
/// 文本工具（移植自 Demo MyDemoApp）：循环解码 HTML 实体直到稳定，再按需去除标签。
/// </summary>
public class TextToolService : ITextToolService
{
    public ResultModel HtmlDecode(TextDecodeRequest request)
    {
        var result = new ResultModel();
        try
        {
            var value = request?.Text ?? string.Empty;
            string decoded = value;
            while (true)
            {
                string next = WebUtility.HtmlDecode(decoded);
                if (string.Equals(next, decoded, StringComparison.Ordinal))
                {
                    break;
                }
                decoded = next;
            }

            if (request == null || request.StripTags)
            {
                decoded = Regex.Replace(decoded, "</?[A-Za-z][^<>]*>", "");
            }

            result.Data = new TextDecodeResult { Decoded = decoded };
        }
        catch (Exception ex)
        {
            ToolLog.Error("TextTool", "HtmlDecode", ex);
            result.ResultCode = "10001";
            result.ResultMsg = ex.Message;
        }

        return result;
    }
}