using System.Diagnostics;

namespace SanTask.Application.Tools.SharePull;

/// <summary>
/// 共享文件夹拉取任务的配置参数
/// 远端固定结构：{RemoteRoot}\{Host}\Logs\{Date}\{SubFolder}
/// 例如：\\autosys_log.ad.shared\AutoSys_Log\RMSE3_Log\csj-mp-ees21\Logs\2026-03-11\SEE
/// </summary>
public class PullOptions
{
    /// <summary>远端共享根目录（固定前缀）</summary>
    public string RemoteRoot { get; set; } = @"\\autosys_log.ad.shared\AutoSys_Log\RMSE3_Log";

    /// <summary>日志主机名（会变动），如 csj-mp-ees21</summary>
    public string Host { get; set; }

    /// <summary>日志日期（会变动），如 2026-03-11</summary>
    public string Date { get; set; }

    /// <summary>日期目录下的子目录名（默认 SEE）</summary>
    public string SubFolder { get; set; } = "SEE";

    /// <summary>本地镜像缓存根目录；远端 {Host}\{Date}\{SubFolder} → 本地 {LocalRoot}\{Host}\{Date}\{SubFolder}</summary>
    public string LocalRoot { get; set; }

    /// <summary>只拉取这些扩展名的文件（默认 .zip 和 .txt）</summary>
    public List<string> PullExtensions { get; set; } = new() { ".zip", ".txt" };

    /// <summary>是否递归拉取子目录（默认 true）</summary>
    public bool Recursive { get; set; } = true;

    /// <summary>增量模式：本地已存在同名且同大小的文件时跳过（默认 true）</summary>
    public bool Incremental { get; set; } = true;

    /// <summary>并行拉取的最大线程数（默认 16）</summary>
    public int MaxDegreeOfParallelism { get; set; } = 16;

    /// <summary>是否输出每文件进度日志（默认 false；API 任务默认 true 以便在进度中看到）</summary>
    public bool EnableConsoleLog { get; set; } = false;
}

/// <summary>一次拉取操作的结果汇总</summary>
public class PullResult
{
    public string RemoteFolder { get; set; }
    public string LocalFolder { get; set; }
    public int TotalFiles { get; set; }
    public int CopiedFiles { get; set; }
    public int SkippedFiles { get; set; }
    public int FailedFiles { get; set; }
    public long CopiedBytes { get; set; }
    public TimeSpan Elapsed { get; set; }
}

/// <summary>批量拉取参数：Hosts × [StartDate, EndDate] 逐组拉取</summary>
public class BatchPullParam
{
    public List<string> Hosts { get; set; }
    public DateTime StartDate { get; set; }
    public DateTime EndDate { get; set; }
    public string RemoteRoot { get; set; } = @"\\autosys_log.ad.shared\AutoSys_Log\RMSE3_Log";
    public string SubFolder { get; set; } = "SEE";
    public string LocalRoot { get; set; }
    public List<string> PullExtensions { get; set; } = new() { ".zip", ".txt" };
    public bool Recursive { get; set; } = true;
    public bool Incremental { get; set; } = true;
    public int MaxDegreeOfParallelism { get; set; } = 16;
    public bool EnableConsoleLog { get; set; } = false;
}

/// <summary>批量拉取结果汇总</summary>
public class BatchPullResult
{
    public List<PullResult> Pulls { get; set; } = new();

    /// <summary>远端不存在的目录（host + date 组合），已跳过未中断批次</summary>
    public List<string> MissingFolders { get; set; } = new();

    public int TotalFiles => Pulls.Sum(p => p.TotalFiles);
    public int CopiedFiles => Pulls.Sum(p => p.CopiedFiles);
    public int SkippedFiles => Pulls.Sum(p => p.SkippedFiles);
    public int FailedFiles => Pulls.Sum(p => p.FailedFiles);
    public long CopiedBytes => Pulls.Sum(p => p.CopiedBytes);
    public TimeSpan Elapsed { get; set; }
}

