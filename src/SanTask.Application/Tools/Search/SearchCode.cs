using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using SanTask.Application.Tools.Common;

namespace SanTask.Application.Tools.Search;

/// <summary>表示一条文本匹配记录</summary>
public class MatchRecord
{
    public string FilePath { get; set; }
    public int LineNumber { get; set; }
    public string LineContent { get; set; }
    public bool IsInsideZip { get; set; }
    public string ZipPath { get; set; }
    public string EntryName { get; set; }
}

/// <summary>单个文件夹维度的统计数据</summary>
public class FolderStat
{
    public string FolderPath { get; set; }
    public int MatchCount { get; set; }
    public int FileCount { get; set; }
}

/// <summary>一次完整搜索操作的结果汇总</summary>
public class SearchResult
{
    public List<MatchRecord> Matches { get; set; } = new();
    public List<FolderStat> FolderStats { get; set; } = new();
    public int TotalMatchCount { get; set; }
    public int TotalFileScanned { get; set; }
    public int TotalZipScanned { get; set; }
    public TimeSpan ElapsedTime { get; set; }
}

/// <summary>搜索任务的配置参数</summary>
public class SearchOptions
{
    public List<string> SearchPaths { get; set; } = new();
    public List<string> SearchFolders { get; set; } = new();
    public string SearchText { get; set; }
    public bool IgnoreCase { get; set; } = true;
    public bool UseRegex { get; set; } = false;
    public List<string> FileExtensions { get; set; } = new() { ".txt", ".xml", ".log", ".config", ".json", ".csv" };
    public bool IncludeNoExtension { get; set; } = true;
    public bool IncludeNumericExtensions { get; set; } = true;
    public bool ScanAllUnknownAsText { get; set; } = true;
    public bool ScanZipFiles { get; set; } = true;
    public List<string> ZipExtensions { get; set; } = new() { ".zip" };
    public Encoding TextEncoding { get; set; } = null;
    public bool EnableConsoleLog { get; set; } = false;
}

/// <summary>
/// 提供文件及压缩包内文本搜索、统计、报告输出功能的核心服务类
/// （移植自 Demo MyTool.FileSearchCode.SearchCode，逻辑保持一致，仅把 Console 输出改为回调）。
/// 每个任务 new 一个实例（内部有 _currentOptions 运行期状态）。
/// </summary>
public class SearchCode
{
    private readonly Action<string> _log;
    private readonly Action<string> _logError;
    private SearchOptions _currentOptions = null;

    public SearchCode(Action<string> log, Action<string> logError)
    {
        _log = log;
        _logError = logError;
    }

