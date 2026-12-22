# Demo 工具转 SanTask API 实现计划

> 源项目：`C:\Achong\M\Project\GitHub\Demo\demo`（MyTool 控制台工具集 + HttpClientDemo + MyDemoApp）
> 目标项目：`C:\Achong\M\Project\GitHub\sanTask`（CoreFrameWebAPI 1.1.0 / .NET 9 / 端口 19192）
> 已确认范围：**全部功能、多 Controller、保留调用 Python（脚本路径由用户配置）**
> 数据库：不引入业务库。任务状态放内存，产物（CSV/MD/XLSX/SQL/TXT）落盘到工作目录。

---

## 1. 功能清单 → Controller 映射

| # | 源功能 | 源文件 | 目标 Controller | 执行方式 |
|---|--------|--------|-----------------|----------|
| 1 | SMB 共享日志拉取（单组/批量、增量、并行） | MyTool/FileSearchCode/SharePuller.cs | `LogPullController` | 异步任务 |
| 2 | 本地日志搜索（zip 内搜索/正则/CSV 报告） | MyTool/FileSearchCode/SearchCode.cs | `LogSearchController` | 异步任务 |
| 3 | 一键流水线：拉取→搜索→CSV→Python 分析报告 | MyTool/Program.cs `#if true` 段 | `LogPipelineController` | 异步任务 |
| 4 | Oracle 无主键表唯一索引探测（限流/抽样） | MyTool/DBOperator/OracleUniqueFinder.cs | `OracleProbeController` | 异步任务 |
| 5 | URL 批量可用性检测（Excel 进/Excel 出） | MyTool/UrlGet/Geturl.cs | `UrlCheckController` | 异步任务 |
| 6 | 日志提取 Success 记录 → 生成 INSERT SQL | MyTool/Log/LogSplit.cs | `LogSplitController` | 同步 |
| 7 | SQLite 执行 SQL 脚本/参数化批量插入/标量查询 | MyTool/DBOperator/SqliteOperator.cs | `SqliteImportController` | 同步 |
| 8 | HTTP 转发（任意方法/头/体，含 SOAP） | HttpClientDemo/Controllers/ForwardController.cs | `ForwardController` | 同步 |
| 9 | 嵌套 HTML 实体解码 + 去标签 | MyDemoApp/Program.cs | `TextToolController` | 同步 |
| 10 | 任务查询 / 产物文件下载（新增基础设施） | — | `JobsController` | 同步 |

不迁移：MyTool 里注释掉的示例代码、python_project、WebServiceMvcApp（MVC 页面壳）、Skill 目录（文档）。SanTask 现有 OrderDemo 示例四件套**保持不动**（不在本次范围，后续可单独清理）。

## 2. 总体设计

### 2.1 分层与目录

工具类原样移植到 Application 层，逻辑不改（保证与 console 版结果一致），只做三类适配：
1. `Console.WriteLine` → 日志回调（`Action<string>`，由任务管理器收集为进度日志；默认 no-op）；
2. 静态参数（Geturl 的静态字段）→ 实例参数对象；
3. 有运行期状态的类（SharePuller._options、OracleUniqueFinder._p）→ **每个任务 new 一个实例**，不做单例。

```
src/SanTask.Application/
  Tools/
    Jobs/        JobManager.cs / JobInfo.cs / IJobManager.cs（单例，ConcurrentDictionary）
    SharePull/   SharePuller.cs（移植）+ ILogPullService / LogPullService
    Search/      SearchCode.cs（移植）+ ILogSearchService / LogSearchService
    Pipeline/    ILogPipelineService / LogPipelineService（编排 + Python 调用）
    Oracle/      OracleUniqueFinder.cs（移植）+ IOracleProbeService / OracleProbeService
    UrlCheck/    UrlChecker.cs（Geturl 改造）+ IUrlCheckService / UrlCheckService
    LogSplit/    LogSplitter.cs（移植）+ ILogSplitService / LogSplitService
    Sqlite/      SqliteOperator.cs（移植）+ ISqliteImportService / SqliteImportService
    Forward/     IForwardService / ForwardService
    Text/        ITextToolService / TextToolService
    ToolWorkspaceOptions.cs（工作目录/远端根/Python 配置）
src/SanTask.WebApi/Controllers/
  JobsController.cs / LogPullController.cs / LogSearchController.cs / LogPipelineController.cs /
  OracleProbeController.cs / UrlCheckController.cs / LogSplitController.cs /
  SqliteImportController.cs / ForwardController.cs / TextToolController.cs
```