/// <summary>
/// 从 SMB 共享文件夹并行拉取（zip/txt 等）文件到本地镜像目录的服务类（移植自 Demo MyTool.FileSearchCode.SharePuller）。
/// 每个任务 new 一个实例（内部有 _options 运行期状态，不可共享）。
/// </summary>
public class SharePuller
{
    private readonly Action<string> _log;
    private readonly Action<string> _logError;
    private PullOptions _options;

    public SharePuller(Action<string> log, Action<string> logError)
    {
        _log = log;
        _logError = logError;
    }

    public BatchPullResult BatchPull(BatchPullParam options)
    {
        if (options == null)
            throw new ArgumentNullException(nameof(options));
        if (options.Hosts == null || options.Hosts.Count == 0)
            throw new ArgumentException("Hosts（服务器名称列表）不能为空", nameof(options.Hosts));
        if (string.IsNullOrWhiteSpace(options.LocalRoot))
            throw new ArgumentException("LocalRoot（本地镜像根目录）不能为空", nameof(options.LocalRoot));
        if (options.StartDate > options.EndDate)
            throw new ArgumentException("StartDate 不能大于 EndDate", nameof(options));
        if (options.SubFolder == null)
            options.SubFolder = "SEE";

        int totalDays = (int)(options.EndDate.Date - options.StartDate.Date).TotalDays + 1;
        var watch = Stopwatch.StartNew();
        var batchResult = new BatchPullResult();

        Log($"[批量拉取启动] 主机数={options.Hosts.Count}（{string.Join(", ", options.Hosts)}），日期范围={options.StartDate:yyyy-MM-dd} ~ {options.EndDate:yyyy-MM-dd}（{totalDays} 天），子目录={options.SubFolder}", true);

        foreach (var host in options.Hosts)
        {
            for (DateTime date = options.StartDate; date <= options.EndDate; date = date.AddDays(1))
            {
                try
                {
                    var pull = Pull(new PullOptions
                    {
                        Host = host,
                        Date = date.ToString("yyyy-MM-dd"),
                        LocalRoot = options.LocalRoot,
                        SubFolder = options.SubFolder,
                        RemoteRoot = options.RemoteRoot,
                        PullExtensions = options.PullExtensions,
                        Recursive = options.Recursive,
                        Incremental = options.Incremental,
                        MaxDegreeOfParallelism = options.MaxDegreeOfParallelism,
                        EnableConsoleLog = options.EnableConsoleLog,
                    });
                    batchResult.Pulls.Add(pull);
                }
                catch (DirectoryNotFoundException)
                {
                    string missing = Path.Combine(options.RemoteRoot, host, "Logs", date.ToString("yyyy-MM-dd"), options.SubFolder);
                    batchResult.MissingFolders.Add(missing);
                    LogError($"[批量拉取] 远端目录不存在，跳过: {missing}");
                }
            }
        }

        watch.Stop();
        batchResult.Elapsed = watch.Elapsed;

        Log($"[批量拉取完成] 组合数={options.Hosts.Count * totalDays}，成功={batchResult.Pulls.Count}，远端缺失={batchResult.MissingFolders.Count}，" +
            $"总文件={batchResult.TotalFiles}，本次复制={batchResult.CopiedFiles}（{batchResult.CopiedBytes / 1024.0 / 1024.0:F2} MB），" +
            $"增量跳过={batchResult.SkippedFiles}，失败={batchResult.FailedFiles}，耗时={batchResult.Elapsed.TotalSeconds:F2}s");

        return batchResult;
    }

