# SanTask 全量 catch 日志改造实现文档

- 日期：2026-12-22
- 目标：项目中**所有 catch 块都具备写日志能力**（统一走 `ToolLog` → CoreFrame `LogHelper` 落盘到 log 文件夹），消除"异常只回给调用方、磁盘无痕迹"的静默 catch。
- 范围：`src\SanTask.Application` + `src\SanTask.WebApi` 全部 44 处 catch（已逐一核对源码）。
- 前置：《日志改造计划》已实施——异步任务经 `JobManager` 收口落盘、4 个同步服务已有入口/异常日志。本文档补齐剩余缺口。

## 1. 全量 catch 盘点（44 处）

### 1.1 已有日志，无需改动（25 处）

| 文件:行 | catch 类型 | 现有落盘途径 |
|---|---|---|
| Jobs/JobManager.cs:120 | Exception | `ToolLog.Error`（完整堆栈） |
| LogSplit/LogSplitService.cs:121 | Exception | `ToolLog.Error` |
| Sqlite/SqliteImportService.cs:69/105/136 | Exception ×3 | `ToolLog.Error` |
| Text/TextToolService.cs:56 | Exception | `ToolLog.Error` |
| Forward/ForwardService.cs:137/147 | HttpRequestException / OperationCanceled | `ToolLog.Error` / `ToolLog.Info`（超时） |
| SharePull/SharePuller.cs:144/221/270 | DirectoryNotFound / Exception ×2 | `LogError` 回调 → JobManager 落盘 |
| Search/SearchCode.cs:159/238/262/286/577 | Exception ×5 | `LogError` 回调 → JobManager 落盘 |
| Oracle/OracleUniqueFinder.cs:84/300 | Exception ×2 | `Log` 回调 → JobManager 落盘（错误文本已脱敏） |
| Oracle/OracleProbeService.cs:116 | Exception | 重抛 `InvalidOperationException`（已 Scrub 脱敏）→ JobManager `ToolLog.Error` |
| Pipeline/LogPipelineService.cs:241/280 | OperationCanceled / Exception | 后续 `ctx.LogError`（超时原因/调用失败）→ 落盘 |
| UrlCheck/UrlChecker.cs:210/214/218 | OperationCanceled / HttpRequest / Exception | 返回 FAIL 结果，`CheckAsync` 内 `_log`（=ctx.Log）逐条写 `[FAIL] name url (code, message)` → 落盘 |
| WebApi/Controllers/IntegrationEventsController.cs:64 | Exception | `LogHelper.WriteErrorLog`（模板原有） |

### 1.2 本次需新增日志（17 处）

