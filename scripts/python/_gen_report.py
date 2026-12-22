import csv, re, io, html, collections, datetime, os, sys

# SRC 优先取命令行第 1 个参数（由 Program.cs 传入刚导出的 CSV 完整路径），否则回退到默认示例文件
SRC = os.path.abspath(sys.argv[1]) if len(sys.argv) >= 2 else r'C:\Achong\M\Project\GitHub\Demo\demo\MyTool\FileSearchCode\result\res_report_csj_mp_ees100_2026_12_14_SEE_等2组.csv'
# OUT 默认与 CSV 同目录、同名 + _分析报告.md；命令行第 2 个参数可覆盖
OUT = sys.argv[2] if len(sys.argv) >= 3 else os.path.join(
    os.path.dirname(SRC), 'markdownRes', os.path.splitext(os.path.basename(SRC))[0] + '_分析报告.md')

with open(SRC, encoding='utf-8') as f:
    lines = f.read().splitlines()

start = [i for i, l in enumerate(lines) if l.strip() == '【匹配明细】'][0]
rows = list(csv.reader(io.StringIO('\n'.join(lines[start + 2:]))))

# ---------- 从 CSV 头部自动提取固定信息（换一份 CSV 无需再改报告文字） ----------
def header_val(prefix):
    for l in lines[:start]:
        if l.startswith(prefix):
            return l.split(':', 1)[1].strip()
    return ''

gen_time    = header_val('生成时间')            # 报告生成时间（CSV 头部）
search_text = header_val('搜索文本')            # 本次搜索的关键词
scan_paths  = [l.split(']', 1)[1].strip()      # 扫描路径（[目录]/[文件] 行）
               for l in lines[:start] if l.strip().startswith('[目录]') or l.strip().startswith('[文件]')]

sum_kv = {}                                      # 【汇总统计】键值对
in_sum = False
for l in lines[:start]:
    if l.startswith('【汇总统计】'):
        in_sum = True; continue
    if in_sum and l.startswith('【'):
        break
    if in_sum and ',' in l:
        k, v = l.split(',', 1)
        sum_kv[k.strip()] = v.strip()
total_matches = sum_kv.get('匹配总次数', '0')
scanned_files = sum_kv.get('扫描文件数', '0')
scanned_zips  = sum_kv.get('扫描压缩包', '0')
hit_files     = sum_kv.get('匹配到的独立文件数', '0')
elapsed_sec   = sum_kv.get('耗时(秒)', '')

# 扫描目录覆盖的归档日期范围（从【按文件夹统计】的路径里提取 yyyy-MM-dd）
scan_dates = sorted(set(re.findall(r'\d{4}-\d{2}-\d{2}', '\n'.join(
    l for l in lines[:start] if re.match(r'^[A-Za-z]:\\', l)))))
scan_date_range = ('%s ~ %s' % (scan_dates[0], scan_dates[-1])) if scan_dates else '—'

seq_re = re.compile(r'^(\d{4})/(\d{2})/(\d{2})\t(\d{2}:\d{2}:\d{2}\.\d+)')
marker_re = re.compile(r'#\[(\d+)\]((?:\[[^\]]*\]){1,4})')
target_re = re.compile(r'net\.tcp://([\d.]+):(\d+)')

def unescape_all(s):
    prev = None
    while prev != s and '&' in s:
        prev = s
        s = html.unescape(s)
    return s

entries = []          # structured log lines
cont = []             # continuation fragments
for r in rows:
    body = r[-1]
    stripped = body.lstrip()
    m = seq_re.match(stripped)
    if m:
        parts = stripped.split('\t')
        if len(parts) < 9:
            cont.append((r, body)); continue
        # realign: date, time, server, app, pid, instance, module, level, '', content
        content = '\t'.join(parts[9:])
        mk = marker_re.search(content)
        msg = content[mk.end():].strip() if mk else content.strip()
        msg = msg.lstrip('\t').strip()
        grp = re.findall(r'\[([^\]]*)\]', mk.group(2)) if mk else []
        grp = (grp + ['', '', '', ''])[:4]
        if grp[0] == 'Sub':
            sub, cls, meth, ln = grp[0], grp[1], grp[2], grp[3]
        else:
            sub, cls, meth, ln = '', grp[0], grp[1], grp[2]
        tg = target_re.search(unescape_all(msg)) or target_re.search(unescape_all(content))
        action = ''
        if msg:
            action = msg.split(':')[0][:40].strip()
        entries.append(dict(
            seq=r[0], file_row=r[1], loc=r[2], filename=r[3],
            date='%s/%s/%s' % (m.group(1), m.group(2), m.group(3)),
            time=m.group(4), server=parts[2], app=parts[3], pid=parts[4],
            instance=parts[5], module=parts[6], level=parts[7],
            marker=mk.group(0) if mk else '', case=mk.group(1) if mk else '',
            sub=sub, method=meth, line=ln, cls=cls,
            message=unescape_all(msg), target=('%s:%s' % (tg.group(1), tg.group(2))) if tg else '',
            action=action,
            key=(parts[2], m.group(4), mk.group(1) if mk else '', mk.group(2) if mk else '',
                 tg.group(0) if tg else unescape_all(msg)[:60]),
        ))
    else:
        cont.append((r, body))

