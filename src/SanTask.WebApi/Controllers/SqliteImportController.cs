using System.Text;
using CoreFrameWebAPI.Abstractions;
using Microsoft.AspNetCore.Mvc;
using SanTask.Application.Tools.Sqlite;

namespace SanTask.WebApi.Controllers;

/// <summary>
/// SQLite 导入：执行 SQL（文本/脚本文件）、参数化批量插入、标量查询，同步执行。
/// dbFile 只能是工作区 sqlite/ 目录下的相对文件名。
/// </summary>
public class SqliteImportController : BasicController
{
    private readonly ISqliteImportService _service;

    public SqliteImportController(ISqliteImportService service)
    {
        _service = service;
    }

    /// <summary>执行一段 SQL 文本（可多条，自动拆分、单事务）</summary>
    [HttpPost]
    public IActionResult ExecuteSql([FromBody] SqliteExecuteSqlRequest request)
        => Ok(_service.ExecuteSql(request?.DbFile, request?.Sql));

    /// <summary>上传 .sql 脚本文件执行（multipart：file + dbFile）</summary>
    [HttpPost]
    public async Task<IActionResult> ExecuteSqlFile([FromForm] IFormFile file, [FromForm] string dbFile)
    {
        if (file == null || file.Length == 0)
        {
            return Ok(new ResultModel { ResultCode = "10001", ResultMsg = "请上传 .sql 文件（表单字段名 file）" });
        }

        string sql;
        using (var reader = new StreamReader(file.OpenReadStream(), Encoding.UTF8))
        {
            sql = await reader.ReadToEndAsync();
        }

        return Ok(_service.ExecuteSql(dbFile, sql));
    }

    /// <summary>参数化批量插入（自动按 rowsPerStatement 分块）</summary>
    [HttpPost]
    public IActionResult Insert([FromBody] SqliteInsertRequest request)
        => Ok(_service.Insert(request));

    /// <summary>执行单条标量查询（如 SELECT COUNT(*)）</summary>
    [HttpPost]
    public IActionResult Scalar([FromBody] SqliteScalarRequest request)
        => Ok(_service.Scalar(request?.DbFile, request?.Sql));
}