    public SearchResult Search(SearchOptions options)
    {
        if (options == null)
            throw new ArgumentNullException(nameof(options));

        _currentOptions = options;

        var allPaths = new List<string>();
        if (options.SearchPaths != null) allPaths.AddRange(options.SearchPaths);
        if (options.SearchFolders != null) allPaths.AddRange(options.SearchFolders);
        allPaths = allPaths.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        if (allPaths.Count == 0)
            throw new ArgumentException("至少需要指定一个搜索路径（SearchPaths 或 SearchFolders）", nameof(options.SearchPaths));
        if (string.IsNullOrWhiteSpace(options.SearchText))
            throw new ArgumentException("搜索文本不能为空", nameof(options.SearchText));

        var result = new SearchResult();
        var watch = System.Diagnostics.Stopwatch.StartNew();

        var folderMatchMap = new Dictionary<string, int>();
        var folderFileMap = new Dictionary<string, int>();

        int dirCount = allPaths.Count(p => Directory.Exists(p));
        int fileCount = allPaths.Count(p => File.Exists(p));

        Log($"[任务启动] 开始搜索，共 {allPaths.Count} 个输入路径（文件夹 {dirCount} 个，文件 {fileCount} 个，无效 {allPaths.Count - dirCount - fileCount} 个）", true);
        Log($"[搜索条件] 文本=\"{options.SearchText}\"，忽略大小写={options.IgnoreCase}，正则={options.UseRegex}，扫描压缩包={options.ScanZipFiles}");

        foreach (var path in allPaths)
        {
            if (Directory.Exists(path))
            {
                Log($"[扫描目录] {path}");
                ScanFolder(path, path, options, result, folderMatchMap, folderFileMap);
            }
            else if (File.Exists(path))
            {
                Log($"[扫描文件] {path}");
                string rootFolder = Path.GetDirectoryName(path) ?? path;
                ProcessFile(rootFolder, path, options, result, folderMatchMap, folderFileMap);
            }
            else
            {
                Log($"[警告] 路径不存在（既不是文件夹也不是文件），已跳过: {path}");
            }
        }

        foreach (var kvp in folderMatchMap)
        {
            result.FolderStats.Add(new FolderStat
            {
                FolderPath = kvp.Key,
                MatchCount = kvp.Value,
                FileCount = folderFileMap.ContainsKey(kvp.Key) ? folderFileMap[kvp.Key] : 0
            });
        }

        result.TotalMatchCount = result.Matches.Count;

        watch.Stop();
        result.ElapsedTime = watch.Elapsed;

        Log($"[任务完成] 匹配总数={result.TotalMatchCount}，扫描文件={result.TotalFileScanned}，压缩包={result.TotalZipScanned}，耗时={result.ElapsedTime.TotalSeconds:F2}s", true);

        return result;
    }

    private void ScanFolder(string rootFolder, string currentFolder, SearchOptions options,
        SearchResult result, Dictionary<string, int> folderMatchMap, Dictionary<string, int> folderFileMap)
    {
        try
        {
            string[] files = Directory.GetFiles(currentFolder);
            Log($"    [进入文件夹] {currentFolder}，包含 {files.Length} 个文件");

            foreach (var file in files)
            {
                ProcessFile(rootFolder, file, options, result, folderMatchMap, folderFileMap);
            }

            string[] subDirs = Directory.GetDirectories(currentFolder);
            foreach (var dir in subDirs)
            {
                ScanFolder(rootFolder, dir, options, result, folderMatchMap, folderFileMap);
            }
        }
        catch (Exception ex)
        {
            LogError($"扫描文件夹出错 [{currentFolder}]: {ex.Message}");
        }
    }

    private void ProcessFile(string rootFolder, string filePath, SearchOptions options,
        SearchResult result, Dictionary<string, int> folderMatchMap, Dictionary<string, int> folderFileMap)
    {
        string ext = Path.GetExtension(filePath).ToLowerInvariant();
        string folder = Path.GetDirectoryName(filePath);
        string fileName = Path.GetFileName(filePath);

        bool isZip = options.ScanZipFiles && options.ZipExtensions != null && options.ZipExtensions.Contains(ext);

        if (isZip)
        {
            result.TotalZipScanned++;
            Log($"      [处理压缩包] {fileName}");
            ProcessZipFile(rootFolder, filePath, options, result, folderMatchMap, folderFileMap);
            return;
        }

        bool isTextFile = IsTextFileByExtension(fileName, options, out string skipReason);
        if (isTextFile)
        {
            result.TotalFileScanned++;
            IncrementDict(folderFileMap, folder, 1);

            int matchCount = SearchInTextFile(filePath, options, result, isInsideZip: false, zipPath: null, entryName: null);
            if (matchCount > 0)
            {
                Log($"        [!] 发现 {matchCount} 处匹配 -> {fileName}");
                IncrementDict(folderMatchMap, folder, matchCount);
            }
        }
        else
        {
            Log($"        [跳过] {fileName}  原因: {skipReason ?? "未识别的类型"}");
        }
    }