def pct(a, b):
    return '%.1f%%' % (a * 100.0 / b) if b else '—'

# ---------- aggregates ----------
servers = collections.Counter(e['server'] for e in entries)
servers_all = collections.Counter(unescape_all(r[-1]).strip().split('\t')[2] if seq_re.match(r[-1].lstrip()) else None for r in rows)
dates = collections.Counter(e['date'] for e in entries)
datetimes = collections.Counter((e['date'], e['time'][:2]) for e in entries)
modules = collections.Counter(e['module'] for e in entries)
levels = collections.Counter(e['level'] for e in entries)
targets = collections.Counter(e['target'] for e in entries if e['target'])
targets_all = collections.Counter()
for r in rows:
    for t in target_re.findall(unescape_all(r[-1])):
        targets_all['%s:%s' % t] += 1
classes = collections.Counter(e['cls'] for e in entries if e['cls'])
meths = collections.Counter(e['method'] for e in entries if e['method'])
points = [(c, m, n) for (c, m), n in collections.Counter((e['cls'], e['method']) for e in entries).most_common()]
actions = collections.Counter(e['action'] for e in entries)
files_per_server = {s: len({e['filename'] for e in entries if e['server'] == s}) for s in servers}
uniq_events = len({e['key'] for e in entries})
ts_sorted = sorted((e['date'], e['time']) for e in entries)
if ts_sorted:
    tmin, tmax = ts_sorted[0], ts_sorted[-1]
else:
    tmin = tmax = ('—', '—')          # 全部为续行片段时无时间戳，避免空列表越界

def parse_dt(d, t):
    return datetime.datetime.strptime(d + ' ' + t, '%Y/%m/%d %H:%M:%S.%f')

span = parse_dt(*tmax) - parse_dt(*tmin) if ts_sorted else None

TOP = 15
md = []
A = md.append

A('# %s 匹配日志统计报告' % search_text)
A('')
A('> **数据来源**：`%s`' % os.path.basename(SRC))
A('> **原始搜索文本**：`%s`' % search_text)
A('> **扫描目录**：%s' % '、'.join('`%s`' % p for p in scan_paths))
A('> **报告生成时间**：%s　**本报告生成时间**：%s' % (gen_time, datetime.date.today().isoformat()))
A('')
A('## 一、总体概览')
A('')
A('| 指标 | 数值 |')
A('|---|---|')
A('| 匹配总行数 | %s（扫描文件 %s / 压缩包 %s / 搜索耗时 %s 秒） |' % (total_matches, scanned_files, scanned_zips, elapsed_sec))
A('| 结构化日志条目（带时间戳的完整行） | %d |' % len(entries))
A('| 续行片段（`<Message>` 等嵌套回显） | %d |' % len(cont))
A('| 命中独立文件数（压缩包内文件） | %s |' % hit_files)
A('| 涉及服务器 | %d 台（%s） |' % (len(servers), '、'.join(sorted(servers))))
A('| 涉及实例 | %d 个（%s） |' % (len({e['instance'] for e in entries}), '、'.join(sorted({e['instance'] for e in entries}))))
A('| 涉及进程ID | %d 个 |' % len({e['pid'] for e in entries}))
A('| 涉及目标地址（net.tcp 端点） | %d 个 |' % len(targets))
A('| 条目时间范围 | %s %s ~ %s %s |' % (tmin[0], tmin[1][:8], tmax[0], tmax[1][:8]))
A('')
lvl_summary = '、'.join('%s %d 条' % (lv, c) for lv, c in levels.most_common())
A('核心结论：命中均为业务动作 %s 的执行链日志（`------Action------` / `Start Execute` / `Execute - ...` / `End Execute` / `------------------` 五段式回显，每个动作事件打印 5 行），共 %d 条结构化条目；警告级别分布：%s；按服务器/日期/业务点的分布见后续各节。' % (search_text, len(entries), lvl_summary))
A('')
A('## 二、按服务器统计')
A('')
A('| 服务器 | 结构化条目 | 占比 | 命中文件数 | 首次出现 | 末次出现 | 主要进程ID | 主要实例 |')
A('|---|---:|---:|---:|---|---|---|---|')
for s, c in sorted(servers.items(), key=lambda x: -x[1]):
    es = [e for e in entries if e['server'] == s]
    dts = sorted((e['date'], e['time']) for e in es)
    pids = collections.Counter(e['pid'] for e in es).most_common(3)
    insts = collections.Counter(e['instance'] for e in es).most_common(3)
    A('| %s | %d | %s | %d | %s %s | %s %s | %s | %s |' % (
        s, c, pct(c, len(entries)), files_per_server[s],
        dts[0][0], dts[0][1][:8], dts[-1][0], dts[-1][1][:8],
        '、'.join(p for p, _ in pids), '、'.join(i for i, _ in insts)))
