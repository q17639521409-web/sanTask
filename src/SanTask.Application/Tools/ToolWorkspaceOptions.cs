namespace SanTask.Application.Tools;

/// <summary>
/// 工具工作区配置（appsettings.json 的 ToolWorkspace 节）。
/// </summary>
public class ToolWorkspaceOptions
{
    /// <summary>工作区根目录；相对路径基于 WebApi 的 ContentRootPath 解析</summary>
    public string Root { get; set; } = "App_Data";

    /// <summary>共享日志拉取的默认远端根目录（UNC）</summary>
    public string DefaultRemoteRoot { get; set; } = @"\\autosys_log.ad.shared\AutoSys_Log\RMSE3_Log";

    /// <summary>Python 配置（流水线分析报告步骤）</summary>
    public PythonOptions Python { get; set; } = new();
}

/// <summary>
/// Python 调用配置：分析脚本路径由用户自行填写，未填写时流水线跳过分析步。
/// </summary>
public class PythonOptions
{
    /// <summary>Python 解释器（命令名或绝对路径）</summary>
    public string Executable { get; set; } = "python";

    /// <summary>_gen_report.py 脚本绝对路径；为空则流水线跳过分析</summary>
    public string AnalyzeScript { get; set; } = "C:\\Achong\\M\\Project\\GitHub\\sanTask\\scripts\\python\\_gen_report.py";

    /// <summary>单次脚本执行超时（秒）</summary>
    public int TimeoutSeconds { get; set; } = 140;
}

/// <summary>
/// 工具工作区：统一管理产物目录、路径安全边界（所有写入必须落在 Root 内）。
/// </summary>
public class ToolWorkspace
{
    public ToolWorkspace(ToolWorkspaceOptions options, string contentRootPath)
    {
        Options = options ?? new ToolWorkspaceOptions();
        var root = string.IsNullOrWhiteSpace(Options.Root) ? "App_Data" : Options.Root;
        Root = Path.GetFullPath(Path.IsPathRooted(root) ? root : Path.Combine(contentRootPath, root));
        Directory.CreateDirectory(Root);
    }

    public ToolWorkspaceOptions Options { get; }

    /// <summary>工作区根目录绝对路径</summary>
    public string Root { get; }

    public string ShareCacheDir => EnsureDir("share_cache");

    public string ReportsDir => EnsureDir("reports");

    public string UrlCheckDir => EnsureDir("urlcheck");

    public string OracleDir => EnsureDir("oracle");

    public string SqliteDir => EnsureDir("sqlite");

    public string UploadsDir => EnsureDir("uploads");

    public string SplitDir => EnsureDir("split");

    /// <summary>取（并创建）某类任务的产物目录：{Root}/{category}/{jobId}</summary>
    public string GetJobDir(string category, string jobId)
    {
        var safeJob = SanitizeName(jobId);
        var dir = Path.Combine(EnsureDir(category), safeJob);
        Directory.CreateDirectory(dir);
        EnsureUnderRoot(dir);
        return dir;
    }

    /// <summary>在指定目录下取安全的文件路径（只取文件名部分，防止路径穿越）</summary>
    public string SafeFilePath(string directory, string fileName)
    {
        var name = Path.GetFileName(fileName ?? string.Empty);
        if (string.IsNullOrWhiteSpace(name) || name == "." || name == "..")
        {
            throw new ArgumentException("文件名不合法");
        }

        var full = Path.GetFullPath(Path.Combine(directory, name));
        EnsureUnderRoot(full);
        return full;
    }

    /// <summary>
    /// 解析 sqlite 目录下的数据库文件路径：不接受绝对路径，不允许 .. 逃逸出 sqlite 目录。
    /// </summary>
    public string ResolveSqliteFile(string dbFile)
    {
        if (string.IsNullOrWhiteSpace(dbFile))
        {
            throw new ArgumentException("dbFile 不能为空");
        }

        if (Path.IsPathRooted(dbFile))
        {
            throw new ArgumentException("dbFile 只能是 sqlite/ 目录下的相对文件名");
        }

        var baseDir = SqliteDir;
        var full = Path.GetFullPath(Path.Combine(baseDir, dbFile));
        if (!IsUnderRoot(full) || !IsUnderDirectory(baseDir, full))
        {
            throw new ArgumentException("dbFile 不允许跳出 sqlite/ 目录");
        }

        return full;
    }

    /// <summary>
    /// 解析读取路径：绝对路径原样使用；相对路径基于工作区 Root 解析。
    /// </summary>
    public string ResolveReadPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return path;
        }

        return Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(Root, path));
    }

    /// <summary>确保路径落在工作区 Root 内，否则抛异常</summary>
    public void EnsureUnderRoot(string fullPath)
    {
        if (!IsUnderRoot(fullPath))
        {
            throw new UnauthorizedAccessException($"路径超出工作区范围: {fullPath}");
        }
    }

    public bool IsUnderRoot(string fullPath)
    {
        return IsUnderDirectory(Root, fullPath);
    }

    private static bool IsUnderDirectory(string directory, string fullPath)
    {
        var dir = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                  + Path.DirectorySeparatorChar;
        var path = Path.GetFullPath(fullPath);
        return path.StartsWith(dir, StringComparison.OrdinalIgnoreCase);
    }

    private string EnsureDir(string name)
    {
        var dir = Path.Combine(Root, name);
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static string SanitizeName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "unnamed";
        }

        var invalid = Path.GetInvalidFileNameChars();
        var chars = name.Select(c => invalid.Contains(c) || c == ':' ? '_' : c).ToArray();
        var result = new string(chars).Trim();
        return string.IsNullOrEmpty(result) ? "unnamed" : result;
    }
}