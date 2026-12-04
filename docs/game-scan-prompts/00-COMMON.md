# 所有扫描任务的公共约定

## 任务范围和先读资料

你在 `E:/projects/SilkConnect` 工作。先阅读根 `AGENTS.md`、最新 `docs/TODO.md`、`docs/DEVELOPMENT.md`、`scripts/game-target.json`，再读分配给你的任务文件及它列出的源码。仓库会继续更新；协议号、目录数量和字段名均以本轮实际读取为准。

用户已确定：**完整全套回归等功能全做完后再搞。** 当前仅做机械性静态扫描、交叉引用和证据整理。不启动或结束游戏，不调用 `Start-Debug`、`Test-RoomSuite`、MCP 的会话启动/故障注入等运行时入口，不更改安装目录、存档、插件、生产源码、共享命令包装器或现有验收状态。

这不限制后续实施功能时依据根 `AGENTS.md` 开展最小必要验证。本次不执行功能实施或验收。

## 工具和本机基线

- Steam 安装默认在 `E:/SteamLibrary/steamapps/common/Hollow Knight Silksong`，也可使用明确指定的 `SILKSONG_PATH`；必须记录实际选中的绝对路径。
- 提示词创建时的基线为游戏 `1.0.30000`、Steam build `22479045`、Unity `6000.0.50f1`。预期程序集 MVID/哈希读取 `scripts/game-target.json`，不从本文复制当作测量结果。
- 记录 `Assembly-CSharp.dll` 的实际 SHA-256、MVID；Steam build 从对应 appmanifest 读取，Unity 版本从所选安装读取。无法取得的版本字段写 `null` 并解释。
- 若实际目标与基线不符，明确标记 `baseline_match=false`。仍可报告本轮静态观察，但不得把旧 pathId 或旧方法位置当成本轮事实。
- 可选程序使用 `scripts/Get-OptionalTool.ps1` 查询，只有 `Available` 为真才调用其 `Path`。不要自行联网安装工具。
- 源码搜索用 `scripts/Find-Source.ps1`，传目录与 `-Glob`。无命中并不表示本机二进制不存在相关逻辑。
- CIL 用 `scripts/Read-GameIL.ps1`。它支持 `-Type`、`-Method`、`-Fields`、`-SignaturesOnly`、`-Callers`、`-FieldRefs`、`-Decompile` 和 `-Json`，但不同参数集不能混用。
- 场景资源用 `scripts/silksong_assets.py` 或其 `open_scene_bundle` 上下文管理器，使用所选安装的 Unity 版本。场景对象读 `--typetree`，不要靠猜二进制字段偏移得到结论。
- 文本 JSON Lines 使用 `scripts/Read-JsonLines.ps1`；不要把整份 JSONL 当单个 JSON。
- 多步提取保存为本任务 raw 目录下的脚本，方便复跑。PowerShell 脚本执行前用 `scripts/Test-ScriptSyntax.ps1 -Path <实际文件>` 检查。不要修改仓库共享扫描器；需要补能力时，编写本任务私有脚本复用现有 helper。
- 若今后的独立实施任务修改了共享包装器或资产探针，仍需按根约定运行 `Test-DevTools.ps1 -WithGameAssets`；本扫描任务本身不作这些修改。

下面是参数写法示例，按你的对象调整。先确认程序和文件可用，输出保存到你自己的 raw 目录：

```powershell
Set-Location -LiteralPath 'E:\projects\SilkConnect'
$scanGamePath = 'E:\SteamLibrary\steamapps\common\Hollow Knight Silksong'
& .\scripts\Find-Source.ps1 -Pattern 'Quest|BellBench' -Path @('.\src\SilkConnect') -Glob @('*.cs')
& .\scripts\Read-GameIL.ps1 -Type @('PlayerData') -Fields -SignaturesOnly -GamePath $scanGamePath
& .\scripts\Read-GameIL.ps1 -FieldRefs 'hasSuperJump' -GamePath $scanGamePath -Limit 2000 -Json
& .\scripts\Read-GameIL.ps1 -Callers 'BellBench::Open' -GamePath $scanGamePath -Limit 2000 -Json
$scanPython = & .\scripts\Get-OptionalTool.ps1 -Name 'python'
if (!$scanPython.Available) { throw 'Python is unavailable; record this limitation.' }
$scanArgs = @('.\scripts\silksong_assets.py', 'Dock_12', '--game-path', $scanGamePath, '--find-flag', 'hasSuperJump', '--limit', '1000')
& $scanPython.Path @scanArgs
if ($LASTEXITCODE -ne 0) { throw "Asset query failed: $LASTEXITCODE" }
```

不要使用 `$HOME`、`$home` 或 `$CODEX_HOME` 作工作变量。Windows 文件操作用 literal path，外部工具参数使用数组。不要拼接跨 shell 的删除命令。

## 枚举、索引与覆盖率