A('')
A('## 三、按日期与时段分布')
A('')
A('| 日期 | 结构化条目 | 占比 |')
A('|---|---:|---:|')
for d, c in sorted(dates.items()):
    A('| %s | %d | %s |' % (d, c, pct(c, len(entries))))
A('')
A('按小时（整点）分布：')
A('')
A('| 日期 | 小时 | 条目数 | 备注 |')
A('|---|---:|---:|---|')
for (d, h), c in sorted(datetimes.items()):
    bar = '█' * min(int(c), 30)
    A('| %s | %s:00 | %d | %s |' % (d, h, c, bar))
A('')
A('## 四、日志类型与警告级别')
A('')
A('| 维度 | 取值 | 结构化条目 | 占比 |')
A('|---|---|---:|---:|')
for m, c in modules.most_common():
    A('| 日志类型（模块） | `%s` | %d | %s |' % (m, c, pct(c, len(entries))))
for lv, c in levels.most_common():
    A('| 警告级别 | `%s` | %d | %s |' % (lv, c, pct(c, len(entries))))
A('')
mods_lv = {}
for e in entries:
    mods_lv.setdefault(e['module'], set()).add(e['level'])
A('各模块对应的警告级别：' + '；'.join(
    ('`%s` 全部为 `%s`' % (m, '/'.join(sorted(lvs)))) if len(lvs) == 1
    else ('`%s` 混合 `%s`' % (m, '/'.join(sorted(lvs))))
    for m, lvs in mods_lv.items()) + '。')
A('')
AE = [e for e in entries if e['level'] == 'AuditError']
ae_srv = collections.Counter(e['server'] for e in AE)
if AE:
    A('### AuditError 按服务器报错次数')
    A('')
    A('| 服务器 | AuditError 次数 | 占全部 AuditError | 占该服务器全部条目 |')
    A('|---|---:|---:|---:|')
    for s, n in sorted(ae_srv.items(), key=lambda x: -x[1]):
        srv_total = sum(1 for e in entries if e['server'] == s)
        A('| %s | %d | %s | %s |' % (s, n, pct(n, len(AE)), pct(n, srv_total)))
    A('| **合计** | **%d** | 100.0%% | %s（占全部条目） |' % (len(AE), pct(len(AE), len(entries))))
    A('')
else:
    A('> 当前数据中无 `AuditError` 级别条目（全部为 %s），跳过按服务器的报错统计。' % '/'.join(sorted(levels)))
    A('')
A('### 警告级别 × 服务器 交叉分布')
A('')
lvl_order = ['AuditError', 'AuditInfo', 'AuditWarning']
A('| 服务器 | ' + ' | '.join(lvl_order) + ' | 合计 |')
A('|---|' + '|'.join(['---:'] * (len(lvl_order) + 1)) + '|')
mat = {(e['server'], e['level']): 0 for e in entries}
for e in entries:
    mat[(e['server'], e['level'])] = mat.get((e['server'], e['level']), 0) + 1
for s, c in sorted(servers.items(), key=lambda x: -x[1]):
    row = [str(mat.get((s, lv), 0)) for lv in lvl_order]
    A('| %s | %s | %d |' % (s, ' | '.join(row), c))
A('| **合计** | %s | **%d** |' % (' | '.join('**%d**' % levels.get(lv, 0) for lv in lvl_order), len(entries)))
A('')
A('## 五、目标地址（net.tcp 端点）')
A('')
if targets:
    A('| 目标地址 | 结构化条目引用 | 全部匹配行引用（含续行） |')
    A('|---|---:|---:|')
    for t, c in targets.most_common():
        A('| `%s` | %d | %d |' % (t, c, targets_all.get(t, 0)))
else:
    A('> 消息中未提取到 `net.tcp://IP:端口` 形式的目标地址。')
A('')
A('## 六、命中业务点分布')
A('')
A('### 业务类 × 调用方法（全量 %d 个业务点）' % len(points))
A('')
A('| 业务类 | 调用方法 | 条目数 | 占比 |')
A('|---|---|---:|---:|')
for cls, meth, n in points:
    A('| `%s` | `%s` | %d | %s |' % (cls or '—', meth or '—', n, pct(n, len(entries))))
