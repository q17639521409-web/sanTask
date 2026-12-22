using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using SanTask.Application.Tools.Common;

namespace SanTask.Application.Tools.Jobs;

/// <summary>任务状态快照（对外输出，避免暴露内部可变对象）</summary>
public class JobSnapshot
{
    public string Id { get; set; }
    public string Type { get; set; }
    public string Status { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? FinishedAt { get; set; }
    public object Result { get; set; }
    public string Error { get; set; }
    public List<string> Files { get; set; } = new();
    public List<string> Progress { get; set; } = new();
}

/// <summary>任务列表摘要（不含 Result / Progress 明细）</summary>
public class JobSummary
{
    public string Id { get; set; }
    public string Type { get; set; }
    public string Status { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? FinishedAt { get; set; }
    public string Error { get; set; }
    public int FileCount { get; set; }
}

/// <summary>任务上下文：异步任务内部写进度日志、登记产物文件</summary>
public sealed class JobContext
{
    private readonly JobManager _manager;
    private readonly JobState _state;

    internal JobContext(JobManager manager, JobState state)
    {
        _manager = manager;
        _state = state;
    }

    public string JobId => _state.Id;

    /// <summary>追加一条进度日志（保留最近 50 条）</summary>
    public void Log(string message) => _manager.AppendLog(_state, message, false);

    /// <summary>追加一条错误日志</summary>
    public void LogError(string message) => _manager.AppendLog(_state, message, true);

    /// <summary>登记产物文件（返回登记名，通常就是文件名）</summary>
    public string AddFile(string fullPath) => _manager.RegisterFile(_state, fullPath);
}

internal sealed class JobState
{
    public string Id { get; set; }
    public string Type { get; set; }
    public string Status { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? FinishedAt { get; set; }
    public object Result { get; set; }
    public string Error { get; set; }
    public List<string> Progress { get; } = new();
    public Dictionary<string, string> FileMap { get; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// 内存任务管理器：单机单实例定位，任务状态保存在内存（重启清空，产物文件仍落盘）。
/// 不是接口，不参与 Autofac 程序集扫描，Program.cs 以 AddSingleton 显式注册为单例。
/// </summary>
public sealed class JobManager
{
    private const int MaxProgress = 50;
    private const int MaxJobs = 200;

    private readonly object _gate = new();
    private readonly Dictionary<string, JobState> _jobs = new();
    private readonly ILogger<JobManager> _logger;

    public JobManager(ILogger<JobManager> logger)
    {
        _logger = logger;
    }

    /// <summary>启动后台异步任务，立即返回 jobId</summary>
    public string Start(string type, Func<JobContext, Task<object>> work)
    {
        var state = new JobState
        {
            Id = NewJobId(),
            Type = type,
            Status = "Running",
            CreatedAt = DateTime.Now
        };

        lock (_gate)
        {
            _jobs[state.Id] = state;
            TrimLocked();
        }

        var ctx = new JobContext(this, state);
        _ = Task.Run(async () =>
        {
            try
            {
                var result = await work(ctx).ConfigureAwait(false);
                lock (_gate)
                {
                    state.Result = result;
                    state.Status = "Succeeded";
                    state.FinishedAt = DateTime.Now;
                }

                _logger.LogInformation("任务完成 {JobId} {Type}", state.Id, state.Type);
            }
            catch (Exception ex)
            {
                lock (_gate)
                {
                    state.Status = "Failed";
                    state.Error = ex.Message;
                    state.FinishedAt = DateTime.Now;
                    AppendLogLocked(state, ex.ToString(), true, writeDisk: false);
                }

                _logger.LogError(ex, "任务失败 {JobId} {Type}", state.Id, state.Type);
                ToolLog.Error(ModuleName(state.Type), state.Id, ex);
            }
        });

        return state.Id;
    }

    public JobSnapshot Get(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        lock (_gate)
        {
            if (!_jobs.TryGetValue(id, out var state))
            {
                return null;
            }

            return new JobSnapshot
            {
                Id = state.Id,
                Type = state.Type,
                Status = state.Status,
                CreatedAt = state.CreatedAt,
                FinishedAt = state.FinishedAt,
                Result = state.Result,
                Error = state.Error,
                Files = state.FileMap.Keys.ToList(),
                Progress = state.Progress.ToList()
            };
        }
    }

    /// <summary>取任务产物文件的物理路径（只认该任务登记过的文件名）</summary>
    public string GetFilePath(string jobId, string name)
    {
        if (string.IsNullOrWhiteSpace(jobId) || string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        // 只接受纯文件名，拒绝任何带目录分隔符或 .. 的输入
        if (name != Path.GetFileName(name) || name.Contains(".."))
        {
            return null;
        }

        lock (_gate)
        {
            if (!_jobs.TryGetValue(jobId, out var state))
            {
                return null;
            }

            return state.FileMap.TryGetValue(name, out var path) ? path : null;
        }
    }

    public List<JobSummary> List()
    {
        lock (_gate)
        {
            return _jobs.Values
                .OrderByDescending(j => j.CreatedAt)
                .Select(j => new JobSummary
                {
                    Id = j.Id,
                    Type = j.Type,
                    Status = j.Status,
                    CreatedAt = j.CreatedAt,
                    FinishedAt = j.FinishedAt,
                    Error = j.Error,
                    FileCount = j.FileMap.Count
                })
                .ToList();
        }
    }

    internal void AppendLog(JobState state, string message, bool isError)
    {
        lock (_gate)
        {
            AppendLogLocked(state, message, isError);
        }
    }

    private void AppendLogLocked(JobState state, string message, bool isError, bool writeDisk = true)
    {
        var line = $"[{DateTime.Now:HH:mm:ss.fff}] {(isError ? "[错误] " : "")}{message}";
        state.Progress.Add(line);
        while (state.Progress.Count > MaxProgress)
        {
            state.Progress.RemoveAt(0);
        }

        if (writeDisk)
        {
            // 同步落盘到 CoreFrame 日志目录：按模块分文件，methodName 使用 jobId 便于按任务检索
            ToolLog.Info(ModuleName(state.Type), state.Id, line);
        }
    }

    private static string ModuleName(string type)
    {
        if (string.IsNullOrWhiteSpace(type))
        {
            return "Job";
        }

        var dot = type.IndexOf('.');
        return dot > 0 ? type[..dot] : type;
    }

    internal string RegisterFile(JobState state, string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
        {
            return null;
        }

        var name = Path.GetFileName(fullPath);
        lock (_gate)
        {
            state.FileMap[name] = fullPath;
        }

        return name;
    }

    private void TrimLocked()
    {
        if (_jobs.Count <= MaxJobs)
        {
            return;
        }

        var removable = _jobs.Values
            .Where(j => j.Status != "Running")
            .OrderBy(j => j.CreatedAt)
            .Take(_jobs.Count - MaxJobs)
            .Select(j => j.Id)
            .ToList();
        foreach (var id in removable)
        {
            _jobs.Remove(id);
        }
    }

    private static string NewJobId()
    {
        return $"{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N")[..6]}";
    }
}