控制器继承现有 `BasicController`（`api/[controller]/[action]` 路由、POST 为主），返回统一 `ResultModel`（成功 `100000` / 失败 `10001`）；文件下载端点直接返回 `File(...)`。服务全部带接口，由 Autofac `AsImplementedInterfaces` 自动注册；`JobManager` 在 Program.cs 显式 `AddSingleton`。

### 2.2 异步任务模型（拉取/搜索/流水线/Oracle/URL 检测共用）

- 启动端点立即返回 `{ jobId }`；后台 `Task.Run` 执行，异常捕获后记入任务。
- `JobInfo`：Id、Type、Status（Running/Succeeded/Failed）、CreatedAt/FinishedAt、Progress（最近 50 条进度日志）、Result（各功能的统计对象）、Error、Files（产物文件名列表）。
- 内存保存最近 200 个任务；**服务重启即清空**（产物文件仍在磁盘）。单机单实例使用，不做持久化——与"不需要数据库"一致。
- 产物统一写入工作目录并登记到 Job.Files，通过 `JobsController.Download` 下载。

### 2.3 工作目录与安全边界

```
{ContentRoot}/App_Data/            ← ToolWorkspace:Root，可配置绝对路径
  share_cache/{host}/{date}/{sub}/   拉取镜像（结构沿用源码，支持跨日期增量）
  reports/{jobId}/                   CSV / Markdown 分析报告
  urlcheck/{jobId}/                  检测结果 xlsx
  oracle/{jobId}/                    探测结果 txt
  sqlite/                            SqliteImport 的 .db 文件（唯一允许写入的库目录）
  uploads/{jobId}/                   上传的 xlsx / log / sql 暂存
```

- 所有**写入**路径强制落在 Root 内（`Path.GetFullPath` + 前缀校验，拒绝 `..` 逃逸）；搜索路径允许任意存在的只读目录（便于直接搜已有 share_cache）。
- Oracle 连接串只从请求体传入，不落配置、日志中脱敏（只保留 HOST/SERVICE_NAME）。
- `ForwardController` 与 `SqliteImportController` 能力较强（任意 URL / 任意 SQL），当前 `Authentication:Enabled=false` 全放行，按内网工具定位使用；计划内不改认证，风险在第 7 节明示。

### 2.4 配置（appsettings.json 新增节）

```json
"ToolWorkspace": {
  "Root": "App_Data",
  "DefaultRemoteRoot": "\\\\autosys_log.ad.shared\\AutoSys_Log\\RMSE3_Log",
  "Python": {
    "Executable": "python",
    "AnalyzeScript": ""        // 用户自行配置 _gen_report.py 绝对路径；为空则流水线跳过分析步并在结果中标注 analysisSkipped
  }
}
```