A('| **合计** | — | **%d** | 100.0%% |' % len(entries))
A('')
A('### 按业务类汇总')
A('')
A('> 首表「—」行对应无 `#[编号]` 的记录，下表统计的是有业务编号的条目。')
A('')
A('| 排名 | 业务类 | 条目数 | 占比 | 涉及方法数 |')
A('|---:|---|---:|---:|---:|')
for i, (c, n) in enumerate(classes.most_common(), 1):
    n_meth = len({m for (cl, m, _n) in points if cl == c})
    A('| %d | `%s` | %d | %s | %d |' % (i, c, n, pct(n, len(entries)), n_meth))
A('')
A('### 按调用方法汇总（Top %d）' % TOP)
A('')
A('| 排名 | 调用方法 | 条目数 | 占比 |')
A('|---:|---|---:|---:|')
for i, (m, n) in enumerate(meths.most_common(TOP), 1):
    A('| %d | `%s` | %d | %s |' % (i, m, n, pct(n, len(entries))))
A('')
A('消息形态分布：')
A('')
A('| 消息前缀 | 条目数 |')
A('|---|---:|')
for a, c in actions.most_common(8):
    A('| `%s` | %d |' % (a.replace('|', '\\|'), c))
A('')
A('## 七、明细清单（结构化日志条目 %d 条）' % len(entries))
A('')
A('| # | 服务器 | 日期 | 时间 | 日志类型 | 警告级别 | 进程ID | 实例 | 内容编号/模块/方法/行号 | 目标地址 |')
A('|' + '|'.join(['---:', '---', '---', '---', '---', '---', '---:', '---', '---', '---']) + '|')
for i, e in enumerate(sorted(entries, key=lambda x: (x['date'], x['time'])), 1):
    marker = '`%s`' % e['marker'] if e['marker'] else '（无编号）'
    A('| %d | %s | %s | %s | %s | %s | %s | %s | %s | %s |' % (
        i, e['server'], e['date'], e['time'], e['module'], e['level'], e['pid'], e['instance'],
        marker, ('`%s`' % e['target']) if e['target'] else '—'))
A('')
A('## 八、典型日志原文')
A('')
if entries:
    A('`%s` 模块（首条命中，%s %s）：' % (entries[0]['module'], entries[0]['server'], entries[0]['time']))
    A('')
    A('```text')
    A(entries[0]['message'])
    A('```')
    A('')
else:
    A('> 本次匹配无带时间戳的结构化日志条目，全部命中均位于嵌套回显的续行片段（如 `<Message>` 封装层）中，无法定位原始模块；可参考上方「按单个文件统计」与目标地址信息。')
    A('')
svc = [e for e in entries if e['module'] == 'SEE.svc']
if svc:
    A('`%s` 模块（首条命中，%s %s）：' % (svc[0]['module'], svc[0]['server'], svc[0]['time']))
    A('')
    A('```text')
    A(svc[0]['message'])
    A('```')
    A('')
A('## 九、统计口径说明')
A('')
A('- **结构化日志条目**：`行内容` 以 `日期\\t时间` 开头的行，可完整解析出服务器、类型、警告级别与内容编号；共 %d 条。' % len(entries))
A('- **续行片段**：以 `<Message>` / `&lt;Message&gt;` 开头、没有时间戳的行，属于上一条日志的嵌套回显（同一错误被多层封装重复打印），共 %d 条，不计入条目统计。' % len(cont))
A('- **重复回显**：同一事件常被打印多次，封装层越深转义越多（`&lt;Message&gt;` → `&amp;amp;lt;Message&amp;amp;gt;`），这部分已归入续行片段；另有同一事件以不同模块重复记录的情况，可在明细中按时间戳对齐。')
A('- **已知局限**：扫描目录按 %s 归档，压缩包内日志正文时间范围 %s ~ %s，两者不一致时以匹配明细为准。' % (scan_date_range, tmin[0], tmax[0]))
A('- **目标地址**从消息中的 `net.tcp://IP:端口` 提取，具体服务含义以消息上下文为准（如 DSP/Discovery）。')
A('- 第 5 列按日志惯例视为**进程ID**；`SEE`/`SEE.1` 等为实例名。')
with open(OUT, 'w', encoding='utf-8') as f:
    f.write('\n'.join(md) + '\n')

print('==== 固定信息（自动提取自 CSV 头部） ====')
print('search_text:', search_text)
print('scan_paths :', scan_paths)
print('gen_time   :', gen_time, '| total_matches:', total_matches, '| hit_files:', hit_files, '| elapsed:', elapsed_sec, 's')
print('entries', len(entries), 'cont', len(cont), 'uniq', uniq_events)
# print('servers', servers)
# print('dates', dates)
# print('modules', modules)
# print('levels', levels)
# print('targets', targets)
# print('actions', actions.most_common(10))
# print('span', tmin, tmax)
# print('out size', os.path.getsize(OUT))
