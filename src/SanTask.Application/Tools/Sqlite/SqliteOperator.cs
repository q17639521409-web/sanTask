using System.Text;
using Microsoft.Data.Sqlite;

namespace SanTask.Application.Tools.Sqlite;

/// <summary>
/// SQLite 数据库操作类（移植自 Demo MyTool.DBOperator.SqliteOperator，逻辑保持一致）。
/// 自动把 SQL 脚本拆成单条语句、放进同一个事务里逐条执行，避免 "SQL too long"。
/// 不实现接口，不参与 Autofac 程序集扫描；每个调用 new 一个实例并使用 Dispose 释放连接。
/// </summary>
public class SqliteOperator : IDisposable
{
    private readonly SqliteConnection _conn;

    public SqliteOperator(string dbPath)
    {
        dbPath = Path.GetFullPath(dbPath);
        var dir = Path.GetDirectoryName(dbPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        _conn = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = dbPath
        }.ToString());
        _conn.Open();
    }

    #region 执行 SQL

    public int ExecuteSql(string sql)
    {
        var statements = SplitStatements(sql);
        if (statements.Count == 0) return 0;

        int affected = 0;
        using (var tx = _conn.BeginTransaction())
        {
            foreach (var statement in statements)
            {
                using var cmd = _conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = statement;
                affected += cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
        return affected;
    }

    public int ExecuteSqlFile(string sqlFilePath)
    {
        return ExecuteSql(File.ReadAllText(sqlFilePath));
    }

    public object ExecuteScalar(string sql)
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar();
    }

    #endregion

    #region 插入

    public int Insert(string table, string[] columns, IEnumerable<object[]> rows, int rowsPerStatement = 500)
    {
        if (columns.Length == 0) throw new ArgumentException("columns 不能为空");
        if (rowsPerStatement < 1) rowsPerStatement = 1;

        string tableSql = QuoteName(table);
        string colsSql = string.Join(", ", columns.Select(QuoteName));

        int affected = 0;
        using var tx = _conn.BeginTransaction();

        foreach (var chunk in rows.Chunk(rowsPerStatement))
        {
            var sql = new StringBuilder();
            sql.Append("INSERT INTO ").Append(tableSql)
               .Append(" (").Append(colsSql).Append(") VALUES ");

            using var cmd = _conn.CreateCommand();
            cmd.Transaction = tx;

            int r = 0;
            foreach (var row in chunk)
            {
                if (row.Length != columns.Length)
                    throw new ArgumentException($"第 {r} 行的列数 ({row.Length}) 与 columns ({columns.Length}) 不一致");

                sql.Append(r == 0 ? "(" : ",(");
                for (int c = 0; c < columns.Length; c++)
                {
                    if (c > 0) sql.Append(',');
                    string p = $"@r{r}c{c}";
                    sql.Append(p);
                    cmd.Parameters.AddWithValue(p, row[c] ?? DBNull.Value);
                }
                sql.Append(')');
                r++;
            }

            cmd.CommandText = sql.ToString();
            affected += cmd.ExecuteNonQuery();
        }

        tx.Commit();
        return affected;
    }

    #endregion

    /// <summary>把 SQL 文本按语句拆开（正确跳过字符串字面量和注释里的分号）。</summary>
    private static List<string> SplitStatements(string sql)
    {
        var list = new List<string>();
        var sb = new StringBuilder();
        int i = 0, n = sql.Length;

        while (i < n)
        {
            char c = sql[i];

            if (c == '\'')
            {
                sb.Append(c);
                i++;
                while (i < n)
                {
                    char cc = sql[i];
                    sb.Append(cc);
                    if (cc == '\'')
                    {
                        if (i + 1 < n && sql[i + 1] == '\'')
                        {
                            sb.Append('\'');
                            i += 2;
                            continue;
                        }
                        i++;
                        break;
                    }
                    i++;
                }
                continue;
            }

            if (c == '-' && i + 1 < n && sql[i + 1] == '-')
            {
                while (i < n && sql[i] != '\n') sb.Append(sql[i++]);
                continue;
            }

            if (c == '/' && i + 1 < n && sql[i + 1] == '*')
            {
                sb.Append("/*");
                i += 2;
                while (i + 1 < n && !(sql[i] == '*' && sql[i + 1] == '/')) sb.Append(sql[i++]);
                if (i + 1 < n) { sb.Append("*/"); i += 2; }
                continue;
            }

            if (c == ';')
            {
                var statement = sb.ToString().Trim();
                if (statement.Length > 0) list.Add(statement);
                sb.Clear();
                i++;
                continue;
            }

            sb.Append(c);
            i++;
        }

        var last = sb.ToString().Trim();
        if (last.Length > 0) list.Add(last);

        return list;
    }

    private static string QuoteName(string name)
        => "\"" + name.Replace("\"", "\"\"") + "\"";

    public void Dispose() => _conn.Dispose();
}