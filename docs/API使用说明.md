# SanTask API 使用说明

> 服务地址：`http://localhost:19192`　Swagger：`http://localhost:19192/index.html`
> 实现范围：Demo 工具集全部功能（计划见 [Demo工具转API实现计划.md](Demo工具转API实现计划.md)）

---

## 1. 通用约定

- 除下载接口外，统一返回框架 `ResultModel`：

```json
{ "resultCode": "100000", "resultMsg": "执行成功", "data": { } }
```

`resultCode = "100000"` 成功，`"10001"` 失败（`resultMsg` 为原因）。
- 路由：`api/{Controller}/{Action}`，主体为 POST + JSON；文件上传用 `multipart/form-data`。
- 当前 `Authentication:Enabled=false`（框架 Permission 策略全放行），按内网工具使用；对外暴露前请先开启 JWT。
- 长任务（拉取 / 搜索 / 流水线 / Oracle 探测 / URL 检测）统一返回 `{ "jobId": "..." }`，用 `Jobs` 接口轮询与下载产物。任务状态保存在内存（重启清空，产物文件保留在磁盘）。

### 任务轮询与下载（所有异步任务通用）

```powershell
# 轮询状态
GET http://localhost:19192/api/Jobs/Status?id=20261222_104730_54ce9b
# 任务列表（不含进度/结果明细）
GET http://localhost:19192/api/Jobs/List
# 下载该任务登记的产物
GET http://localhost:19192/api/Jobs/Download?jobId=20261222_104730_54ce9b&name=res_report_csj_mp_ees183_2026_11_30_SEE.csv
```

`data` 字段：`id`、`type`、`status`（Running / Succeeded / Failed）、`createdAt`、`finishedAt`、`result`（各功能结果对象）、`error`、`files`（可下载文件名）、`progress`（最近 50 条进度日志）。

PowerShell 提交 JSON 示例：

```powershell
$body = @{ host='csj-mp-ees183'; date='2026-11-30' } | ConvertTo-Json
Invoke-RestMethod -Method Post -Uri "http://localhost:19192/api/LogPull/Pull" `
  -ContentType "application/json" -Body $body