| # | 文件:行 | 场景 | 改法 |
|---|---|---|---|
| 1 | SharePull/LogPullService.cs:108 | Pull 参数校验失败（任务未启动，JobManager 收口覆盖不到） | catch 首行加 `ToolLog.Error("LogPull", "Pull", ex);` |
| 2 | SharePull/LogPullService.cs:171 | BatchPull 参数校验失败 | `ToolLog.Error("LogPull", "BatchPull", ex);` |
| 3 | Search/LogSearchService.cs:91 | Search 参数/路径解析失败 | `ToolLog.Error("LogSearch", "Search", ex);` |
| 4 | Pipeline/LogPipelineService.cs:121 | Run 参数校验失败 | `ToolLog.Error("LogPipeline", "Run", ex);` |
| 5 | Pipeline/LogPipelineService.cs:244 | Python 超时后 `process.Kill` 失败被吞 | 改为 `catch (Exception killEx) { ctx.Log($"[流水线] 终止 Python 进程失败: {killEx.Message}"); }`（ctx 在作用域内，走任务落盘） |
| 6 | Pipeline/LogPipelineService.cs:293 | `SafeResult` 读进程输出失败被吞（static，无 ctx） | 改为 `catch (Exception ex)` + `ToolLog.Info("LogPipeline", "ReadProcessOutput", ex.Message);` |
| 7 | Oracle/OracleProbeService.cs:146 | Run 参数校验失败 | `ToolLog.Error("OracleProbe", "Run", ex);`（依赖 §2 的统一脱敏，杜绝连接串/口令入日志） |
| 8 | UrlCheck/UrlCheckService.cs:53 | Check 参数校验失败 | `ToolLog.Error("UrlCheck", "Check", ex);` |
| 9 | UrlCheck/UrlCheckService.cs:101 | CheckExcel 上传解析/校验失败 | `ToolLog.Error("UrlCheck", "CheckExcel", ex);` |
| 10 | UrlCheck/UrlCheckService.cs:151 | `TryCleanupUpload` 清理临时文件失败被吞 | 改为 `catch (Exception ex)` + `ToolLog.Info("UrlCheck", "CleanupUpload", $"{filePath}: {ex.Message}");` |
| 11 | Orders/OrderDemoAppService.cs:51 | Get 异常 | `ToolLog.Error("OrderDemo", "Get", ex);` |
| 12 | Orders/OrderDemoAppService.cs:81 | Post 异常（TryRollback 后） | `ToolLog.Error("OrderDemo", "Post", ex);` |
| 13 | Orders/OrderDemoAppService.cs:104 | Put 异常 | `ToolLog.Error("OrderDemo", "Put", ex);` |
| 14 | Orders/OrderDemoAppService.cs:124 | Delete 异常 | `ToolLog.Error("OrderDemo", "Delete", ex);` |
| 15 | Orders/OrderDemoAppService.cs:139 | TryRollback 重复回滚异常被吞 | 改为 `catch (Exception ex)` + `ToolLog.Info("OrderDemo", "TryRollback", ex.Message);` |
| 16 | Search/SearchCode.cs:355 | 编码探测失败静默回退 UTF-8 | 改为 `catch (Exception ex)` + `ToolLog.Info("LogSearch", "DetectEncoding", $"{filePath}: {ex.Message}");`（仅失败时记录，正常路径零开销） |
| 17 | Search/SearchCode.cs:569 | CSV 导出 IOException 改名重试（静默重试） | catch 内加 `Log($"[导出CSV] 文件占用，改名重试: {Path.GetFileName(actualSavePath)}");`（非 detail 回调，必落盘） |

### 1.3 明确保持静默（2 处，禁止加日志）

| 文件:行 | 原因 |
|---|---|
| Common/ToolLog.cs:22 / 37 | 这是日志封装自身的兜底 catch。若在此再调 ToolLog/LogHelper 会形成**递归**（日志失败→写日志→再失败），必须保持吞掉。已在注释中说明。 |

25 + 17 + 2 = 44，全覆盖。

## 2. ToolLog 增强：统一口令脱敏（配合 #7）

`ToolLog.Error` 写入前对异常全文做一次通用脱敏，任何模块的连接串口令都不可能落盘：

```csharp
// ToolLog.cs 新增
private static readonly Regex SecretPattern = new(
    @"(?i)(password|pwd)\s*=\s*[^;]*", RegexOptions.Compiled);

public static void Error(string name, string methodName, Exception ex)
{
    try
    {
        var text = SecretPattern.Replace(ex?.ToString() ?? "", "$1=***");
        lock (Gate)
        {
            // WriteErrorLog 只收 Exception；用脱敏后的文本构造轻量异常保留原文
            LogHelper.WriteErrorLog(name, methodName, new LoggedException(text));
        }
    }
    catch { /* 日志失败不影响业务 */ }
}

// 保留脱敏后文本作为 ToString 的简单异常壳
private sealed class LoggedException : Exception
{
    private readonly string _text;
    public LoggedException(string text) => _text = text;
    public override string ToString() => _text;
}
```

说明：`OracleUniqueFinder` / `OracleProbeService` 原有的 Scrub 脱敏保留，双保险；其余模块（Sqlite/Forward 等）不含口令，正则替换无副作用。

## 3. 约定

