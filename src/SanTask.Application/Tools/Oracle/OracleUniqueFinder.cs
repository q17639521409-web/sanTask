using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Oracle.ManagedDataAccess.Client;

namespace SanTask.Application.Tools.Oracle;

/// <summary>Oracle 唯一索引探测参数（移植自 Demo MyTool.DBOperator.OracleUniqueFinderParam）</summary>
public class OracleUniqueFinderParam
{
    /// <summary>Oracle 连接串（生产环境建议使用只读账号）</summary>
    public string ConnectionString { get; set; } = "";

    /// <summary>待探测的表名集合（不含 schema 前缀，schema 统一由 Schema 属性指定）</summary>
    public List<string> Tables { get; set; } = new();

    /// <summary>schema / owner，为空则使用登录用户的默认 schema</summary>
    public string Schema { get; set; } = "";

    /// <summary>候选字段关键词，按优先级排列，忽略大小写、包含匹配</summary>
    public List<string> Keywords { get; set; } = new() { "TIME_STAMP", "TIME", "LOT_ID", "LOTID", "MAG_ID", "MAGID" };

    /// <summary>组合字段数上限，默认 3</summary>
    public int MaxColumns { get; set; } = 3;

    /// <summary>每张表最多执行的验证 SQL 次数</summary>
    public int MaxAttemptsPerTable { get; set; } = 12;

    /// <summary>并发线程数（生产环境建议 1~2）</summary>
    public int ThreadCount { get; set; } = 2;

    /// <summary>每执行一条 SQL 前的睡眠毫秒数</summary>
    public int SleepMsBetweenSql { get; set; } = 1000;

    /// <summary>是否输出控制台日志（API 任务默认 true）</summary>
    public bool EnableConsoleLog { get; set; } = false;

    /// <summary>抽样预筛行数；0 = 关闭抽样，直接全表</summary>
    public long SampleSize { get; set; } = 500000;

    /// <summary>结果文档输出路径；为空则只打印日志不落盘</summary>
    public string OutputPath { get; set; } = "";
}

/// <summary>
/// Oracle 无主键/唯一索引表的"唯一字段组合"自动探测工具
/// （移植自 Demo MyTool.DBOperator.OracleUniqueFinder，逻辑保持一致，Console 输出改为回调）。
/// </summary>
public class OracleUniqueFinder
{
    /// <summary>单行结果：表名 → 结果 → 历史</summary>
    public record TableResult(string Table, string Result, string History, string Error = null);

    private OracleUniqueFinderParam _p = null!;
    private readonly Action<string> _log;

    public OracleUniqueFinder(Action<string> log)
    {
        _log = log;
    }