    private void ProcessZipFile(string rootFolder, string zipPath, SearchOptions options,
        SearchResult result, Dictionary<string, int> folderMatchMap, Dictionary<string, int> folderFileMap)
    {
        string folder = Path.GetDirectoryName(zipPath);
        int skippedEntries = 0;

        try
        {
            using (var archive = ZipFile.OpenRead(zipPath))
            {
                int totalEntries = archive.Entries.Count;
                int processedEntries = 0;

                foreach (var entry in archive.Entries)
                {
                    if (entry.Length == 0)
                        continue;

                    bool isTextEntry = IsTextFileByExtension(entry.Name, options, out string skipReason);
                    if (!isTextEntry)
                    {
                        skippedEntries++;
                        continue;
                    }

                    processedEntries++;
                    result.TotalFileScanned++;
                    IncrementDict(folderFileMap, folder, 1);

                    int matchCount = SearchInZipEntry(zipPath, entry, options, result);
                    if (matchCount > 0)
                    {
                        IncrementDict(folderMatchMap, folder, matchCount);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            LogError($"解析压缩包出错 [{zipPath}]: {ex.Message}");
        }
    }

    private int SearchInTextFile(string filePath, SearchOptions options, SearchResult result,
        bool isInsideZip, string zipPath, string entryName)
    {
        int count = 0;
        try
        {
            IEnumerable<string> lines;
            if (options.TextEncoding != null)
            {
                lines = File.ReadLines(filePath, options.TextEncoding);
            }
            else
            {
                lines = ReadLinesWithAutoEncoding(filePath);
            }

            count = ProcessLines(lines, filePath, options, result, isInsideZip, zipPath, entryName);
        }
        catch (Exception ex)
        {
            LogError($"读取文件出错 [{filePath}]: {ex.Message}");
        }
        return count;
    }

    private int SearchInZipEntry(string zipPath, ZipArchiveEntry entry, SearchOptions options, SearchResult result)
    {
        int count = 0;
        try
        {
            using (var stream = entry.Open())
            using (var reader = new StreamReader(stream, GetEncoding(options.TextEncoding)))
            {
                var lines = new List<string>();
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    lines.Add(line);
                }
                count = ProcessLines(lines, zipPath, options, result, isInsideZip: true, zipPath: zipPath, entryName: entry.FullName);
            }
        }
        catch (Exception ex)
        {
            LogError($"读取压缩包条目出错 [{zipPath}!{entry.FullName}]: {ex.Message}");
        }
        return count;
    }

    private int ProcessLines(IEnumerable<string> lines, string displayPath, SearchOptions options,
        SearchResult result, bool isInsideZip, string zipPath, string entryName)
    {
        int count = 0;
        int lineNumber = 0;

        Func<string, bool> matcher;
        if (options.UseRegex)
        {
            var regexOptions = options.IgnoreCase ? RegexOptions.IgnoreCase : RegexOptions.None;
            var regex = new Regex(options.SearchText, regexOptions);
            matcher = (text) => regex.IsMatch(text);
        }
        else
        {
            var comparison = options.IgnoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            matcher = (text) => text.IndexOf(options.SearchText, comparison) >= 0;
        }

        foreach (var line in lines)
        {
            lineNumber++;
            if (line != null && matcher(line))
            {
                count++;
                result.Matches.Add(new MatchRecord
                {
                    FilePath = isInsideZip ? zipPath : displayPath,
                    LineNumber = lineNumber,
                    LineContent = line,
                    IsInsideZip = isInsideZip,
                    ZipPath = zipPath,
                    EntryName = entryName
                });
            }
        }

        return count;
    }

    private IEnumerable<string> ReadLinesWithAutoEncoding(string filePath)
    {
        var encoding = DetectEncoding(filePath);
        return File.ReadLines(filePath, encoding);
    }

    private Encoding DetectEncoding(string filePath)
    {
        try
        {
            byte[] buffer = new byte[4];
            using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read))
            {
                int read = fs.Read(buffer, 0, 4);
                if (read >= 3 && buffer[0] == 0xEF && buffer[1] == 0xBB && buffer[2] == 0xBF)
                    return Encoding.UTF8;
                if (read >= 2 && buffer[0] == 0xFF && buffer[1] == 0xFE)
                    return Encoding.Unicode;
                if (read >= 2 && buffer[0] == 0xFE && buffer[1] == 0xFF)
                    return Encoding.BigEndianUnicode;
            }
        }
        catch (Exception ex)
        {
            // 检测失败时回退到默认编码，仅记录轻量日志
            ToolLog.Info("LogSearch", "DetectEncoding", $"{filePath}: {ex.Message}");
        }
        return Encoding.UTF8;
    }

