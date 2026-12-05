# RimWorld MCP 工具集

[English](README.md) | **中文**

[![build](https://github.com/micvchan/rimworld-mcp/actions/workflows/build.yml/badge.svg)](https://github.com/micvchan/rimworld-mcp/actions/workflows/build.yml)
[![tag](https://img.shields.io/github/v/tag/micvchan/rimworld-mcp?color=blue&label=tag)](https://github.com/micvchan/rimworld-mcp/tags)
[![license](https://img.shields.io/github/license/micvchan/rimworld-mcp)](LICENSE)
[![RimWorld](https://img.shields.io/badge/RimWorld-1.6%20%7C%201.7-informational)](https://rimworldgame.com)
[![MCP](https://img.shields.io/badge/MCP-compatible-blueviolet)](https://modelcontextprotocol.io)
[![AI](https://img.shields.io/badge/AI--assisted%20development-8A2BE2)](docs/ai-collaboration-zh.md)

三个独立的 [MCP](https://modelcontextprotocol.io) server，把 RimWorld 模组排障里最耗时间的四件事变成工具调用：**看日志、管清单、编译、查 API**。

面向的场景很具体：几百个模组、1.6 与 1.7 双版本共存、一个报错在日志里刷上千行、改一次配置要启动游戏验证一次。

> 非官方项目，与 Ludeon Studios 无关。需要自备正版 RimWorld。

> **由 AI 协同开发。** 这个项目的每一部分——三个 server、测试、文档，以及 issue 里的回复——都由人类维护者与 AI 助手共同完成。人类负责决策、验收标准和最终审核，AI 承担大部分代码与文字。[具体怎么分工，以及这对你提 issue 意味着什么 →](docs/ai-collaboration-zh.md)

## 三个 server

| server | 解决什么 | 工具数 |
| --- | --- | --- |
| `rimworld-log` | 几万行日志聚合成一条条可归因的错误，直接告诉你是哪个模组 | 5 |
| `rimworld-loadout` | 模组清单、加载顺序体检、packageId 撞车与内容变动检查、排序试跑、存档与清单是否匹配、1.6 模组移植到 1.7、存档编码判定与明文导出、本机杀软与工坊查询、MCP 互操作 | 18 |
| `rimworld-build` | 编译模组、静态检查 DLL/XML 引用在目标版本是否还存在、整机批量审计、跨工具归因、扫描可疑文件与脚本、启动并冒烟测试游戏、生成新模组骨架 | 16 |

三个 server 互相独立，可以只装一个。它们共享同一套路径约定（见下），也共享 `_State` 下的缓存目录。

## 要求

- Windows（工具大量依赖 Steam 目录结构与游戏安装布局）
- .NET 10 SDK
- 正版 RimWorld，1.6 或 1.7
- 1.6 / 1.7 两套游戏目录，约定为 `<RIMWORLD_ROOT>\1.6`、`<RIMWORLD_ROOT>\1.7`

### 运行时

三个服务都编译到 `net10.0`，两种拿到可运行版本的方式，差别只在下载体积：

- **框架依赖** —— `rimworld-mcp-<tag>-win-x64.zip`，约 2 MB。解压即用，但机器上要有 [.NET 10 运行时](https://dotnet.microsoft.com/download/dotnet/10.0)。装一次，之后不用再管。
- **自带运行时** —— `rimworld-mcp-<tag>-win-x64-selfcontained.zip`，约 100 MB。每个服务一个 `*Server.exe`，运行时打包在里面；解压后把客户端指向 exe 即可，不需要安装任何东西。分三个文件夹，因为打包进去的运行时无法在服务之间共用。

从源码构建要的是 .NET 10 **SDK**；跑框架依赖版本只需要运行时。

## 快速开始

```powershell
git clone https://github.com/micvchan/rimworld-mcp
cd rimworld-mcp
dotnet build -c Release src/RimworldLogMCP
dotnet build -c Release src/RimworldLoadoutMCP
dotnet build -c Release src/RimworldBuildMCP
```

然后把 `config/mcp.example.json` 里的路径换成自己的，加进 MCP 客户端配置。

第一次用之前，先让客户端调用 `rimworld-build` 的 **`config`** 工具。它会把解析到的根目录、Steam、工坊、本地模组目录、各版本目录是否存在全部列出来。路径不对就在这里一眼看到，不用等某个工具莫名其妙失败。

## 路径怎么解析

全部可以用环境变量覆盖，找不到时会给出明确提示，而不是默默用一个写死的路径。

| 变量 | 含义 | 不给时 |
| --- | --- | --- |
| `RIMWORLD_ROOT` | 包含 `1.6` / `1.7` 子目录的工作根目录 | 尝试从 Steam 安装目录推断（要求该目录下确实有 `1.6` 或 `1.7`），否则报错 |
| `RIMWORLD_STEAM` | Steam 根目录 | 依次探测常见安装位置（`Program Files (x86)\Steam`、`D:\Steam`、`SteamLibrary` 等） |
| `RIMWORLD_MODS` | 本地自建模组目录 | `<RIMWORLD_STEAM>\steamapps\common\RimWorld\Mods` |
| `RIMWORLD_VERSION` | 默认版本，`1.6` 或 `1.7` | `1.7` |
| `RIMWORLD_CORE_FIRST` | 额外要求「最先加载」的 packageId，逗号分隔（自己的前置模组用） | 只认启动运行时、Harmony、加载进度条、游戏本体 |

## 工具一览

### rimworld-log

| 工具 | 作用 |
| --- | --- |
| `list_logs` | 列出某版本可用的日志，确认该读哪一份 |
| `log_summary` | 按异常签名聚合，返回次数、首末出现位置、样例栈，并把每条归因到模组 |
| `log_attribute` | 把任意异常类型 / 命名空间 / 栈帧归因到具体模组，或判定为原版 |
| `log_diff` | 对比改前改后两份日志，只回新增、消失、次数变化的签名 |
| `log_watch` | 按字节偏移增量读取正在运行的日志，反复调用不会重复 |
| `report_bundle` | 把一次分析合成可直接粘贴的 Markdown 报告：整体统计、高频问题表（带指向模组与置信度）、可疑模组表、建议动作。只读，不写文件 |

[![log_summary 输出](docs/images/log-summary.png)](docs/images/log-summary.png)

上图是真实输出：一份 281 行的会话日志，220 条报错聚成 220 个签名，其中 124 条归到同一个种族模组。

### rimworld-loadout

| 工具 | 作用 |
| --- | --- |
| `list_mods` | 列出当前清单里的模组、依赖、是否缺失 |
| `check_load_order` | 加载顺序体检：依赖是否在前、有无循环、有无重复，并附带环境提示 |
| `check_save` | 存档与当前清单是否匹配，缺哪些模组 |
| `sort_plan` | 在临时目录试跑排序脚本，只 diff 结果，不动真实配置 |
| `sort_apply` | 应用排序（会先备份；游戏在跑时拒绝写入） |
| `save_baseline` | 更新「已验证可载入」的基线，并顺手刷新内容指纹台账；必须显式确认存档能载入 |
| `check_shadow` | 查 packageId 撞车——包括你从没启用的那份副本，外加能标记「转载改包」的工坊 ID 不符 |
| `check_fingerprint` | 拿当前 DLL 和验证过的状态比：`changed` / `shadow` / `repackaged` / `gone` |
| `workshop_info` | 按工坊 `publishedFileId` 取公开元数据：标题、作者、订阅数、好评/差评、浏览量、创建/更新时间。默认离线返回 `noop_source`，设 `RIMWORLD_WORKSHOP_ONLINE=1` 才联网。元数据只是线索，不能单独定高危 |
| `av_check` | 调本机杀软（Kaspersky `avp.com`，固定 `/i0`）对单个文件做一次只读扫描：只报告，不解毒、不删除。默认关闭，`RIMWORLD_AV_CHECK=1` 才调；引擎检出是弱线索，不能单独定高危 |
| `av_scan_all` | 对所选模组目录里的每个 DLL / 可执行文件串行跑同一套缓存判定，复用按文件哈希的 7 天缓存；返回计数与按检出优先排序的明细 |
| `compat_plan` | 按目标版本给每个模组分级：已支持 / DLL 干净 / 纯 XML / 要实测 / 升不了 |
| `compat_pack` | 在 `_Compat/<ver>/` 下生成升级副本，原模组一个字节都不动 |
| `save_upgrade` | 旧存档迁移：改 `gameVersion`、重绑老 `packageId`、备份、回读校验 |
| `save_format` | 判定存档编码（zstd / gzip / zip / 明文 XML），指出哪个已启用模组在压缩它，以及发给没装那个模组的人会怎样 |
| `save_plain` | 把存档解压成纯文本副本，交给没装压缩模组的玩家也能读；原文件不动，输出会再读一遍作为证明 |
| `interop_status` | 看这套 MCP 与邻居的分工：十三项能力各由谁负责，以及哪些工具已按 `_State/mcp-interop.json` 让位（让位的不会出现在 `tools/list`）。回答「这活该用哪个 MCP」先看它 |
| `set_interop` | 登记或撤销让位：`shadow` 传工具名（逗号分隔），`by` 写提供方（如 `ToumanLin/RimArcho`），`reason` 写为什么它更合适；`unshadow` 恢复。写入 `_State/mcp-interop.json`，立即生效。必须 `confirm=true` |
| `full_check` | 一键体检：排序 + packageId 顶替 + 内容指纹 + 最新存档，四件事一次调用，返回 `level`（`blocking` / `review` / `clean`）、分段摘要和排好序的下一步。开排查先跑它，不用逐个问。`deep` 给 `defs` / `patches` / `both` 就并上 `save_defs`（存档 Def 对账，约 10 秒）和/或 `patch_overlap`（补丁重叠，约 3 秒），默认 `off` |
| `check_assets` | 贴图引用核对：索引原版资产（`Assets.zip`，含各 DLC）与所有启用模组的 `Textures`，扫 Defs 里的 `texPath` / `texturePath`，报缺文件、大小写不符、0 字节、多个模组提供同一张图，并按模组汇总。缺图在游戏里就是粉图/白图 |
| `emit_client_config` | 生成 `mcpServers` JSON 片段（带 `RIMWORLD_ROOT`），按解压目录推断三个 exe 的位置，并说明各客户端该贴到哪里。只出文本，不写任何客户端配置 |
| `save_defs` | 存档 Def 对账：`.rws` 里每一处 `<def>` 对 Core / DLC / 启用模组的 Defs 与 Patches 里的 defName。缺的那些先回头指到「已安装但没启用」的模组，再去启用模组 DLL 的字节里找这个名字（UTF-16 字面量 / UTF-8 常量都查），模组在代码里 new 出来的 def 能说出是哪个模组；蓝图/框架、尸体/肉、资质、图纸、成瘾这类游戏自己生成的 def 单独标出来，不算问题 |
| `patch_overlap` | Harmony 重叠：`[HarmonyPatch]` 特性精确读；代码里手写 `harmony.Patch(...)` 的，从方法体里的 `ldtoken` 反推目标并标成 `manual`（字节级扫描，不是完整 IL 解码）。按方法聚合，列出被 2 个以上模组同时补的方法与补丁类型（prefix / postfix / transpiler / manual）。当前配置实际加载 469 个 DLL、3 秒左右，之后走缓存 |
| `suspect` | 把最新日志的报错栈和补丁表对起来：按修改时间找日志（`Player.log`、RimArcho 的 `ArchoMonitor.log`、`RimDoctor/Logs/*.log`），Unity 明文栈与 JSON-lines 都读，只保留落在「被别的模组补过的方法」上的栈帧。目标精确相同给满权重，只撞到同类型的别的方法降权并标 `match: sameType`。日志是 RimArcho 格式时，把它自带的 `relatedModIds` / `roles` 作为 `attribution` 输出（谁被标成补丁方、谁只在栈里），外加 patch→stack 配对 `pairs`——这个归因比任何反推都准，工具里也写明了两者冲突时听日志的。栈行里带 Harmony 标注（`- POSTFIX 模组: 目标 <- 补丁方法`）时优先用它，输出在 `annotated`——日志原文里的证据，不是推断。`topErrors` 原样列出前几条报错头，常常已经够了（`TypeLoadException` 会带程序集名）。日志器与补丁基础设施的帧（`Verse.Log`、`Verse.AI.JobUtility`、`HarmonyLib`）一律不算嫌疑点。拿两份真实 `Player.log` 验过：崩的那条栈点名了 Achtung（`JobDriver.TryActuallyStartNextToil` 上的 FINALIZER/PREFIX）、RunAndGun 与 YokaiVillage（`JobDriver.SetupToils` 上的 POSTFIX）；另一份只是某个模组自己的 `TypeLoadException`，它就直说不是补丁冲突，不硬凑。约 3 秒 |
| `doctor` | 第一次用先跑它：`RIMWORLD_ROOT` 解析到哪、`<版本>\Data` 与 `Mods` 在不在、认出多少个模组（来自哪个源）、存档和 `suspect` 会读的日志、`_State` 能不能写、当前 exe 是自包含单文件还是框架依赖版。源码版 84 ms，单文件版冷启动 1.06 秒 |

### rimworld-build

| 工具 | 作用 |
| --- | --- |
| `config` | 自检：报告解析到的所有路径与环境变量 |
| `list_projects` | 列出本机带源码的模组工程，标出源码是否比已装 DLL 新 |
| `build_mod` | 编译。默认**不执行**工程里的 `build.ps1`（那是任意代码），走 SDK 的 csc 直编；确实要跑项目脚本时显式授权。给 `projectFile`（或 `projectPath` 直接传 `.csproj`）就按工程定义编：只编 `<Compile>` 列的源文件、按 `<AssemblyName>` 命名产物、按 `<HintPath>` 引程序集——多工程布局必须走这条路，否则 CLI 的 `Main` 会一起被塞进游戏 DLL。返回 `assemblyName` / `sources` / `references` / `buildWarnings` 供自己核对。目录下有多个 csproj 又没指定时**拒绝编译**（`exitCode` `-4`、`method` `refused`，`buildWarnings` 落 `refused-multiple-projects`）——不猜，因为按目录直编的产物能加载却能跑错。引用默认吃全量 .NET 参考程序集（`packs\...\ref\net*`，退到共享运行时目录，只挑托管程序集），再被游戏程序集覆盖；`extraRefs` 填了不存在的路径会落 `missing-refs` 警告，不再静默跳过 |
| `api_check` | 检查一个 DLL 引用的类型 / 成员 / 签名在目标版本是否还存在 |
| `check_mod` | 整包体检，不需要先编译：XML 的 Class、源码里的反射、Harmony 目标 |
| `install_dll` | 装产物进模组目录，先备份旧 DLL，装完回读引用复检；并比对文件名与该 DLL 的 `AssemblyName`，不一致给 `assembly-name-mismatch` 警告（`About.xml` 的 packageId 顺带列出来参考——packageId 与程序集名不是一对一，不比）；装完顺手把这只 DLL 的旧备份收到最近 3 个（`prunedBackups` / `keptBackups` 告诉你删了谁），别的文件一律不碰 |
| `type_info` | 查目标版本里某类型是否存在、有哪些成员（含参数个数与参数类型） |
| `audit_mods` | 批量审计某个版本下所有模组的 DLL，按 SHA-256 缓存，只重查变过的 |
| `diagnose` | 从报错文本或日志里抓类型名，报告谁定义了它、谁引用了它 |
| `scan_mod` | 扫一个目录里不属于正常模组内容的东西：可执行文件、伪造扩展名、无扩展名的 PE、符号链接、带 DTD 的 XML |
| `inspect_script` | 只体检一个脚本、不执行：sha256、行数，以及下载并执行 / 动态执行 / 编码命令一类写法 |
| `game_status` | 现在有没有实例在跑（PID、内存、是否响应）、解析到哪个可执行文件、哪份日志、启用了多少模组 |
| `game_launch` | 启动游戏并回报日志增量。**不能点击**，界面那一段见[自动测试回路](docs/testing-zh.md) |
| `smoke_test` | 完整一次：已有实例就拒绝 → 启动 → 盯日志增量 → 给 `pass` / `warn` / `fail_fast` |
| `game_stop` | 先正常关闭，实在不行再强杀（`force` 必须和 `confirm` 一起显式给） |
| `scaffold_mod` | 生成一个**第一次就能被 `build_mod` 编过**的模组骨架：带 packageId 校验的 `About.xml`、`LoadFolders.xml`、各版本目录、Harmony 启动类、`.gitignore`、README |
| `dev_cycle` | 一键开发循环：编译 → 装进该版本的 `Assemblies`（旧 DLL 自动备份）→ 装完再跑一次整包体检 → 可选冒烟。不传 `confirm` 只回计划、不写盘；编译失败就停在编译，不会把在跑的模组写出半份 DLL。`projectFile` 会透传给 `build_mod`，多工程布局下一条命令就能「编对 + 装对 + 体检」（不传又有多工程就拒编，不装）；返回里带 `build`（`projectFile` / `assemblyName` / `sourceCount` / `buildWarnings`）与 `install`（`assemblyName` / `packageId` / 文件名与程序集名不一致时的 `assembly-name-mismatch` 警告 / 收备份结果 `prunedBackups`） |
| `new_def` | 生成 Def 的 XML 骨架到该版本的 `Defs` 子目录，并写一份 `DefInjected` 语言条目。支持 ThingDef / HediffDef / RecipeDef / ThoughtDef / TraitDef / IncidentDef；生成的是能加载的最小结构，数值和贴图仍要按设计改，同时回一条该 Def 期望的贴图路径 |
| `new_comp` | 生成一个 ThingComp：`CompXxx` 子类 + `CompProperties_Xxx`，按需编译验证，并在 `Docs` 下留一段可直接粘进 ThingDef 的 `<comps>` 示例 |
| `new_patch` | 生成 Harmony 补丁类骨架（prefix / postfix / transpiler），目标用**字符串**写，不必先引用对方 DLL；生成后默认编译并跑与 `api_check` 同一套目标解析，目标名拼错当场报 `harmony_missing_member` |
| `new_xml_patch` | 生成 XML `PatchOperation` 补丁（add / replace / insert / remove / setname），不写 C#、不重新编译。自动拼指向目标 Def 的 xpath，可选 `ifMod` 包成「这个模组在场才生效」；`value` 传了不闭合片段会补齐并回报 `valueRepaired`，闭标签对不上直接拒（`invalid_value_xml`）。同名文件默认不覆盖，回 `file_exists` |
| `new_texture` | 在 `Textures/<texPath>.png` 写一张占位 PNG（默认 128×128，纯色加深色边框，一眼能看出是占位）。`new_def` 提示「缺 PNG 会在加载期报错」时用它补上，不用先去找素材。只生成占位图，不编辑已有贴图 |

[![audit_mods 输出](docs/images/audit-mods.png)](docs/images/audit-mods.png)

561 个 DLL（另有 1781 个属于别的版本被跳过），113 个有错，按错误码从多到少排列。

[![diagnose 输出](docs/images/diagnose.png)](docs/images/diagnose.png)

同一个缺失类型走完原版索引、全部模组程序集与补丁 XML 后的结论。

## 静态检查查到什么程度

`api_check`、`check_mod`、`audit_mods` 不只比名字，还会比：

- **参数个数**（同名不同参数的重载）
- **参数类型**（`SetQuality(QualityCategory, ArtGenerationContext)` 在 1.7 变成可空类型，这种会报出来）
- **基类链**（`Pawn.Map` 声明在 `Thing` 上，不会误报）
- **Harmony 特性里的目标方法签名**（解析特性 blob，不是猜字符串）

判定的严重程度分三种：`error` 是确定会在运行时炸，`warn` 是需要人工确认（比如可选兼容补丁引用了没装的模组），`info` 是提示。

## 批量升级审计

`audit_mods` 会扫 `<root>/<版本>/Mods`、`<root>/Mods`、本地模组目录以及可选的额外目录下的所有 `*.dll`，按 SHA-256 缓存到 `_State/build/audit_<版本>.json`，第二次跑只重查变过的 DLL，同时输出一份 CSV。

`strictVersion=true`（默认）会跳过路径上属于别的版本的 DLL。双版本安装下这条很关键：不过滤时两个版本的 DLL 混在一起查，第一次实测出 11871 条 error，全是噪声；过滤后剩 561 个 DLL，结果才可用。

## 把 1.6 模组搬到 1.7，并留住旧存档

停在 1.6 的模组多数不需要重写，它需要的是一个 `supportedVersions` 和版本目录映射。两个工具做这件事，且不改原模组任何字节：

```
compat_plan  { version: "1.7", source: "workshop", grade: "xml_only" }
compat_pack  { version: "1.7", packages: "Author.SomeMod", confirm: true }
```

`compat_pack` 把模组复制到 `_Compat/1.7/MICVCHAN_UP_<id>/`，只改**副本**的 `About.xml`（`supportedVersions` 收敛为目标版本，名字加 `[MICVCHAN 1.7]` 前缀），再生成 `LoadFolders.xml`，把目标版本指到模组实际拥有的内容目录。`packageId` 故意保持不变——旧存档的 `modIds` 才能继续对上。

分级来自 `audit_mods`，所以 `dll_clean` 的含义是「元数据检查通过」，不是「保证能跑」。`includeDllClean` 因此默认关闭。

存档这边：

```
save_upgrade { path: "latest", version: "1.6", gameVersion: "1.7.5021 rev1365" }
```

默认只出计划。传 `confirm=true` 才会备份成 `.bak-before-upgrade`、改写 `<gameVersion>`、在 `<modIds>` 里重绑老 `packageId`——先精确匹配，再按归一化后的同源判定（`Solaris.RatkinRaceMod` → `fxz.Solaris.RatkinRaceMod.odyssey`），最后用你给的 `map`——然后重新读一遍文件，证明旧 id 确实消失。本机找不到对应模组的 id 会列进 `unresolved`，不会被悄悄丢掉。

写回的 zstd 帧带 frame content size，和 RimWorld 自己产出的格式一致，除预期内的改动外读回来原样不变。

## 跨工具归因

`diagnose` 把另外两个 server 的结论接起来。喂给它一条 `log_summary` 的签名或一段原始报错，它会：

1. 用正则从 `Could not load type`、`Could not resolve cross-reference`、`Type '…'`、`MissingMethodException` 里抓类型名
2. 对照目标版本的原版类型索引
3. 遍历每个模组程序集的元数据（TypeRef / TypeDef），找出谁**定义**、谁**引用**了这个类型，并标出哪些模组是启用状态
4. 扫补丁 XML 里的 `Class=` 引用
5. 给出判定：原版有但被重写、有模组定义但没启用、没有任何模组定义（并列出引用它的模组）

## 与 RimArcho 共存

RimArcho 是另一套模组管理 CLI，自带 MCP server。这里没有改它、也没有包它，只是让两边能在同一套安装上共存：

- `rimworld-log` 会把 `<root>/<版本>-SaveData` 下的 `ArchoMonitor.log` / `ArchoMonitor-prev.log` 也算作候选日志（`kind: archomonitor`），RimArcho 录的会话不用手动复制就能分析
- `rimworld-loadout` 的 `check_load_order` 会返回一个 `environment` 块：RimArcho 是否安装、这份 `ModsConfig.xml` 是否由它管理（存在 `ModsConfig.xml.rimarcho.bak` 即视为管理过），并给出明确提示——它下次 save / launch 会用自己的列表覆盖这里写入的顺序
- `sort_plan` / `sort_apply` 照常可用，但冲突会在动手前说出来：`sort_apply` 遇到它管理的配置**默认不写**，返回 `error: managed_by_rimarcho` 并附备份路径与两条出路。传 `overrideRimArcho: true` 才真写，写成功返回 `rimArchoWorkspaceStale: true`——意思是「去 RimArcho 里重新载入这份配置（TUI 按 `L`），否则它下次 save 会把旧副本放回去」。`sort_plan` 照常预演并附 `rimArchoNote`
- `check_load_order` 返回 `authority`，把分工写进结果：Def / Patch / Harmony / 日志归因 → RimArcho；`packageId` 撞车与排序（含未启用副本）→ 这边。两边的错误计数数的不是同一样东西，本来就不该相等
- 不互相包：谁也不把谁当子进程跑，也不读 `archo.db`。引用只有 `pkg:<packageId>` 能单向搬（去掉前缀即可），`#id`、`p:`、`log:E` 是 RimArcho 自己的 id

## 与 RimworldDataServer 搭配

[RimworldDataServer](https://github.com/afbqwer/RimworldDataMCP) 不是竞争者，是另一半：**数据侧**的 MCP server，把每个内容包的 XML 建成 Def 数据库（解析继承、应用 patch，落成 `defdb.db` 增量缓存），提供本地化查询，并给出某个模组在指定版本实际加载哪个 DLL。这里既不依赖它，也不包装它。

这段分工值得写下来，因为光看两边的工具清单都看不出来：

- **数据归它**——Def 取值、合并后的 patch、翻译、程序集路径。这套工具刻意不建第二份 Def 数据库：同一份事实两个缓存会各自过期，两边对不上时你没法判断谁错。
- **故障归这边**——日志、加载顺序健康度、编译与 API 静态校验、存档、可疑文件。这些都不在它的范围内：它没有日志工具，不编译，也不读存档。
- **最值钱的一次交接**——它的查询默认只含启用中的内容，所以由**未启用**模组定义的 Def，看起来和"这个 Def 不存在"一模一样。`diagnose` 能把两种情况分开，并提示改用 `includeInactive=true` 重新查，而不是为一个只是被关掉的东西写补丁。

运行时已统一：这套工具和 DataServer 都是 `net10.0`，装一次 .NET 10 运行时两边都能跑。

完整分工、共存注意点（`_Compat`、`sort_apply`、缓存键）和四条目客户端配置：**[与 RimworldDataServer 搭配使用](docs/rimworlddataserver-zh.md)**。

## 邻居们，以及谁该管哪件事

GitHub 上 `rimworld mcp` 已经有 47 个仓库，而且不是同一个想法的变体。把邻居点名比强调自己「独一份」有用：

- **源码与 Def 检索** —— [RimSage](https://github.com/realloon/RimSage)（104★，产品化最好：有在线端点也支持自托管）搜游戏源码、文件与合并后的 Def；[Subcore](https://github.com/dyan-premeq/Subcore) 把模组环境整条重建（解析 `LoadFolders.xml`、按加载顺序求值 `PatchOperation`、索引反编译程序集），所以它的 Def 查询跟真实的模组化安装对得上；[mushroomTW/rimworld-mod-mcp](https://github.com/mushroomTW/rimworld-mod-mcp) 另外能反编译已装模组、在隔离环境里构建和测试。
- **运行期控制** —— [RimBridgeServer](https://github.com/pardeike/RimBridgeServer)（48★，Harmony 作者）把 MCP 跑在游戏进程里面；`rimcp`、`RimAgent` 通过 bridge 暴露 80+ 个工具。
- **启动器与管理器** —— [RimArcho](https://github.com/ToumanLin/RimArcho) 负责排序、保存、启动，自带 MCP；`rimworld-mod-manager-windows`（1170★）是那个 GUI。
- **诊断** —— [RimDocPlus](https://github.com/w1ck3ds0d4/RimDocPlus) 是功能上最接近的一个：静态排序分析、按模组归因调用栈、附修复配方，Tauri 桌面应用，没有 MCP 接口。[Rimmerge](https://github.com/Rimmerge-Project/rimmerge) 维护一份冲突台账，决策跨扫描复用，能生成 merge patch，还能 `verify`——不启动游戏就预判 patch 会不会失败。

对完这张表，这里真正没有对手的只剩四件：**存档**还能不能载入、`packageId` 顶替（含未启用副本）、磁盘上内容指纹、以及靠解析自己的启动日志判定「上一次启动读的是哪份 `ModsConfig.xml`」。其余都有重叠，而重叠本身不是问题——只要同一件事只有一个声音。

### 让重复的功能退场

`rimworld-loadout` 启动时读 `<root>/_State/mcp-interop.json`：

```json
{ "shadows": [ { "tool": "sort_plan", "by": "ToumanLin/RimArcho", "reason": "同一份 ModsConfig，两个写入口" } ] }
```

被登记的工具是**从 `tools/list` 里摘掉**，不是调用时报错——agent 不会在同一件事上看到两套答案，也根本没有路径去调那个被藏起来的工具。改文件在下一次列表请求就生效，不用重启。

- `interop_status` 打出十项能力、各自归谁、当前屏蔽了什么
- `set_interop(confirm=true, shadow="sort_plan,sort_apply", by="ToumanLin/RimArcho", reason="…")` 登记让位；`unshadow="sort_plan"` 收回来

同一个文件对 `rimworld-log` 与 `rimworld-build` 同样有效（它们各带一份同样的 4 KB 模块）。默认是空的：没人拍板之前不藏任何工具——一个悄悄消失的工具比一个功能重叠的工具更难查。

## 已知边界

- 参数类型按全名字符串比较，泛型形参用 `!0` / `!!0` 占位，写法完全一致才判等
- 字段引用只比名字，不查类型
- 反射字符串只扫源码；没有源码的模组里 `Type.GetType("...")` 查不到
- Harmony 的 `MethodType` 等枚举参数按字节跳过，不参与校验
- XML 里引用未安装模组的类型会给 `warn` 而不是 `error`，这类误报需要人工判断
- `compat_pack` 只把副本放在 `_Compat/`，不会自动装进游戏。副本进 `Mods/` 时原模组必须停用，否则两边 `packageId` 相同会报 `duplicate_package_id`——这是刻意保留的
- `save_upgrade` 只处理 `gameVersion` 和 `modIds`。新版本删掉的 Def 需要占位 Def 兜底，那一步还没做，存档若引用了已删的 def 仍要单独处理

## 隐私

全本地运行，不联网，不上传任何内容。所有缓存写在 `<RIMWORLD_ROOT>\_State\` 下，可以直接删，删了下次自动重建。

## 没包含什么

仓库里**不含**以下内容，请自备：

- RimWorld 游戏文件（`Assembly-CSharp.dll`、`UnityStubs.dll`、`UnityEngine*.dll`）
- 任何模组的 DLL 或 XML
- Harmony 及其二进制（构建时通过 NuGet 引用）
- 其他人的第三方工具或其中任何代码

## 更新记录

`CHANGELOG.md` 英文，`CHANGELOG.zh-CN.md` 中文。一个版本一条：加了什么、修了什么，以及——在关键处——为什么原来的行为是错的。

下载页上的发布说明由 `make-release-notes.ps1` 从这两个文件生成，所以一个 release 会用中英两种语言说清改了什么，而不是一个只有压缩包的空页面。页面同时给出压缩包的 SHA-256；已发布的 release 按不可变处理——对已有 tag 重跑工作流只会构建、并列出前后两个校验值，然后停下。要覆盖得显式传 `mode=replace`。

## License

MIT，见 `LICENSE`。作者：micvchan。