    public PullResult Pull(PullOptions options)
    {
        if (options == null)
            throw new ArgumentNullException(nameof(options));
        if (string.IsNullOrWhiteSpace(options.Host))
            throw new ArgumentException("Host 不能为空（如 csj-mp-ees21）", nameof(options.Host));
        if (string.IsNullOrWhiteSpace(options.Date))
            throw new ArgumentException("Date 不能为空（如 2026-03-11）", nameof(options.Date));
        if (string.IsNullOrWhiteSpace(options.LocalRoot))
            throw new ArgumentException("LocalRoot（本地镜像根目录）不能为空", nameof(options.LocalRoot));
        if (options.SubFolder == null)
            options.SubFolder = "SEE";

        _options = options;

        string remoteFolder = Path.Combine(options.RemoteRoot, options.Host, "Logs", options.Date, options.SubFolder);
        string localFolder = Path.Combine(options.LocalRoot, options.Host, options.Date, options.SubFolder);

        if (!Directory.Exists(remoteFolder))
            throw new DirectoryNotFoundException($"远端目录不存在或无权访问: {remoteFolder}");

        var watch = Stopwatch.StartNew();
        Log($"[拉取启动] 远端: {remoteFolder}, 本地: {localFolder}", true);
        Log($"[拉取条件] 扩展名={string.Join(" ", options.PullExtensions)}，递归={options.Recursive}，增量={options.Incremental}，并行度={options.MaxDegreeOfParallelism}", true);

        var remoteFiles = new List<FileInfo>();
        CollectRemoteFiles(remoteFolder, remoteFiles);

        Directory.CreateDirectory(localFolder);
        int copied = 0, skipped = 0, failed = 0;
        long copiedBytes = 0;

        Parallel.ForEach(remoteFiles, new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Max(1, options.MaxDegreeOfParallelism)
        }, fi =>
        {
            string relative = fi.FullName.Substring(remoteFolder.Length)
                .TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string dest = Path.Combine(localFolder, relative);
            string destDir = Path.GetDirectoryName(dest);

            try
            {
                if (options.Incremental && File.Exists(dest) && new FileInfo(dest).Length == fi.Length)
                {
                    Interlocked.Increment(ref skipped);
                    return;
                }

                if (!string.IsNullOrEmpty(destDir))
                    Directory.CreateDirectory(destDir);

                File.Copy(fi.FullName, dest, true);
                Interlocked.Increment(ref copied);
                Interlocked.Add(ref copiedBytes, fi.Length);
                Log($"      [已拉取] {relative}  ({fi.Length / 1024.0:F1} KB)", true);
            }
            catch (Exception ex)
            {
                Interlocked.Increment(ref failed);
                LogError($"拉取文件出错 [{fi.FullName} -> {dest}]: {ex.Message}");
            }
        });

        watch.Stop();

        var result = new PullResult
        {
            RemoteFolder = remoteFolder,
            LocalFolder = localFolder,
            TotalFiles = remoteFiles.Count,
            CopiedFiles = copied,
            SkippedFiles = skipped,
            FailedFiles = failed,
            CopiedBytes = copiedBytes,
            Elapsed = watch.Elapsed
        };

        Log($"[拉取完成] 总文件={result.TotalFiles}，本次复制={result.CopiedFiles}（{result.CopiedBytes / 1024.0 / 1024.0:F2} MB），" +
            $"增量跳过={result.SkippedFiles}，失败={result.FailedFiles}，耗时={result.Elapsed.TotalSeconds:F2}s", true);

        return result;
    }

    private void CollectRemoteFiles(string folder, List<FileInfo> files)
    {
        try
        {
            var di = new DirectoryInfo(folder);

            foreach (var fi in di.EnumerateFiles())
            {
                string ext = fi.Extension.ToLowerInvariant();
                if (_options.PullExtensions == null || !_options.PullExtensions.Contains(ext))
                    continue;
                files.Add(fi);
            }

            if (!_options.Recursive)
                return;

            foreach (var sub in di.EnumerateDirectories())
            {
                CollectRemoteFiles(sub.FullName, files);
            }
        }
        catch (Exception ex)
        {
            LogError($"枚举远端目录出错 [{folder}]: {ex.Message}");
        }
    }

    private void Log(string message, bool isDetail = false, bool EnableConsole = false)
    {
        if (isDetail && _options != null && !_options.EnableConsoleLog && !EnableConsole)
            return;
        _log?.Invoke(message);
    }

    private void LogError(string message)
    {
        _logError?.Invoke($"[错误] {message}");
    }
}