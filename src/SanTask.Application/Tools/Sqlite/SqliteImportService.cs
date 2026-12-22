using System.Text.Json;
using CoreFrameWebAPI.Abstractions;
using SanTask.Application.Tools.Common;

namespace SanTask.Application.Tools.Sqlite;

/// <summary>执行 SQL 文本请求（可包含多条语句）</summary>
public class SqliteExecuteSqlRequest
{
    /// <summary>数据库文件名（相对 sqlite/ 目录，如 demo.db；不存在会自动创建）</summary>
    public string DbFile { get; set; }

    /// <summary>SQL 文本（可多条，自动拆分、单事务执行）</summary>
    public string Sql { get; set; }
}

/// <summary>参数化批量插入请求</summary>
public class SqliteInsertRequest
{
    public string DbFile { get; set; }
    public string Table { get; set; }
    public List<string> Columns { get; set; }
    public List<List<JsonElement>> Rows { get; set; }
    public int RowsPerStatement { get; set; } = 500;
}

/// <summary>标量查询请求</summary>
public class SqliteScalarRequest
{
    public string DbFile { get; set; }
    public string Sql { get; set; }
}

public interface ISqliteImportService
{
    ResultModel ExecuteSql(string dbFile, string sql);
    ResultModel Insert(SqliteInsertRequest request);
    ResultModel Scalar(string dbFile, string sql);
}

/// <summary>
/// SQLite 导入应用服务：数据库文件只能落在工作区 sqlite/ 目录内。
/// </summary>
public class SqliteImportService : ISqliteImportService
{
    private readonly ToolWorkspace _workspace;

    public SqliteImportService(ToolWorkspace workspace)
    {
        _workspace = workspace;
    }

    public ResultModel ExecuteSql(string dbFile, string sql)
    {
        var result = new ResultModel();
        try
        {
            if (string.IsNullOrWhiteSpace(sql))
            {
                throw new ArgumentException("Sql 不能为空");
            }

            var dbPath = _workspace.ResolveSqliteFile(dbFile);
            using var db = new SqliteOperator(dbPath);
            int affected = db.ExecuteSql(sql);
            ToolLog.Info("SqliteImport", "ExecuteSql", $"dbFile={dbFile} affected={affected} sql={Truncate(sql, 500)}");
            result.Data = new { affected, dbFile };
        }
        catch (Exception ex)
        {
            ToolLog.Error("SqliteImport", "ExecuteSql", ex);
            result.ResultCode = "10001";
            result.ResultMsg = ex.Message;
        }

        return result;
    }

    public ResultModel Insert(SqliteInsertRequest request)
    {
        var result = new ResultModel();
        try
        {
            if (request == null) throw new ArgumentException("请求不能为空");
            if (string.IsNullOrWhiteSpace(request.Table)) throw new ArgumentException("Table 不能为空");
            if (request.Columns == null || request.Columns.Count == 0) throw new ArgumentException("Columns 不能为空");
            if (request.Rows == null) throw new ArgumentException("Rows 不能为空");

            var columns = request.Columns.Select(c => c?.Trim()).ToArray();
            if (columns.Any(string.IsNullOrWhiteSpace)) throw new ArgumentException("Columns 不能包含空列名");

            var rows = new List<object[]>();
            foreach (var row in request.Rows)
            {
                if (row == null) continue;
                rows.Add(row.Select(ConvertJsonValue).ToArray());
            }

            var dbPath = _workspace.ResolveSqliteFile(request.DbFile);
            using var db = new SqliteOperator(dbPath);
            int affected = db.Insert(request.Table.Trim(), columns, rows, request.RowsPerStatement);
            ToolLog.Info("SqliteImport", "Insert", $"dbFile={request.DbFile} table={request.Table.Trim()} rows={rows.Count} affected={affected}");
            result.Data = new { affected, dbFile = request.DbFile };
        }
        catch (Exception ex)
        {
            ToolLog.Error("SqliteImport", "Insert", ex);
            result.ResultCode = "10001";
            result.ResultMsg = ex.Message;
        }

        return result;
    }

    public ResultModel Scalar(string dbFile, string sql)
    {
        var result = new ResultModel();
        try
        {
            if (string.IsNullOrWhiteSpace(sql))
            {
                throw new ArgumentException("Sql 不能为空");
            }

            var dbPath = _workspace.ResolveSqliteFile(dbFile);
            using var db = new SqliteOperator(dbPath);
            var value = db.ExecuteScalar(sql);
            if (value == null || value == DBNull.Value)
            {
                value = null;
            }

            ToolLog.Info("SqliteImport", "Scalar", $"dbFile={dbFile} value={value} sql={Truncate(sql, 500)}");
            result.Data = new { value };
        }
        catch (Exception ex)
        {
            ToolLog.Error("SqliteImport", "Scalar", ex);
            result.ResultCode = "10001";
            result.ResultMsg = ex.Message;
        }

        return result;
    }

    private static string Truncate(string value, int max)
    {
        if (string.IsNullOrEmpty(value) || value.Length <= max)
        {
            return value ?? string.Empty;
        }

        return value[..max] + "...";
    }

    private static object ConvertJsonValue(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
                return null;
            case JsonValueKind.String:
                return element.GetString();
            case JsonValueKind.Number:
                if (element.TryGetInt64(out var l)) return l;
                if (element.TryGetDecimal(out var d)) return d;
                return element.GetDouble();
            case JsonValueKind.True:
                return true;
            case JsonValueKind.False:
                return false;
            default:
                return element.GetRawText();
        }
    }
}