    private Encoding GetEncoding(Encoding preferred)
    {
        return preferred ?? Encoding.UTF8;
    }

    private void IncrementDict(Dictionary<string, int> dict, string key, int amount)
    {
        if (dict.ContainsKey(key))
            dict[key] += amount;
        else
            dict[key] = amount;
    }

    private static readonly HashSet<string> BinaryExtensionBlacklist = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".pdb", ".bin", ".obj", ".o", ".a", ".lib", ".so", ".dylib",
        ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".tiff", ".ico", ".webp", ".svg",
        ".mp3", ".mp4", ".avi", ".mov", ".wav", ".flv", ".mkv", ".wmv", ".zip", ".7z", ".rar", ".tar", ".gz", ".bz2",
        ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".rtf",
        ".class", ".jar", ".war", ".ear", ".pyc", ".pyo",
        ".msi", ".cab", ".iso", ".img", ".dmg",
        ".sys", ".drv", ".sfx", ".suo", ".user", ".nupkg", ".snupkg"
    };

    private bool IsTextFileByExtension(string fileName, SearchOptions options, out string skipReason)
    {
        skipReason = null;
        string ext = Path.GetExtension(fileName ?? string.Empty).ToLowerInvariant();
        bool hasExt = !string.IsNullOrEmpty(ext);

        if (hasExt && BinaryExtensionBlacklist.Contains(ext))
        {
            skipReason = $"二进制扩展名黑名单 [{ext}]";
            return false;
        }

        if (hasExt && options.FileExtensions != null && options.FileExtensions.Contains(ext))
            return true;

        if (!hasExt)
        {
            if (options.IncludeNoExtension)
                return true;
            skipReason = "无扩展名，且 IncludeNoExtension=false";
            return false;
        }

        string extWithoutDot = ext.Substring(1);
        if (extWithoutDot.Length > 0 && extWithoutDot.All(c => char.IsDigit(c)))
        {
            if (options.IncludeNumericExtensions)
                return true;
            skipReason = $"纯数字扩展名 [{ext}]，且 IncludeNumericExtensions=false";
            return false;
        }

        if (options.ScanAllUnknownAsText)
            return true;

        skipReason = $"未知扩展名 [{ext}]，且 ScanAllUnknownAsText=false";
        return false;
    }

    /// <summary>将搜索结果格式化为可读报告（输出到任务进度回调）</summary>
    public void PrintReport(SearchResult result, SearchOptions options)
    {
        if (options != null) _currentOptions = options;
        var sb = new StringBuilder();

        var allPaths = new List<string>();
        if (options.SearchPaths != null) allPaths.AddRange(options.SearchPaths);
        if (options.SearchFolders != null) allPaths.AddRange(options.SearchFolders);
        allPaths = allPaths.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        sb.AppendLine(new string('=', 80));
        sb.AppendLine("搜索报告");
        sb.AppendLine(new string('=', 80));
        sb.AppendLine($"搜索文本: {options.SearchText}");
        sb.AppendLine($"忽略大小写: {options.IgnoreCase}");
        sb.AppendLine($"使用正则: {options.UseRegex}");
        sb.AppendLine($"扫描路径({allPaths.Count}项，文件夹/文件混合):");
        foreach (var p in allPaths)
        {
            string kind = Directory.Exists(p) ? "[目录]" : File.Exists(p) ? "[文件]" : "[无效]";
            sb.AppendLine($"  {kind} {p}");
        }
        sb.AppendLine(new string('-', 80));

        sb.AppendLine("【汇总统计】");
        sb.AppendLine($"  匹配总次数: {result.TotalMatchCount}");
        sb.AppendLine($"  扫描文件数: {result.TotalFileScanned}");
        sb.AppendLine($"  扫描压缩包: {result.TotalZipScanned}");
        sb.AppendLine($"  匹配文件数: {result.Matches.Select(m => m.IsInsideZip ? m.ZipPath + "!" + m.EntryName : m.FilePath).Distinct().Count()}");
        sb.AppendLine($"  耗时: {result.ElapsedTime.TotalSeconds:F2} 秒");
        sb.AppendLine(new string('-', 80));
        sb.AppendLine("【匹配明细】");

        int idx = 0;
        foreach (var match in result.Matches)
        {
            idx++;
            string pos = match.IsInsideZip ? "[压缩包]" : "[文件]";
            string realName = match.IsInsideZip
                ? $"{Path.GetFileName(match.ZipPath)}!{match.EntryName}"
                : match.FilePath;
            sb.AppendLine($"{idx,-5} {match.LineNumber,-10} {pos,-10} {realName}");
            if (!string.IsNullOrEmpty(match.LineContent))
            {
                sb.AppendLine($"      内容: {match.LineContent.Trim()}");
            }
        }
        sb.AppendLine(new string('=', 80));

        _log?.Invoke(sb.ToString());
    }

    /// <summary>将搜索结果导出为CSV格式文件（带UTF-8 BOM）</summary>
    public string ExportReportToFile(SearchResult result, SearchOptions options, string outputPath)
    {
        if (options != null) _currentOptions = options;
        var sb = new StringBuilder();

        var allPaths = new List<string>();
        if (options.SearchPaths != null) allPaths.AddRange(options.SearchPaths);
        if (options.SearchFolders != null) allPaths.AddRange(options.SearchFolders);
        allPaths = allPaths.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        sb.AppendLine("搜索报告");
        sb.AppendLine($"生成时间: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"搜索文本: {options.SearchText}");
        sb.AppendLine($"扫描路径(共{allPaths.Count}项，文件夹/文件混合):");
        foreach (var p in allPaths)
        {
            string kind = Directory.Exists(p) ? "[目录]" : File.Exists(p) ? "[文件]" : "[无效]";
            sb.AppendLine($"  {kind} {p}");
        }
        sb.AppendLine();

        sb.AppendLine("【汇总统计】");
        sb.AppendLine($"匹配总次数, {result.TotalMatchCount}");
        sb.AppendLine($"扫描文件数, {result.TotalFileScanned}");
        sb.AppendLine($"扫描压缩包, {result.TotalZipScanned}");
        sb.AppendLine($"匹配到的独立文件数, {result.Matches.Select(m => m.IsInsideZip ? m.ZipPath + "!" + m.EntryName : m.FilePath).Distinct().Count()}");
        sb.AppendLine($"耗时(秒), {result.ElapsedTime.TotalSeconds:F2}");
        sb.AppendLine();

        var fileStatCsv = result.Matches
            .GroupBy(m => m.IsInsideZip
                ? $"{Path.GetFileName(m.ZipPath)}!{m.EntryName}"
                : m.FilePath)
            .Select(g => new
            {
                DisplayName = g.Key,
                Count = g.Count(),
                IsZip = g.First().IsInsideZip,
                EntryName = g.First().IsInsideZip ? g.First().EntryName : null,
                ZipPath = g.First().IsInsideZip ? g.First().ZipPath : null,
                PlainPath = g.First().IsInsideZip ? null : g.First().FilePath
            })
            .OrderByDescending(x => x.Count)
            .ToList();

        sb.AppendLine("【按单个文件统计】");
        sb.AppendLine($"匹配总次数,{result.TotalMatchCount},,,命中文件总数,{fileStatCsv.Count}");
        sb.AppendLine("序号,匹配数,位置,真实文件名,压缩包路径,压缩包内条目,普通文件路径");
        int fIdxCsv = 0;
        foreach (var fs in fileStatCsv)
        {
            fIdxCsv++;
            string pos = fs.IsZip ? "[压缩包]" : "[文件]";
            sb.AppendLine($"{fIdxCsv},{fs.Count},{pos},{EscapeCsv(fs.DisplayName)},{EscapeCsv(fs.ZipPath)},{EscapeCsv(fs.EntryName)},{EscapeCsv(fs.PlainPath)}");
        }
        sb.AppendLine();

        sb.AppendLine("【按文件夹统计】");
        sb.AppendLine("文件夹路径,匹配数,文件数");
        foreach (var stat in result.FolderStats)
        {
            sb.AppendLine($"{EscapeCsv(stat.FolderPath)},{stat.MatchCount},{stat.FileCount}");
        }
        sb.AppendLine();

        sb.AppendLine("【匹配明细】");
        sb.AppendLine("序号,匹配行号,位置,真实文件名,文件完整路径,压缩包路径,压缩包条目,行内容");
        int idx = 0;
        foreach (var match in result.Matches)
        {
            idx++;
            string pos = match.IsInsideZip ? "[压缩包]" : "[文件]";
            string realName = match.IsInsideZip
                ? $"{Path.GetFileName(match.ZipPath)}!{match.EntryName}"
                : match.FilePath;
            string fullPath = match.IsInsideZip ? $"{match.ZipPath}!{match.EntryName}" : match.FilePath;
            sb.AppendLine($"{idx},{match.LineNumber},{pos},{EscapeCsv(realName)},{EscapeCsv(fullPath)},{EscapeCsv(match.ZipPath)},{EscapeCsv(match.EntryName)},{EscapeCsv(match.LineContent)}");
        }

        string csvContent = sb.ToString();
        bool saved = false;
        string actualSavePath = outputPath;
        int retries = 3;
        for (int i = 0; i < retries && !saved; i++)
        {
            try
            {
                File.WriteAllText(actualSavePath, csvContent, new UTF8Encoding(true));
                saved = true;
            }
            catch (IOException) when (i < retries - 1)
            {
                string dir = Path.GetDirectoryName(actualSavePath) ?? ".";
                string name = Path.GetFileNameWithoutExtension(outputPath);
                string ext = Path.GetExtension(outputPath);
                actualSavePath = Path.Combine(dir, $"{name}_{DateTime.Now:yyyyMMdd_HHmmss}{ext}");
                Log($"[导出CSV] 文件占用，改名重试: {Path.GetFileName(actualSavePath)}", true);
                Thread.Sleep(50);
            }
            catch (Exception ex)
            {
                LogError($"导出 CSV 失败（路径: {actualSavePath}）: {ex.Message}");
            }
        }

        if (saved)
        {
            if (string.Equals(actualSavePath, outputPath, StringComparison.OrdinalIgnoreCase))
                Log($"[报告导出] CSV已保存: {actualSavePath}");
            else
                Log($"[报告导出] 原路径被占用，已改用新文件名保存: {actualSavePath}  (原路径: {outputPath})");
            return actualSavePath;
        }

        return null;
    }

    private string EscapeCsv(string value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        if (value.Contains(",") || value.Contains("\"") || value.Contains("\n"))
        {
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }
        return value;
    }

    private void Log(string message, bool EnableConsole = false)
    {
        if (_currentOptions != null && !_currentOptions.EnableConsoleLog && !EnableConsole)
            return;
        _log?.Invoke(message);
    }

    private void LogError(string message)
    {
        _logError?.Invoke($"[错误] {message}");
    }
}