Python 调用方式与 console 版一致：`{Executable} "{AnalyzeScript}" "{csvPath}"`，脚本在 CSV 同目录 `markdownRes\` 下生成 `*_分析报告.md`；捕获 stdout/stderr 与退出码，超时 120s 杀进程。

### 2.5 依赖包（Directory.Packages.props 集中登记 + Application 引用）

| 包 | 版本（与源项目一致） | 用途 |
|---|---|---|
| EPPlus | 8.7.2 | UrlCheck 读写 xlsx（沿用源码 `SetNonCommercialPersonal` 许可） |
| Microsoft.Data.Sqlite | 9.0.0 | SqliteImport |
| Oracle.ManagedDataAccess.Core | 23.6.1 | OracleProbe |

UrlCheck 的 HttpClient 改用 `IHttpClientFactory` 命名客户端（证书忽略开关沿用源码默认 true，可配置）；Forward 用默认命名客户端。

## 3. API 明细

统一约定：POST 请求体 JSON（文件上传用 multipart）；响应 `ResultModel.Data` 内为下述对象；异步端点 Data = `{ "jobId": "..." }`。

### JobsController
| 端点 | 说明 |
|---|---|
| GET `api/Jobs/Status?id=` | 任务状态 + 进度日志 + 结果统计 + 文件列表 |
| GET `api/Jobs/List` | 最近任务列表（不含进度明细） |
| GET `api/Jobs/Download?jobId=&name=` | 下载该任务登记的产物文件（校验文件名在 Job.Files 内） |

### LogPullController
| 端点 | 参数要点 |
|---|---|
| POST `Pull` | host、date（yyyy-MM-dd）、subFolder=SEE、remoteRoot（缺省取配置）、pullExtensions=[.zip,.txt]、incremental=true、maxDegreeOfParallelism=16 → jobId |
| POST `BatchPull` | hosts[]、startDate、endDate、其余同上；远端缺失目录跳过记入 missingFolders，不中断批次 → jobId |

LocalRoot 固定为工作目录 share_cache，不接受客户端指定；结果含 每组 copied/skipped/failed/bytes/elapsed 与 localFolder。

### LogSearchController
| 端点 | 参数要点 |
|---|---|
| POST `Search` | searchPaths[]（绝对路径或相对工作目录）、searchText、useRegex=false、ignoreCase=true、scanZipFiles=true、includeNoExtension=true、fileExtensions（默认同源码）、可选 pullJobId（直接复用拉取任务的全部 localFolder）→ jobId |

结果：totalMatchCount / totalFileScanned / totalZipScanned / folderStats / elapsed + CSV 文件（格式与源码 ExportReportToFile 完全一致，保证 Python 脚本可直接消费）。

### LogPipelineController
| 端点 | 参数要点 |
|---|---|
| POST `Run` | pull{hosts,startDate,endDate,subFolder,...} + search{searchText,useRegex,...} + analyze=true → jobId |

阶段：BatchPull → Search（搜索全部拉取目录）→ 导出 CSV（命名规则沿用源码：首目录末 3 段 + 等 N 组）→ 调 Python 生成 MD。结果含各阶段统计与 csv/md 两个文件；Python 未配置或执行失败时任务仍 Succeeded，标注 analysisSkipped/analysisError。

### OracleProbeController
| 端点 | 参数要点 |
|---|---|
| POST `Run` | connectionString（必填）、tables[]（必填）、schema、keywords（默认同源码）、maxColumns=3、maxAttemptsPerTable=12、threadCount=1、sleepMsBetweenSql=1000、sampleSize=500000 → jobId |

结果：TableResult 列表（表名/#0/null/#字段组合/尝试历史/单表错误）+ TAB 分隔 txt 文件。单表异常不中断整批（沿用源码）。

### UrlCheckController
| 端点 | 参数要点 |
|---|---|
| POST `Check` | items[{name,url}]、timeoutSeconds=15、maxParallel=10、retryCount=1、retryDelayMs=1000、treatRedirectAsOk=false → jobId |
| POST `CheckExcel` | multipart：file（第1列 Name 第2列 URL，首行表头）、sheetName（空=第一个表）+ 同上选项 → jobId |

结果：total/ok/fail 统计 + 明细列表 + 结果 xlsx（列结构与源码一致：Name/Service URL/Status/HttpCode/Message/CheckedAt）。

### LogSplitController
| 端点 | 参数要点 |
|---|---|
| POST `Split` | multipart file 或 JSON { logText } → 同步返回 { recordCount, skipped, sql, sqlFile } |

逻辑与源码一致：提取 `Success:` 行的时间戳与用户 ID，生成建表 + 多行 INSERT 的 .sql（存工作目录并提供下载）。

### SqliteImportController
| 端点 | 参数要点 |
|---|---|
| POST `ExecuteSql` | dbFile（相对 sqlite/ 目录）、sql（多条自动拆分、单事务）→ { affected } |
| POST `ExecuteSqlFile` | multipart：file(.sql) + dbFile → { affected } |
| POST `Insert` | dbFile、table、columns[]、rows[][]（参数化、500 行/条分块）→ { affected } |
| POST `Scalar` | dbFile、sql → { value } |

### ForwardController（语义与 HttpClientDemo 完全一致）
| 端点 | 说明 |
|---|---|
| POST `Send` | { url, method=GET, headers{}, body, contentType=application/json } → { statusCode, responseHeaders{}, content }；URL 非法 400、目标失败 502、超时 504 |
| GET `Get?url=` | 快捷 GET 转发 |

### TextToolController
| 端点 | 说明 |
|---|---|
| POST `HtmlDecode` | { text, stripTags=true } → { decoded }（循环 HtmlDecode 至稳定，再按需正则去标签） |

## 4. 实施阶段

| 阶段 | 内容 | 改动文件 |
|---|---|---|
| **P1 基础设施 + 拉取/搜索** | 包登记与引用；ToolWorkspaceOptions；JobManager + JobsController；移植 SharePuller/SearchCode；LogPull/LogSearch 两控制器；Program.cs 装配（AddHttpClient、AddSingleton JobManager、Configure 选项） | Directory.Packages.props、Application.csproj、Tools/*、Controllers/*、Program.cs、appsettings.json |
| **P2 流水线 + Python** | LogPipelineService 编排 + Python 进程调用 + CSV/MD 产物登记下载 | Tools/Pipeline/*、LogPipelineController |
| **P3 其余六个 Controller** | OracleProbe、UrlCheck、LogSplit、SqliteImport、Forward、TextTool（各自移植 + 服务 + 控制器） | Tools/Oracle|UrlCheck|LogSplit|Sqlite|Forward|Text/*、对应 Controller |
| **P4 整体验收** | dotnet build 0 错误；启动服务按第 5 节逐项验收并记录；产出 docs/API使用说明.md 与 docs/验收记录.md | docs/* |

每阶段结束跑一次 `dotnet build` + 冒烟（swagger 200 + 本阶段端点各调一次），不通过不进入下一阶段。

## 5. 验收清单（逐项可执行，服务地址 http://localhost:19192）

> 验收夹具：从现有 `Demo\demo\MyTool\FileSearchCode\share_cache\csj-mp-ees183\2026-11-30\SEE` 复制若干 zip/txt，在工作目录构造 `fixture_remote\csj-mp-ees183\Logs\2026-11-30\SEE` 假远端（结构与真实 SMB 一致），验收不依赖 SMB 网络。真实共享拉取作为可选项由你在内网跑一次确认。

| # | 验收项 | 步骤 | 通过标准 |
|---|---|---|---|
| 1 | 编译与启动 | `dotnet build`；`dotnet run --project src/SanTask.WebApi` | 0 警告 0 错误；`/index.html` 200；10 个新 Controller 全部出现在 Swagger |
| 2 | 单组拉取 | POST LogPull/Pull（remoteRoot=fixture_remote，host/date 同夹具）→ 轮询 Jobs/Status | Succeeded；copied>0；share_cache 目录结构与远端一致、文件数一致 |
| 3 | 增量拉取 | 同参数再跑一次 | skipped=全部、copied=0，秒级完成 |
| 4 | 批量拉取容错 | BatchPull hosts 含一个不存在主机 + 日期范围含缺失日 | 任务 Succeeded；missingFolders 记录缺失组合，存在的组合正常拉取 |
| 5 | 搜索与 CSV | POST LogSearch/Search（searchPaths=夹具镜像，searchText="TCP error code 10061:"，scanZipFiles=true） | Succeeded；匹配数>0；CSV 含【汇总统计】【按文件夹统计】【匹配明细】三段，与 console 版对同一数据的结果行数一致 |
| 6 | 正则搜索 | useRegex=true，searchText="10060\|10061" | 匹配数 ≥ 精确文本搜索匹配数 |
| 7 | 一键流水线 | POST LogPipeline/Run（夹具远端 + 同关键词） | CSV 生成；配置了 AnalyzeScript 时 MD 生成且可下载；未配置时 analysisSkipped=true 且任务不失败 |
| 8 | 产物下载 | Jobs/Download 下载 csv/md | 200 且内容与磁盘文件一致；伪造 name 被拒绝 |
| 9 | Oracle 探测容错 | POST OracleProbe/Run（不可达连接串 + 2 张表） | 任务 Succeeded；每表 Error 非空、Result=null，txt 生成；连接串不出现在任何日志/结果中 |
| 10 | Oracle 真实库（可选，你执行） | 用 QA 库连接串 + 3 张小表 | 输出与 console 版同参数结果一致 |
| 11 | URL 检测 JSON | POST UrlCheck/Check：items=[本机 swagger URL, 一个必失败域名] | OK/FAIL 各 1；xlsx 列结构正确 |
| 12 | URL 检测 Excel | POST UrlCheck/CheckExcel 上传夹具 xlsx（含表头 + 2 行） | 结果 xlsx 行数=输入行数，Status/HttpCode/Message/CheckedAt 齐全 |
| 13 | 日志拆分一致性 | POST LogSplit/Split 上传 `MyTool\Log\user_log.txt` | recordCount 与现有 `user_log_output.sql` 的 VALUES 行数一致；SQL 结构相同 |
| 14 | SQLite 导入闭环 | 用 #13 的 SQL：ExecuteSqlFile 到新库 → Scalar 查 COUNT(*) | affected=recordCount；COUNT=recordCount；.db 落在 sqlite/ 目录 |
| 15 | SQLite 参数化插入 | POST Insert 2 行 → Scalar 复核 | affected=2，总数 +2 |
| 16 | HTTP 转发 | POST Forward/Send GET 本机 swagger json；POST 到 httpbin 类回显（内网可用目标）；非法 URL；不可达端口 | 依次：200 且 content 为 swagger JSON；方法/头/体透传正确；400；502 或 504 |
| 17 | HTML 解码 | POST TextTool/HtmlDecode text="&amp;lt;string&amp;gt;3&amp;lt;/string&amp;gt;" | decoded="3" |
| 18 | 路径安全 | SqliteImport dbFile="..\\..\\x.db"；Jobs/Download name 带 `..` | 均拒绝（10001），工作目录外无文件产生 |
| 19 | 任务查询 | Jobs/List、Jobs/Status | 列表含全部已跑任务；Failed 任务 Error 可读 |
| 20 | 交付文档 | docs/API使用说明.md（每端点请求/响应示例）、docs/验收记录.md（逐项结果） | 齐全，示例可直接复制执行 |

验收方式：PowerShell `Invoke-RestMethod` 逐项执行并记录实际返回；#10 真实 Oracle 与真实 SMB 两项由你在内网确认后勾选。

## 6. 交付物

1. SanTask 内全部代码（编译通过、Swagger 可见）
2. `docs/API使用说明.md`：端点清单 + 请求/响应示例 + 配置说明（含 Python 脚本配置方法）
3. `docs/验收记录.md`：第 5 节逐项验收结果

## 7. 风险与边界（已知即接受）

- **任务不持久化**：重启丢任务列表（文件保留）；单机单实例定位，不做分布式。
- **EPPlus 许可**：沿用源码 NonCommercialPersonal，商用需换许可或换库（本次不动）。
- **Oracle 真实库验证**：本机验收只覆盖容错路径，真实探测结果一致性需你用 QA 库确认（验收项 #10）。
- **Python 环境**：脚本路径与解释器由你配置；未配置时流水线自动降级，不阻塞其余功能。
- **安全面**：Forward（任意 URL）与 SqliteImport（任意 SQL）在 Authentication:Enabled=false 下无鉴权，仅限内网使用；如需暴露公网，先开启框架 JWT/Permission。
- **SearchCode 移植保真**：48KB 核心逻辑逐行保留，仅替换日志出口；以验收 #5 的 CSV 行数一致性兜底。