```

---

## 2. 配置（appsettings.json）

```json
"ToolWorkspace": {
  "Root": "App_Data",
  "DefaultRemoteRoot": "\\\\autosys_log.ad.shared\\AutoSys_Log\\RMSE3_Log",
  "Python": {
    "Executable": "python",
    "AnalyzeScript": "",
    "TimeoutSeconds": 120
  }
}
```

| 配置 | 说明 |
|---|---|
| `Root` | 工作区根目录；相对路径基于 WebApi 的 ContentRoot（`dotnet run` 时为 `src/SanTask.WebApi/App_Data`，发布后为程序目录下 `App_Data`） |
| `DefaultRemoteRoot` | 拉取/流水线请求未传 `remoteRoot` 时的默认 SMB 根目录 |
| `Python:Executable` | Python 命令或绝对路径，默认 `python` |
| `Python:AnalyzeScript` | `_gen_report.py` 的绝对路径，**由使用者自行配置**；留空则流水线跳过分析步（`analysisSkipped=true`），其余功能不受影响 |
| `Python:TimeoutSeconds` | 脚本超时，默认 120 秒 |

也可用环境变量覆盖，例如：

```powershell
$env:ToolWorkspace__Python__AnalyzeScript='C:\Achong\M\Project\GitHub\Demo\demo\MyTool\FileSearchCode\AnalyzeCSVresults\_gen_report.py'
```

工作区目录结构（均在 `Root` 下，所有写入被限制在此范围内）：

```
App_Data/
  share_cache/{host}/{date}/{sub}/     拉取镜像（结构同远端，支持增量）
  reports/{jobId}/                     CSV 报告、markdownRes/*_分析报告.md
  urlcheck/{jobId}/                    URL 检测结果 xlsx
  oracle/{jobId}/                      唯一索引探测结果 txt
  sqlite/                              SqliteImport 的 .db 文件（唯一允许写入的库目录）
  uploads/{guid}/                      上传暂存（任务读取后自动清理）
  split/                               日志拆分生成的 .sql
```

---

## 3. 接口明细

### 3.1 Jobs（任务查询与产物下载）

| 方法 | 路径 | 说明 |
|---|---|---|
| GET | `/api/Jobs/Status?id={jobId}` | 任务状态 + 进度 + 结果 + 文件列表 |
| GET | `/api/Jobs/List` | 最近任务列表 |
| GET | `/api/Jobs/Download?jobId={jobId}&name={fileName}` | 下载产物；`name` 只认该任务登记过的文件名，带路径/`..` 返回 404 + `resultCode=10001` |

### 3.2 LogPull（SMB 共享日志拉取，异步）

**单组 `POST /api/LogPull/Pull`**

```json
{
  "host": "csj-mp-ees183",
  "date": "2026-11-30",
  "subFolder": "SEE",
  "remoteRoot": "\\\\autosys_log.ad.shared\\AutoSys_Log\\RMSE3_Log",
  "pullExtensions": [".zip", ".txt"],
  "recursive": true,
  "incremental": true,
  "maxDegreeOfParallelism": 16,
  "enableConsoleLog": true
}
```

- `remoteRoot` 可省略（用配置默认值）；`LocalRoot` 固定为 `share_cache`，不接受客户端指定。
- 远端路径规则：`{remoteRoot}\{host}\Logs\{date}\{subFolder}`；本地镜像：`share_cache\{host}\{date}\{subFolder}`。
- `result` 为 `PullResult`：`remoteFolder`、`localFolder`、`totalFiles`、`copiedFiles`、`skippedFiles`、`failedFiles`、`copiedBytes`、`elapsed`。

**批量 `POST /api/LogPull/BatchPull`**

```json
{
  "hosts": ["csj-mp-ees183", "csj-mp-ees999"],
  "startDate": "2026-11-29",
  "endDate": "2026-11-30",
  "subFolder": "SEE",
  "incremental": true,
  "maxDegreeOfParallelism": 16
}
```

- 远端缺失的 `(host, date)` 目录会跳过并记入 `result.missingFolders`，不中断批次。
- `result` 为 `BatchPullResult`：`pulls`（每个成功组合的 `PullResult`）、`missingFolders`、`totalFiles`、`copiedFiles`、`skippedFiles`、`failedFiles`、`copiedBytes`、`elapsed`。

### 3.3 LogSearch（本地日志搜索 + CSV，异步）

`POST /api/LogSearch/Search`

```json
{
  "searchPaths": ["App_Data\\share_cache\\csj-mp-ees183\\2026-11-30\\SEE"],
  "pullJobId": "",
  "searchText": "TCP error code 10061:",
  "ignoreCase": true,
  "useRegex": false,
  "scanZipFiles": true,
  "includeNoExtension": true,
  "includeNumericExtensions": true,
  "scanAllUnknownAsText": true,
  "fileExtensions": [".txt", ".xml", ".log", ".config", ".json", ".csv"],
  "zipExtensions": [".zip"],
  "enableConsoleLog": true
}
```

- 路径解析：绝对路径原样使用；相对路径基于工作区 `Root`。
- 可用 `pullJobId` 直接复用某次拉取任务（单组或批量）的全部本地目录，无需手写 `searchPaths`。
- `result`：`totalMatchCount`、`totalFileScanned`、`totalZipScanned`、`elapsedSeconds`、`folderStats`、`searchPaths`、`csvFile`。
- CSV 格式与 Demo `SearchCode.ExportReportToFile` 完全一致（含【汇总统计】【按单个文件统计】【按文件夹统计】【匹配明细】），可直接交给 `_gen_report.py`。文件名规则沿用原 Program：`res_report_{首目录末3段}[_等N组].csv`。

### 3.4 LogPipeline（拉取 → 搜索 → CSV → Python 分析，异步）

`POST /api/LogPipeline/Run`

```json
{
  "pull": {
    "hosts": ["csj-mp-ees183"],
    "startDate": "2026-11-30",
    "endDate": "2026-11-30",
    "subFolder": "SEE",
    "remoteRoot": "\\\\autosys_log.ad.shared\\AutoSys_Log\\RMSE3_Log",
    "incremental": true,
    "maxDegreeOfParallelism": 16
  },
  "search": {
    "searchText": "TCP error code 10061:",
    "ignoreCase": true,
    "useRegex": false,
    "scanZipFiles": true
  },
  "analyze": true
}
```

- 搜索统一针对拉取成功的全部目录（`search.searchPaths` / `pullJobId` 被忽略）。
- `result`：`pull`（`BatchPullResult`）、`search`（`LogSearchJobResult`）、`csvFile`、`analysisFile`、`analysisSkipped`、`analysisError`、`analysisExitCode`、`analysisOutput`。
- Python 调用：`{Executable} "{AnalyzeScript}" "{csvPath}"`，自动预建 `markdownRes` 目录；默认读取脚本输出 `markdownRes\{csv基名}_分析报告.md` 并登记为可下载产物。
- 未配置 `AnalyzeScript`：`analysisSkipped=true`，任务仍 `Succeeded`。脚本不存在/执行失败/超时：任务仍 `Succeeded`，原因写入 `analysisError`。

### 3.5 OracleProbe（Oracle 无主键表唯一索引探测，异步）

`POST /api/OracleProbe/Run`

```json
{
  "connectionString": "Data Source=(DESCRIPTION=(ADDRESS=(PROTOCOL=TCP)(HOST=host)(PORT=1521))(CONNECT_DATA=(SERVICE_NAME=svc)));User Id=user;Password=pwd;",
  "tables": ["EES_TMS_INFO_HIST", "EES_RMS_RECIPE_HIST"],
  "schema": "",
  "keywords": ["TIME_STAMP", "TIME", "LOT_ID", "LOTID", "MAG_ID", "MAGID"],
  "maxColumns": 3,
  "maxAttemptsPerTable": 12,
  "threadCount": 1,
  "sleepMsBetweenSql": 1000,
  "sampleSize": 500000,
  "enableConsoleLog": true
}
```

- 连接串只从请求传入，不写配置；日志与结果的错误信息中 `Password/Pwd` 值会脱敏为 `***`。
- 单表异常不中断整批。`result`：`tableCount`、`tables[]`（`table`、`result`、`history`、`error`）、`resultFile`（TAB 分隔 txt）。
- 结果语义沿用源码：`#字段组合` 命中唯一 / `#0` 空表 / `null` 无唯一组合 / `#null` 验证 SQL 失败。

### 3.6 UrlCheck（URL 批量可用性检测，异步）

**JSON `POST /api/UrlCheck/Check`**

```json
{
  "items": [
    { "name": "SanTask Swagger", "url": "http://localhost:19192/index.html" },
    { "name": "Unreachable", "url": "http://127.0.0.1:1/nope" }
  ],
  "timeoutSeconds": 15,
  "maxParallel": 10,
  "retryCount": 1,
  "retryDelayMs": 1000,
  "treatRedirectAsOk": false,
  "ignoreCertificateErrors": true
}
```

**Excel 上传 `POST /api/UrlCheck/CheckExcel`（multipart/form-data）**

| 表单字段 | 说明 |
|---|---|
| `file` | xlsx 文件；第 1 列 Name、第 2 列 Service URL、首行表头 |
| `sheetName` | 工作表名，留空使用第一个工作表 |
| `timeoutSeconds` / `maxParallel` / `retryCount` / `retryDelayMs` / `treatRedirectAsOk` / `ignoreCertificateErrors` | 可选，同 JSON 参数 |

- `result`：`total`、`ok`、`fail`、`outputFile`、`items[]`（`name`、`url`、`status`、`code`、`message`、`checkedAt`）。
- 结果 xlsx 列：Name / Service URL / Status / HttpCode / Message / CheckedAt。
- `ignoreCertificateErrors=true`（默认，沿用源码忽略自签证书）使用命名客户端 `UrlCheck`；`false` 使用严格校验客户端 `UrlCheckStrict`。

### 3.7 LogSplit（日志提取 Success 记录生成 SQL，同步）

**JSON `POST /api/LogSplit/Split`**

```json
{ "logText": "2026-07-24 00:17:04,486 INFO Success: 1000299532\n...", "fileName": "user_log" }
```

**文件上传 `POST /api/LogSplit/SplitFile`（multipart/form-data）**：字段 `file`。

- 逻辑与源码一致：提取含 `Success:` 的行的时间戳与用户 ID，生成 `CREATE TABLE user_operation_log` + 多行 `INSERT`。
- `result`：`recordCount`、`skipped`、`sql`（SQL 全文）、`sqlFile`（落盘到 `split\{时间戳}_{文件名}_output.sql` 的绝对路径）。
- 未提取到有效数据返回 `resultCode=10001`。

### 3.8 SqliteImport（SQLite 导入/查询，同步）

`dbFile` 只能是 `sqlite/` 目录下的相对文件名（如 `test_import.db`），自动创建；绝对路径或 `..` 逃逸返回 `10001`。

| 方法 | 路径 | 请求 | 返回 data |
|---|---|---|---|
| POST | `/api/SqliteImport/ExecuteSql` | `{ "dbFile": "test.db", "sql": "多条SQL用分号分隔" }` | `{ affected, dbFile }` |
| POST | `/api/SqliteImport/ExecuteSqlFile` | multipart：`file`(.sql) + `dbFile` | `{ affected, dbFile }` |
| POST | `/api/SqliteImport/Insert` | `{ "dbFile":"test.db", "table":"user_operation_log", "columns":["time","userid"], "rows":[["2026-12-22 10:00:00,000","1001"],["...","1002"]], "rowsPerStatement":500 }` | `{ affected, dbFile }` |
| POST | `/api/SqliteImport/Scalar` | `{ "dbFile": "test.db", "sql": "SELECT COUNT(*) FROM user_operation_log" }` | `{ value }` |

- `ExecuteSql` / `ExecuteSqlFile`：自动按语句拆分（正确跳过字符串/注释内分号），同一事务执行，避免 SQLite 单条命令 100 万字符上限。
- `Insert`：参数化 + 每 500 行分块；`rows` 支持字符串/数字/布尔/null。

### 3.9 Forward（HTTP 转发，同步，语义同 Demo HttpClientDemo）

**`POST /api/Forward/Send`**

```json
{
  "url": "http://127.0.0.1:19200/echo",
  "method": "POST",
  "headers": { "X-Custom": "hello123", "Content-Type": "application/json" },
  "body": "{\"hello\":\"world\"}",
  "contentType": "application/json"
}
```

- 成功 HTTP 200：`data = { statusCode, responseHeaders, content }`。
- URL 非法：HTTP 400 + `resultCode=10001`；目标失败：HTTP 502；超时：HTTP 504。
- `GET /api/Forward/Get?url=...` 为 GET 快捷方式。
- `Headers` 中的 `Content-Type` 会提升为请求体内容头；GET/HEAD 不发送 body。

### 3.10 TextTool（HTML 实体解码，同步）

`POST /api/TextTool/HtmlDecode`

```json
{ "text": "&amp;lt;string&amp;gt;3&amp;lt;/string&amp;gt;", "stripTags": true }
```

返回 `{ "decoded": "3" }`（`stripTags=false` 时为 `<string>3</string>`）。循环 `HtmlDecode` 至稳定，再按 `</?[A-Za-z][^<>]*>` 去标签。

---

## 4. 既有接口

`OrderDemoController`（`/api/OrderDemo/Get|Post|Put|Delete`）与 `IntegrationEventsController` 是框架模板自带示例，本次未改动。

---

## 5. 快速冒烟（PowerShell）

```powershell
$base = 'http://localhost:19192'
# 健康检查
(Invoke-WebRequest "$base/index.html" -UseBasicParsing).StatusCode   # 200
# 工具测试
(Invoke-RestMethod "$base/api/Jobs/List").data.Count
```

## 6. 已知边界

- 任务列表/进度只在内存中，服务重启丢失；产物文件仍在 `App_Data` 下。
- EPPlus 沿用源码 `SetNonCommercialPersonal("achong")` 许可，商用需另行授权或替换库。
- Forward 与 SqliteImport 能力较强且当前无鉴权，仅限内网/可信环境。

## 7. 日志

工具模块统一使用 CoreFrame 内置 `LogHelper` 落盘（与模板 `IntegrationEventsController` 相同机制），通过 `SanTask.Application/Tools/Common/ToolLog.cs` 薄封装写入。

- 路径规则：`{程序目录}\log\{yyyy-MM-dd}\{模块名}_{yyyyMMdd}.txt`，UTF-8、追加写、可边跑边看。
- `dotnet run` 时程序目录为编译输出目录，实际位于 `src\SanTask.WebApi\bin\Debug\net9.0\log\`；发布后位于 exe 同级 `log\`。
- 模块名与内容：
  - 异步工具（`LogPull` / `LogSearch` / `LogPipeline` / `OracleProbe` / `UrlCheck`）：每条进度记录带 jobId 作为方法名，如 `LogPull_20261222.txt` 中 `20261222_104027_e62335`；任务失败写入完整异常堆栈。
  - 同步工具（`LogSplit` / `SqliteImport` / `TextTool` / `Forward`）与模板订单服务（`OrderDemo`）：入口结果与异常分别写入对应模块文件；`SqliteImport` 的 SQL 只记录前 500 字符。
- 全量 catch 覆盖：项目内所有业务 catch 均已接入日志（请求参数校验失败写 `ToolLog.Error`，清理/回滚/编码回退/kill 失败等预期兜底写 `ToolLog.Info`；仅 `ToolLog` 自身的兜底 catch 保持静默以防递归）。
- 按任务检索：在当天目录下搜索 jobId 即可。
- 脱敏：所有错误日志写入前统一将 `Password=xxx` / `Pwd=xxx` 替换为 `***`；Oracle 另有原有 Scrub 双保险；Forward 请求体不写入日志。
- 日志写盘失败不会影响业务返回；内存 Progress（最近 50 条）与 `/api/Jobs/Status` 行为保持不变。