1. 先列本轮实际候选集合，再处理每个候选，生成“成功/失败/暂缓”的数量和逐项列表。不要用历史 590 个场景、59 个控制器或 89 个任务资产代替实际计数。
2. 对未加载的 external/PPtr、未解析的 FSM 参数、反射字符串、动态对象和运行时生成分支保留显式未知项。记录 bundle、CAB、fileId 和 pathId；pathId 用字符串保存，避免大整数精度丢失。
3. `-Limit`、`--limit`、`--limit-scenes` 命中上限时主动细分查询或用私有脚本枚举；无法遍历时写 `complete=false`。`Read-GameIL -Json` 的 `truncated=true` 不能算已穷尽。
4. 字段要同时查直接 CIL 引用、`GetBool/SetBool` 等字符串访问、FSM action 和资产依赖。仅查字段引用不足以证明无读写者。
5. 跨场景索引可用 `silksong_assets.py --build-index <本任务 raw 下的 sqlite>`。它用于发现候选，关键结论仍回到对象 typetree/FSM/CIL 核实。索引若有错误或截断，必须列出；不要直接修改其他任务正在使用的索引。
6. 已有可复用索引时，先核对其安装、输入哈希、Unity 版本及扫描范围，再以只读方式使用。不能证明同版本的索引只作线索。
7. 每次查询记录完整参数、退出码和 UTC 时间。一个对象解析失败不抹掉其余观察，但最终覆盖状态必须是部分完成。

## 证据格式

每个观察使用唯一 `evidence_id`，例如 `01-quests:e0001`。记录实际输入文件的 SHA-256，以及可重新定位的坐标：

- 代码：程序集/MVID、类型、完整方法签名、metadata token（可取得时）和 IL offset；仅有反编译行号时说明限制。
- 资源：原始 bundle 路径、CAB/serialized file、fileId/pathId、完整 GameObject 路径、脚本类型、FSM/状态/action 序号和关键字段。
- 仓库对照：具体文件和符号；说明这是现有实现，不能替代原生证据。

“读取某标记”和“写入某标记”分别记录。静态方法调用只能说明有调用路径，不声称游戏已执行。证据状态使用 `observed` / `derived` / `inferred` / `unknown`。

## 写入范围和最终交付

每个任务自行创建新的 UTC `run-id`，只写：

- `docs/game-scan-prompts/results/<你的 job-id>/<run-id>/report.md`
- 同目录的 `result.json`，及报告需要的派生表（如 CSV、Mermaid 源码）
- `artifacts/game-scans/<你的 job-id>/<run-id>/`：命令记录、扫描脚本、完整原始输出和索引

使用 `templates/REPORT.template.md` 与 `templates/RESULT.template.json`。同一主题并行也不得覆盖另一个 run。其他任务的结果只读并明确引用，不能自动合并或修改它们。

可入库报告只保留派生事实、少量必要字段和方法签名，不放完整反编译代码、游戏资产、DLL、个人存档、安装插件或大段原始 typetree。原始数据仅在已忽略的 `artifacts/` 下，不能 `git add -f`。不得提交或自行 commit。

JSON 至少包含目标身份、输入与 raw 输出 manifest、覆盖统计、结构化条目、证据索引、未知项、待决策问题和待实机场景。每条 observed/derived 事实关联有效 evidence_id。报告写清它解决了哪些 TODO、哪些仍然无法靠静态扫描确定。
统一使用下列条目结构，任务要求的专用字段写入 `items[].facts`：

| 集合 | 每条记录至少包含 |
| --- | --- |
| `repository_inputs` | `path`、`sha256`，必要时补充 `symbol` 和 `line` |
| `input_manifest` / `raw_manifest` | `path`、`sha256`、`bytes`；输入另写 `kind` |
| `commands` | `utc`、`executable`、`arguments`（字符串数组）、`exit_code`、`raw_output_path` |
| `items` | `stable_id`、`title`、`status`、`facts`（对象）、`evidence_ids`、`unknown_ids` |
| `evidence` | `evidence_id`、`status`、`input_path`、`input_sha256`、`location`（结构化定位对象）、`observation`、`raw_path` |
| `unknowns` | `unknown_id`、`question`、`reason`、`evidence_ids`、`next_probe` |
| `policy_questions` | `question_id`、`question`、`options`、`evidence_ids`；不得自行填已决定答案 |
| `runtime_cases` | `case_id`、`preconditions`、`native_entry`、`steps`、`observations`、`evidence_ids`、`status=not_run` |

代码定位 `location` 写 `type/method/token/il_offset`；资源定位写 `bundle/cab/file_id/path_id/object_path/fsm/state/action_index`，不适用项可省略，未知项用 null。字段值及其读取/写入含义放在 `observation` 和 `facts` 中。若一项包含推导结论，要把支持它的原始观察和推导分别编号。

`coverage.processed` 表示成功处理的候选数，`failed` 和 `deferred` 与其互斥，三者合计应等于 `candidates_discovered`；多种范围分别在报告列分表。`records_emitted` 可以与候选数不同，必须解释原因。没有完成枚举、仍有失败/暂缓，或存在无法排除的截断时，不得把 `complete` 设为 true。

完成前核对 JSON 可解析、证据引用可解析、路径存在，列出扫描失败项与截断项。最终回复给出报告和 JSON 的绝对路径、已处理/候选数量、最关键的发现与剩余未知项。不要把功能完成或双端验收勾选为通过。