- **模块名**沿用现有文件名规则：`LogPull` / `LogSearch` / `LogPipeline` / `OracleProbe` / `UrlCheck` / `SqliteImport` / `LogSplit` / `TextTool` / `Forward` / `OrderDemo`，同模块日志集中在同一 `{模块}_{yyyyMMdd}.txt`。
- **methodName**：任务内用 jobId（现状不变）；请求校验类 catch 用动作名（Pull/Search/Run...）；兜底清理类用动作名（CleanupUpload/TryRollback...）。
- **级别**：业务失败用 `ToolLog.Error`（完整堆栈）；预期内兜底（清理失败/编码回退/重复回滚/kill 失败）用 `ToolLog.Info` 单行，避免堆栈刷屏。
- **不改行为**：所有 catch 原有的返回值、重试、回滚、吞异常语义完全不变，只增加写日志；接口响应与任务状态不受影响。
- 高频正常路径不加日志（如 UrlChecker 每个 URL 的 FAIL 已由任务回调逐条落盘，不重复写）。

## 4. 改动文件清单（8 个）

| 文件 | 改动点 |
|---|---|
| `Tools/Common/ToolLog.cs` | Error 增加口令脱敏（§2） |
| `Tools/SharePull/LogPullService.cs` | #1 #2 |
| `Tools/Search/LogSearchService.cs` | #3 |
| `Tools/Search/SearchCode.cs` | #16 #17（需 using SanTask.Application.Tools.Common） |
| `Tools/Pipeline/LogPipelineService.cs` | #4 #5 #6 |
| `Tools/Oracle/OracleProbeService.cs` | #7 |
| `Tools/UrlCheck/UrlCheckService.cs` | #8 #9 #10 |
| `Orders/OrderDemoAppService.cs` | #11–#15（需 using SanTask.Application.Tools.Common） |

## 5. 实施步骤

1. ToolLog 脱敏增强（§2）。
2. 按 §1.2 表逐项加日志（17 处，均为 catch 内 1–2 行插入，不动原逻辑）。
3. `dotnet build SanTask.sln`：0 警告 0 错误。
4. 重启 19192 服务（先停旧进程，避免文件锁与端口占用）。
5. 按 §6 验收并更新 `docs/验收记录.md`。

## 6. 验收清单

| # | 验收项 | 触发方式 | 通过标准 |
|---|---|---|---|
| 1 | 构建 | `dotnet build` | 0 警告 0 错误 |
| 2 | 校验类 catch 落盘 | `LogPull/Pull` 传空 host；`LogSearch/Search` 传不存在的 pullJobId；`LogPipeline/Run` 空 hosts；`UrlCheck/Check` 空 items；`OracleProbe/Run` 空 tables | 各模块当天 txt 出现对应动作名的 Error 记录（含堆栈），HTTP 响应仍为 10001 不变 |
| 3 | 口令脱敏 | `OracleProbe/Run` 传含 `Password=SecretPwd123` 的非法连接串触发校验异常 | 全部日志检索 `SecretPwd123` 为 False；脱敏后文本含 `Password=***` 形态 |
| 4 | 兜底类 Info | `OrderDemo/Post` 触发事务回滚路径（或构造 Put 不存在数据）；UrlCheck 上传后观察 CleanupUpload | 对应 Info 单行记录出现，无堆栈刷屏 |
| 5 | SearchCode 重试/编码 | 正常跑一次夹具搜索 | 任务日志与改造前一致；无新增异常记录（正常路径零日志） |
| 6 | 行为不变 | 重跑拉取/搜索/流水线冒烟 | 任务状态、result 结构、CSV 产物与改造前一致 |
| 7 | 递归保护 | 代码审查 ToolLog 两处 catch | 保持静默，无 ToolLog/LogHelper 调用 |
| 8 | 文档 | 更新 API 使用说明「日志」小节 + 验收记录 | 新增模块名（OrderDemo）与脱敏说明 |

## 7. 明确不做

- 不引入全局异常中间件 / ExceptionFilter（现有 Controller 无 try-catch，未处理异常由框架管道返回，后续如需统一 500 日志另立计划）。
- 不改 ToolLog 两处兜底 catch 的静默语义。
- 不调整日志路径、滚动策略与内存任务模型。