    public async Task<List<TableResult>> RunAsync(OracleUniqueFinderParam p)
    {
        if (p.Tables.Count == 0) throw new ArgumentException("Tables 不能为空");
        if (p.Keywords.Count == 0) throw new ArgumentException("Keywords 不能为空");
        if (p.ThreadCount < 1) p.ThreadCount = 1;
        _p = p;

        var results = new List<TableResult>();
        var lockObj = new object();
        using var sem = new SemaphoreSlim(p.ThreadCount);

        var tasks = p.Tables.Select(async table =>
        {
            await sem.WaitAsync();
            try
            {
                TableResult r;
                try
                {
                    Log($"开始探测表: {table}", true);
                    r = await ProbeTable(p, table);
                }
                catch (Exception ex)   // 单表异常不中断整批（连接失败/权限不足等）
                {
                    r = new TableResult(table, "null", "-", $"探测异常: {ex.Message}");
                }
                lock (lockObj) results.Add(r);
                Log($"[{r.Result}] {table}  尝试: {r.History}{(r.Error == null ? "" : $"  错误: {r.Error}")}", true);
            }
            finally
            {
                sem.Release();
            }
        });
        await Task.WhenAll(tasks);

        // 按传入的表顺序输出
        results = p.Tables.Select(t => results.First(r => r.Table == t)).ToList();

        // 输出文档：表名 → 唯一索引 → 历史记录（TAB 分割）
        if (!string.IsNullOrWhiteSpace(p.OutputPath))
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(p.OutputPath));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var sb = new StringBuilder();
            sb.AppendLine("# 表名\t唯一索引(#0 或 null 或 #字段,字段)\t匹配尝试历史");
            foreach (var r in results)
                sb.AppendLine($"{r.Table}\t{r.Result}\t{r.History}");
            File.WriteAllText(p.OutputPath, sb.ToString(), new UTF8Encoding(false));
            Log($"结果已写入: {p.OutputPath}", true);
        }
        return results;
    }

    #region 统一 SQL 执行入口（所有对库查询先睡眠限流再执行，避免生产库压力过大）

    private void Log(string msg, bool isOutput = false)
    {
        if (!_p.EnableConsoleLog && !isOutput)
            return;
        _log?.Invoke(msg);
    }

    private void LogSqlTiming(string sql, long sleepMs, long execMs)
    {
        var preview = sql.Length > 60 ? sql[..60] + "..." : sql;
        Log($"[SQL] sleep={sleepMs,4}ms  exec={execMs,5}ms  {preview.Replace('\n', ' ')}");
    }

    private async Task<object> QueryScalarAsync(OracleConnection conn, string sql, params (string Name, object Value)[] binds)
    {
        var sw = Stopwatch.StartNew();
        await Task.Delay(_p.SleepMsBetweenSql);
        var sleepMs = sw.ElapsedMilliseconds;

        await using var cmd = new OracleCommand(sql, conn) { BindByName = true };
        foreach (var (name, value) in binds)
            cmd.Parameters.Add(name, value);
        sw.Restart();
        var result = await cmd.ExecuteScalarAsync();
        LogSqlTiming(sql, sleepMs, sw.ElapsedMilliseconds);
        return result;
    }

    private async Task<List<string[]>> QueryRowsAsync(OracleConnection conn, string sql, params (string Name, object Value)[] binds)
    {
        var sw = Stopwatch.StartNew();
        await Task.Delay(_p.SleepMsBetweenSql);
        var sleepMs = sw.ElapsedMilliseconds;

        var rows = new List<string[]>();
        await using var cmd = new OracleCommand(sql, conn) { BindByName = true };
        foreach (var (name, value) in binds)
            cmd.Parameters.Add(name, value);
        sw.Restart();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var vals = new string[reader.FieldCount];
            for (int i = 0; i < reader.FieldCount; i++)
                vals[i] = reader.GetValue(i)?.ToString() ?? "";
            rows.Add(vals);
        }
        LogSqlTiming(sql, sleepMs, sw.ElapsedMilliseconds);
        return rows;
    }

    #endregion

    private async Task<TableResult> ProbeTable(OracleUniqueFinderParam p, string table)
    {
        await using var conn = new OracleConnection(p.ConnectionString);
        await conn.OpenAsync();

        var (columns, owner) = await GetColumnsAsync(conn, p.Schema, table);
        if (columns.Count == 0)
            return new TableResult(table, "null", "-", "表不存在或无字段");

        long rowCount = await GetRowCountAsync(conn, owner, table);
        if (rowCount == 0)
            return new TableResult(table, "#0", "表数据为 0 行");

        bool useSample = p.SampleSize > 0 && rowCount > p.SampleSize;

        var candidates = columns
            .Select(c =>
            {
                int kw = p.Keywords.FindIndex(k => c.Name.Contains(k, StringComparison.OrdinalIgnoreCase));
                return (c.Name, kw, NotNull: c.Nullable == "N");
            })
            .Where(x => x.kw >= 0)
            .OrderBy(x => x.kw)
            .ThenByDescending(x => x.NotNull)
            .Select(x => x.Name)
            .ToList();

        if (candidates.Count == 0)
            return new TableResult(table, "null", "-", "无关键词匹配字段");
        StringBuilder comboStrLog = new();
        var combos = new List<string[]>();
        for (int size = 1; size <= Math.Min(p.MaxColumns, candidates.Count); size++)
        {
            if (size == 1)
                combos.AddRange(candidates.Select(c => new[] { c }));
            else
                combos.AddRange(candidates.Skip(size - 1)
                    .Select(c => candidates.Take(size - 1).Append(c).ToArray()));
            if (combos.Count >= p.MaxAttemptsPerTable) break;
        }
        combos = combos.Take(p.MaxAttemptsPerTable).ToList();

        var parts = new List<string>();
        foreach (var combo in combos)
            parts.Add(string.Join(",", combo));
        comboStrLog.Append(string.Join("#", parts));
        Log($"共生成 {parts.Count} 个组合：{comboStrLog}", true);

        var history = new List<string>();
        foreach (var combo in combos)
        {
            var comboStr = string.Join(",", combo);

            if (useSample)
            {
                bool? sampleDup = await HasDuplicateAsync(conn, owner, table, combo, p.SampleSize);
                if (sampleDup == true)
                {
                    history.Add(comboStr + "(抽样有重复)");
                    continue;
                }
                if (sampleDup == null)
                    Log($"[抽样降级] {table} {comboStr}: 抽样 SQL 失败，改为直接全表验证");
            }

            history.Add(comboStr);
            bool? hasDup = await HasDuplicateAsync(conn, owner, table, combo, 0);
            if (hasDup == null)
                return new TableResult(table, "#null", string.Join(" -> ", history), "验证 SQL 执行失败");
            if (hasDup == false)
                return new TableResult(table, "#" + comboStr, string.Join(" -> ", history));
        }
        return new TableResult(table, "null", string.Join(" -> ", history));
    }

    private async Task<(List<(string Name, string Nullable)> Columns, string Owner)> GetColumnsAsync(
        OracleConnection conn, string schema, string table)
    {
        string owner = schema;
        if (string.IsNullOrWhiteSpace(owner))
            owner = (await QueryScalarAsync(conn, "SELECT USER FROM DUAL"))?.ToString() ?? "";

        var cols = (await QueryRowsAsync(conn, """
            SELECT COLUMN_NAME, NULLABLE
              FROM ALL_TAB_COLUMNS
             WHERE OWNER = :p_owner AND TABLE_NAME = :p_table
             ORDER BY COLUMN_ID
            """, ("p_owner", owner.ToUpperInvariant()), ("p_table", table.ToUpperInvariant())))
            .Select(r => (Name: r[0], Nullable: r[1]))
            .ToList();

        if (cols.Count == 0)
        {
            var rowsAny = await QueryRowsAsync(conn, """
                SELECT OWNER, COLUMN_NAME, NULLABLE
                  FROM ALL_TAB_COLUMNS
                 WHERE TABLE_NAME = :p_table
                 ORDER BY OWNER, COLUMN_ID
                """, ("p_table", table.ToUpperInvariant()));
            if (rowsAny.Count > 0)
            {
                owner = rowsAny[0][0];
                cols = rowsAny.Select(r => (Name: r[1], Nullable: r[2])).ToList();
            }
        }
        return (cols, owner);
    }

    private async Task<long> GetRowCountAsync(OracleConnection conn, string schema, string table)
    {
        string target = string.IsNullOrWhiteSpace(schema) ? Quote(table) : $"{Quote(schema)}.{Quote(table)}";
        var obj = await QueryScalarAsync(conn, $"SELECT COUNT(1) FROM {target}");
        return obj == null || obj == DBNull.Value ? 0 : Convert.ToInt64(obj);
    }

    private async Task<bool?> HasDuplicateAsync(
        OracleConnection conn, string schema, string table, string[] combo, long sampleRows)
    {
        string target = string.IsNullOrWhiteSpace(schema) ? Quote(table) : $"{Quote(schema)}.{Quote(table)}";
        string cols = string.Join(", ", combo.Select(Quote));
        string rownumFilter = sampleRows > 0 ? $" WHERE ROWNUM <= {sampleRows}" : "";
        string sql = $"SELECT COUNT(1) FROM {target}{rownumFilter} GROUP BY {cols} " +
                     "HAVING COUNT(*) > 1 FETCH FIRST 1 ROWS ONLY";
        try
        {
            var obj = await QueryScalarAsync(conn, sql);
            if (obj == null || obj == DBNull.Value) return false;
            return Convert.ToDecimal(obj) > 0;
        }
        catch (Exception ex)
        {
            Log($"[SQL错误] {table} {string.Join(",", combo)}{(sampleRows > 0 ? $" (抽样{sampleRows}行)" : "")}: {ex.Message}");
            return null;
        }
    }

    private static string Quote(string name) => "\"" + name.ToUpperInvariant().Replace("\"", "\"\"") + "\"";
}