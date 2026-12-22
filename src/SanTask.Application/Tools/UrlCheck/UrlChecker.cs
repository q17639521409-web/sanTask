using OfficeOpenXml;

namespace SanTask.Application.Tools.UrlCheck;

/// <summary>URL 检测单条输入</summary>
public class UrlCheckItemInput
{
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
}

/// <summary>URL 检测单条结果</summary>
public class UrlCheckResultItem
{
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
    public string Status { get; set; } = "";
    public string Code { get; set; } = "";
    public string Message { get; set; } = "";
    public DateTime CheckedAt { get; set; }
}

/// <summary>URL 检测参数（JSON 与 Excel 两种入口共用）</summary>
public class UrlCheckOptions
{
    public int TimeoutSeconds { get; set; } = 15;
    public int MaxParallel { get; set; } = 10;
    public int RetryCount { get; set; } = 1;
    public int RetryDelayMs { get; set; } = 1000;
    public bool TreatRedirectAsOk { get; set; } = false;
    public bool IgnoreCertificateErrors { get; set; } = true;
}

/// <summary>URL 批量检测请求（JSON items）</summary>
public class UrlCheckRequest : UrlCheckOptions
{
    public List<UrlCheckItemInput> Items { get; set; }
}

/// <summary>URL 批量检测请求（上传 Excel，第1列 Name、第2列 URL，首行表头）</summary>
public class UrlCheckExcelRequest : UrlCheckOptions
{
    /// <summary>控制器已落盘的 xlsx 物理路径</summary>
    public string FilePath { get; set; }

    /// <summary>上传时的原始文件名（用于结果命名）</summary>
    public string OriginalName { get; set; }

    /// <summary>工作表名，留空使用第一个工作表</summary>
    public string SheetName { get; set; }
}

/// <summary>URL 检测结果汇总</summary>
public class UrlCheckSummary
{
    public int Total { get; set; }
    public int Ok { get; set; }
    public int Fail { get; set; }
    public string OutputFile { get; set; }
    public List<UrlCheckResultItem> Items { get; set; } = new();
}

/// <summary>
/// URL 批量可用性检测（移植自 Demo MyTool.UrlGet.Geturl，逻辑保持一致）。
/// 每个任务 new 一个实例，HttpClient 由外部注入。
/// </summary>
public class UrlChecker
{
    private readonly HttpClient _client;
    private readonly Action<string> _log;

    public UrlChecker(HttpClient client, Action<string> log)
    {
        _client = client;
        _log = log;
    }

    public async Task CheckAsync(List<UrlCheckResultItem> records, UrlCheckOptions options)
    {
        var semaphore = new SemaphoreSlim(Math.Max(1, options.MaxParallel));
        var tasks = records.Select(async r =>
        {
            await semaphore.WaitAsync();
            try
            {
                var (status, code, message) = await CheckUrlWithRetryAsync(r.Url, options);
                r.Status = status;
                r.Code = code;
                r.Message = message;
                r.CheckedAt = DateTime.Now;
                _log?.Invoke($"[{status}] {r.Name,-30} {r.Url}  ({code}, {message})");
            }
            finally
            {
                semaphore.Release();
            }
        });

        await Task.WhenAll(tasks);
    }

    public static List<UrlCheckResultItem> ReadExcel(string path, string sheetName)
    {
        ExcelPackage.License.SetNonCommercialPersonal("achong");
        var list = new List<UrlCheckResultItem>();
        using var package = new ExcelPackage(new FileInfo(path));
        var ws = string.IsNullOrWhiteSpace(sheetName)
            ? package.Workbook.Worksheets[0]
            : package.Workbook.Worksheets[sheetName] ?? package.Workbook.Worksheets[0];

        if (ws.Dimension == null) return list;

        int rows = ws.Dimension.End.Row;
        const int startRow = 2; // 第1行为表头

        for (int row = startRow; row <= rows; row++)
        {
            var name = ws.Cells[row, 1].Text?.Trim();
            var url = ws.Cells[row, 2].Text?.Trim();
            if (string.IsNullOrWhiteSpace(name) && string.IsNullOrWhiteSpace(url)) continue;

            list.Add(new UrlCheckResultItem { Name = name ?? "", Url = url ?? "" });
        }
        return list;
    }

    public static void WriteExcel(string path, List<UrlCheckResultItem> records)
    {
        ExcelPackage.License.SetNonCommercialPersonal("achong");
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(dir) && !Directory.Exists(dir))
            Directory.CreateDirectory(dir);

        using var package = new ExcelPackage();
        var ws = package.Workbook.Worksheets.Add("Result");

        ws.Cells[1, 1].Value = "Name";
        ws.Cells[1, 2].Value = "Service URL";
        ws.Cells[1, 3].Value = "Status";
        ws.Cells[1, 4].Value = "HttpCode";
        ws.Cells[1, 5].Value = "Message";
        ws.Cells[1, 6].Value = "CheckedAt";

        using (var rng = ws.Cells[1, 1, 1, 6]) rng.Style.Font.Bold = true;

        int r = 2;
        foreach (var rec in records)
        {
            ws.Cells[r, 1].Value = rec.Name;
            ws.Cells[r, 2].Value = rec.Url;
            ws.Cells[r, 3].Value = rec.Status;
            ws.Cells[r, 4].Value = rec.Code;
            ws.Cells[r, 5].Value = rec.Message;
            ws.Cells[r, 6].Value = rec.CheckedAt.ToString("yyyy-MM-dd HH:mm:ss");
            r++;
        }

        if (ws.Dimension != null)
            ws.Cells[1, 1, ws.Dimension.End.Row, 6].AutoFitColumns();

        package.SaveAs(new FileInfo(path));
    }

    private async Task<(string Status, string Code, string Message)> CheckUrlWithRetryAsync(string url, UrlCheckOptions options)
    {
        (string Status, string Code, string Message) result = default;
        int attempts = Math.Max(0, options.RetryCount) + 1;

        for (int i = 1; i <= attempts; i++)
        {
            result = await CheckUrlAsync(url, options);
            if (result.Status == "OK") break;

            if (result.Message == "URL 为空" || result.Message == "URL 格式无效") break;

            if (i < attempts)
                await Task.Delay(Math.Max(0, options.RetryDelayMs));
        }
        return result;
    }

    private async Task<(string Status, string Code, string Message)> CheckUrlAsync(string url, UrlCheckOptions options)
    {
        if (string.IsNullOrWhiteSpace(url))
            return ("FAIL", "-", "URL 为空");

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return ("FAIL", "-", "URL 格式无效");

        int timeoutSeconds = options.TimeoutSeconds > 0 ? options.TimeoutSeconds : 15;

        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
            using var req = new HttpRequestMessage(HttpMethod.Get, uri);
            using var resp = await _client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);

            int code = (int)resp.StatusCode;
            string msg = resp.ReasonPhrase ?? "";

            bool ok;
            if (options.TreatRedirectAsOk)
                ok = code >= 200 && code < 400;
            else
                ok = resp.IsSuccessStatusCode;

            return (ok ? "OK" : "FAIL", code.ToString(), msg);
        }
        catch (OperationCanceledException)
        {
            return ("FAIL", "-", $"超时 ({timeoutSeconds}s)");
        }
        catch (HttpRequestException ex)
        {
            return ("FAIL", "-", $"请求失败: {ex.Message}");
        }
        catch (Exception ex)
        {
            return ("FAIL", "-", $"异常: {ex.Message}");
        }
    }
}