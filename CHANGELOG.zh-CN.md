# 更新记录

本文件是 [CHANGELOG.md](CHANGELOG.md) 的中文版。版本号、日期、工具名、参数名、枚举值一律不译——它们是公开 API，翻成中文会让调用方对不上。

发布日期用 ISO 格式。版本遵循 [SemVer](https://semver.org/)：工具名与参数名就是公开 API，破坏其中任何一个都算大版本。

**已发布的 release 页面是不可变的，这个文件不是。** 版本发出去之后，正文和附件都保持原样——重传附件正是 v0.3.0 最后带着一个不从 tag 构建的包发布出去的原因。所以发布之后才发现的错，改在**这里**：追加到那个版本的条目里，标 `Archive note`。比最近两个版本更旧的条目会折进文末的折叠块，这样当前的版本读起来清爽，历史又不用删。

版本线本身可以**下架**——第一天那四个页面在 2026-12-01 全部删掉了，tag 保留，因为六小时里发的四个版本描述的是维护者一个晚上的打包过程，不是四个值得下载的东西。下架决定的是「这个页面存不存在」，不是给「留着的那页可以随便改写」开口子。

### 变更 — 第一天的 release 页面已下架

0.1.0 到 0.4.0 是 2026-12-01 06:34 到 13:05 之间发出去的，四个页面当天全部删除；tag 都在，`compare` 链接和 `git log` 照常能用，四份产物留了本地归档，校验值记在这里：

- `0.1.0` — 2,283,218 B，`sha256:6bee1668…`
- `0.2.0` — 2,300,360 B，`sha256:7443119d…`
- `0.3.0` — 2,305,635 B，`sha256:f2409f9d…`（master 构建的那一份，见下面那条）
- `0.4.0` — 2,355,887 B，`sha256:f5a7bb02…`

在有「值得别人下载」的构建之前，不发布；发不发由维护者拍板，不是合并的副作用。下一个版本号等那个构建存在时再定，不按计划继承。


## [Unreleased]

### 修复 — `dev_cycle` 认工程，编译端也改成「没走成工程定义就拒编」

0.7.0 把 `build_mod` 修对了，`dev_cycle` 没跟上：它没有 `projectFile` 参数，也不往 `Source\` 下钻找 csproj，传模组根目录就直接走目录直编，然后一声不响把产物装上——装进去的是 123,392 B、`asmName=MicvChanLoadout`、92 个类型、带 `Program` / `SelfTest` 的那份错产物，而正确的应该是 101,888 B / 85 个类型的 `Loadout.dll`。这是最坏的失败形态：编译没报错、体检也能过，只有进游戏才会错。

- **`dev_cycle` 透传 `projectFile`**（`projectPath` 直接给 `.csproj` 也认），一条命令「编对 + 装对 + 体检」。`build` 节点扩到 `projectFile` / `assemblyName` / `sourceCount` / `buildWarnings` / `note`，编之前就能看出走的是工程定义还是目录直编。
- **多工程又没指定 → 拒编，不猜**：`build_mod` 与 `dev_cycle` 遇到「目录下不止一个 csproj、也没给 `projectFile`」返回 `exitCode -4` / `method refused` / 警告 `refused-multiple-projects`，`note` 里写清为什么（共享源码被多工程 `Include` 时 CLI 的 `Main` 会一起进游戏程序集）和怎么改（把要编的那个 `.csproj` 传进去）。`dev_cycle` 在 build 阶段就停，什么都不装。只有一个 csproj 的模组行为不变。
- **装完对一眼归属**：`dev_cycle` 的 `install` 节点带 `assemblyName` 与 `packageId`，文件名与元数据里的 `AssemblyName` 不一致时落 `assembly-name-mismatch` 警告。
- `build_mod` 的 `refused` 也走单独 hint，不再和普通编译失败混在一句「先按 CS 错误改源码」里。

实测（装载台，1.7）：`dev_cycle` 不传 `projectFile` → `method: refused`、`refused-multiple-projects`、没装；传 `Loadout.csproj` → 18 个源文件、`assemblyName: Loadout`、101,888 B 装上、`packageId: micvchan.loadout`、无 mismatch、`checkMod` 全绿。`extraRefs` 给一个不存在的路径 → `missing-refs` 警告，编译照过。无 csproj 的老工程（`DevProbePatch`）仍走目录直编，1 个源文件、241 引用。

### 修复 — 装完自动收旧备份（每只 DLL 留最近 3 个）

`install_dll` / `dev_cycle` 每装一次就在 `Assemblies` 下留一个 `<名字>.dll.bak_yyyyMMdd_HHmmss`，从来没人收：一个模组调几十次就是几十个同名备份，「回滚到哪一份」变成靠时间戳猜。现在装完顺手收掉，只留最近 3 个。

- 新增 `Services/BackupPruner.cs`，只认**刚装这只 DLL 自己的**备份（`^<名字>\.dll\.bak_\d{8}_\d{6}$`）：同目录里别的 DLL 的备份、人手改名的 `.bak`、`deps.json` 一概不碰。
- 排序按**文件名里的时间戳**，不看 `LastWriteTime`——拷文件会刷新写入时间，名字才是造备份那一刻。
- 装完返回 `prunedBackups` / `keptBackups`，删了谁、留了谁都写清楚；删不掉不抛（安装已经成功），落 `prune-failed` 警告 / `pruneWarning`。保留 3 个这个数与 `MicvChanLoadout\Tools\prune-backups.ps1` 的默认值对齐，那边以后跑不跑都不影响正确性。

实测（装载台，1.7）：连装三次，备份从 2 → 4 → 收到 3，`prunedBackups` 逐次报出被删的 `Loadout.dll.bak_…`，目录最终 `3 个 .bak_ + 当前 DLL`，`Loadout.deps.json` 原样还在；`dev_cycle` 走同一条路径同样生效。

## [0.7.0] — 2026-12-05

> **Archive note**：本版「目录下有多个 csproj 又没指定 → `multiple-projects` 警告并退回目录直编」这条已被 0.7.1 取代：现在直接拒编（`exitCode -4` / `method refused`）。退回直编的产物能加载、能过体检，却把 CLI 的 `Main` 带进了游戏程序集，属于静默出错，不该保留。

### 修复 — `build_mod` 现在认 `.csproj`，多工程布局不会再编出错的产物

改之前它只看目录：「`Source` 下有几个 `.cs` 就全编成一个 DLL」，产物名取模组目录名。四工程布局（游戏程序集 / CLI / 两个共享库，后两个被两边同时 `Include`）按这条规则编出来，`Program.Main` 和整套自检代码会一起进游戏程序集——编得过，但装进游戏是错的产物；名字也是 `MicvChanLoadout.dll`，跟 `About` 要的 `Loadout.dll` 对不上。

- **按工程定义编**：新增 `projectFile` 参数，`projectPath` 直接传 `.csproj` 也认。读 `<Compile Include/Remove>`（含 `..\Other\*.cs` 这类相对通配）、`<AssemblyName>`、`<Reference>/<HintPath>`（`$(GameDir)` 展开成本次的真实游戏目录，其余 MSBuild 属性只落警告、不猜）。没写 `<Compile>` 且 `EnableDefaultCompileItems != false` 的工程按目录递归取，老工程一行不用改。
- **目录下有多个 csproj 又没指定**：落 `multiple-projects` 警告并退回目录直编，把「这样编出来是错的」写在返回里，而不是替人挑一个。
- **返回能自己核对**：`assemblyName` / `projectFile` / `sources[]`（相对模组根）/ `references[]` / `buildWarnings[]`，不用另写脚本查 IL。
- **引用集不再硬编码十来个文件名**：默认吃全量 .NET 参考程序集（`packs\Microsoft.NETCore.App.Ref\<ver>\ref\net*`，找不到退到 `shared\Microsoft.NETCore.App\<ver>`，取最高版本），再用游戏自带的 `Assembly-CSharp` / `UnityStubs` 一类覆盖同名项。原先 `using System.Text.Json` 就 CS0234，还得靠 `extraRefs` 一轮轮补 `System.Text.Private.Xml.Linq` 这种实现程序集。
- **`extraRefs` 写错不再静默**：路径不存在落 `missing-refs` 警告——扫描失败不等于扫描干净。

实测（装载台 `Loadout.csproj`，1.7）：18 个源文件（自有 6 + `Loadout.Sort` 8 + `Loadout.Publish` 4，一个 `Loadout.Cli` 的都没有）、`assemblyName: Loadout`、241 个引用、`exitCode: 0`，产物引用表里正好是 `Assembly-CSharp` / `UnityStubs` / `com.rlabrecque.steamworks.net` / `0Harmony` / `System.Text.Json` / `System.Private.Xml.Linq`。无 csproj 的老工程（`MicvChan17Compat`）与「目录下两个 csproj」两条回归也都跑过。

自己踩的两个坑一并记下，免得再犯：一是「游戏根目录 `*.dll` 全量引用」会把 `zlib.dll`、`steam_api64.dll` 这类原生库喂给 csc，`error CS0009: PE 映像不包含 Managed 中继资料`，一次 270 个引用全废——现在先过一遍 PE 头，只收带元数据的托管程序集；二是 ref pack 的实际布局是 `<ver>\ref\net10.0`，直接扫 `<ver>` 只会扫到 `analyzers` / `data`，落回共享运行时目录，又把 `coreclr.dll`、`clrjit.dll` 当引用引进去。

### 新增 — `new_xml_patch` / `new_texture`：不写 C# 也能加内容

`new_xml_patch` 生成 XML `PatchOperation`（add / replace / insert / remove / setname），xpath 自动拼，`ifMod` 可包成「这个模组在场才生效」，同名文件默认不覆盖。`value` 传了不闭合的片段（`<li>Manufactured`）以前会写出 `<li>Manufactured</value>` 这种非法 XML，补丁加载直接解析失败；现在先试解析，不合法就按标签栈只补缺的闭合，补完再验一遍，闭标签对不上（`<li>A</b>`）返回 `invalid_value_xml`，补过的在返回里标 `valueRepaired: true`。

`new_texture` 在 `Textures/<texPath>.png` 写一张 128×128 占位图，让新 Def 先能加载。只生成占位图，不碰已有贴图——和 RimArcho 的 `manage_textures` 两边并存，`interop_status` 里写明了分工。

### 变更 — `dev_cycle` 装完就体检，`install_dll` 认得出「这不是这个模组的 DLL」

- `dev_cycle` 装完机追加一次整包体检（与 `check_mod` 同一套实现），有 error 就把 `ok` 置 false 并给下一步，不用装完再单独调一次体检。
- `install_dll` 装完读 DLL 的 `AssemblyName`，与文件名不一致给 `assembly-name-mismatch`。**没有**按 packageId 比：packageId 和程序集名不是一对一（`micvchan.loadout` 对 `Loadout`），硬比必然天天误报；`About.xml` 的 packageId 只列出来给人看。
- `interop_status` 的能力表从十项扩到十三项：「运行期控制」补上 `game_status` / `game_launch` / `game_stop` / `smoke_test`，新增「开发脚手架」「XML 补丁生成」「贴图占位」三行，新工具不再是无主之地。
- csc 报错计数改为认 `error CS\d{4}` 本身：中文/繁体环境下本地化输出不带 `文件 : ` 前缀，旧写法会把 270 条 `error CS0009` 数成 0 条，`ok` 是 false 而 `errors` 是 0，自相矛盾。

### 新增 — 一个 stdio→HTTP 桥，让 RimArcho 能坐在另外三个旁边

RimArcho 只有一种传输：`archo mcp`，stdio。只认 URL 的客户端用不了；另起一个 MCP 服务去包它，又等于把 Archo 已经声明过的工具重写一遍。`RimworldStdioBridge` 的做法相反：把下游二进制拉成子进程，以 MCP 客户端身份连上，把 `tools/list` 每条原样镜像到本机——名字、描述、`inputSchema` 都不动，参数和结果逐字转发。对 `archo.exe mcp`（1.1.7）实测：`:8814` 上列出 30 个工具，`guide` 通过桥返回了它那 1476 字符的主题索引。

下游报错会被包成工具结果（`isError: true`）返回，而不是让 HTTP 500——客户端看到的应该是「这个工具失败了，原因是…」，而不是传输断了。要 Archo 那 49 个工具也就一个开关：在 `serve-http.ps1` 的 `archo` 条目 `Extra` 里补 `--tools all`。

从 0.7.0 起发布包里就有这个 exe。之前它只在源码树里：`publish.ps1` 认它，`.github/workflows/release.yml` 不认，于是下载的人拿不到一个 changelog 写着的功能。CI 的三步（build、merge、self-contained）现在都带上它；`ModelContextProtocol.*` 实测与三个服务同版本，合并那步不会报冲突。

### 新增 — 同一份 exe 也能当 HTTP 服务，给只肯填 URL 的客户端用

stdio 要求客户端自己拉进程、接管标准输入输出。不是每个客户端都肯：豆包的自定義聯接器只有一个名字、一个传输类型、一个 URL 和一个 Headers 框，别的一概没有。三个服务现在都认 `--http <端口>`，在 `http://127.0.0.1:<端口>/mcp` 上以 Streamable HTTP 提供同一套工具。实测（真的走 HTTP）：`initialize` 返回 `serverInfo.title`，`tools/list` 拿到的仍是 stdio 那 25 / 25 / 6 个工具，`config` 回 `ok: true` 且内容一致。

`serve-http.ps1` 负责三件的启停与状态（`-Action status` 逐个问 `/health`），返回值之前先等端口真的有应答，并且自动挑较新的那份 exe——自包含的 `dist` 或源码的 `bin\Release`——所以改了代码不会悄悄还在跑旧服务。

只绑回环，没有 token。这个 socket 后面的工具能编译、能往 `Mods\` 装 DLL、能改 `ModsConfig.xml`，边界是这台机器，不是某个 header。stdio 一字未动，仍是默认；`--http` 是唯一新增的开关。

### 新增 — 开发循环合成一次调用，Def / Comp / 补丁骨架都能生成

诊断那半边有五个工具；写模组这半边只有一个 `scaffold_mod`，改一次代码还要手点三步。现在补上四个：

- **`dev_cycle`** —— `build_mod` → `install_dll` →（可选）`smoke_test` 一次跑完，每一阶段给一条结论。不传 `confirm` 只回计划；编译失败在任何文件被碰之前就返回，所以正在跑的游戏不会拿到半份 DLL。拿临时工程实测：编译 398 ms、`install.missing: 0`，有旧 DLL 时自动备份。
- **`new_def`** —— ThingDef / HediffDef / RecipeDef / ThoughtDef / TraitDef / IncidentDef 写到该版本的 `Defs/` 下，同时生成 `Languages/English/DefInjected/<DefType>/` 条目，显示名一开始就能翻。还会回一条该 ThingDef 期望的贴图路径：缺 PNG 是加载期报错，不是编译期。
- **`new_comp`** —— `CompXxx : ThingComp` 加 `CompProperties_Xxx`，另写一份 `Docs/<Comp>.md` 放可直接粘进 ThingDef 的 `<comps>` 片段，并顺带编译 + API 检查。
- **`new_patch`** —— prefix / postfix / transpiler 用**字符串**目标生成，为了写个骨架不必先引用对方程序集。生成完会编译并跑与 `api_check` 同一套目标解析：`Verse.Pawn.TickNope` 在同一次调用里就报 `harmony_missing_member`，不用等运行时才出「undefined method」。

四个工具都拒绝往不存在的模组目录里写，已存在的文件不加 `overwrite` 就跳过。cookbook 中英各补了一节对应做法。

### 修复 — 模组自己打标签时，归属不会再丢

- 模组自己写的那行 `[TeamBuilders] PatchAll warning: …` 没有时间戳，`StripLogPrefix` 会先吃掉行首那一个 `[Tag]`，等 Harmony 解析器拿到时标签已经没了，整组归属变成空（1.6 那份日志就是这样）。现在先从原始行取标签、取最里面那个；只有完全没有标签时才退回栈帧。
- `harmonySkipped` 单独报。`counts.harmonyFailures` 不再把「兼容修复模组已经跳过」的条目混进去，`log` 节也不把它们放进 `top`，抬头和明细因此对得上。
- `full_check` 的 `log` 节现在能归就归：装补丁失败与类型加载失败先按程序集文件名、再按模组名/目录名落到已启用模组上，一次调用就能回答「是谁」，不必再跑 `suspect`；耗时从约 0.8 秒涨到约 1.2 秒。
### 新增 — `suspect` 说出「哪条补丁在装的时候就失败了」，并把 `full_check` 接上日志

以前只认 `Error during patching X :: Sig with: …` 这一种安装失败。Harmony 自己抛的 `HarmonyException: Patching exception in method …` 完全看不见——栈里全是 `0Harmony` 与 CLR 基础设施，按「谁在补这个方法」推不出人，可日志那一行其实已经点名了补丁类和目标方法。

- **`harmonyFailures[]`** — 四种句式各归一档：`il-invalid`（`InvalidProgramException: … stack underflow`，方法体写坏）、`binding`（`Unrelated classes cannot describe the same non-null object`，`__instance` 声明错类型）、`target-undefined`（`Undefined target method` / `TargetMethod()` 返回 null）、`patching`（其余）。每条带 `target`、`patch`（补丁类.方法）、`owner`、`reason`、`mod`、`enabled`。
- **归属靠日志点名的那个全名**：补丁类优先，其次外层抛错的类（静态构造 / mod 类），再退到模组自己打的 `[标签]`。程序集名跟命名空间对不上时，用补丁类短名在 DLL 里找一次，但**必须那个 DLL 真的定义了该类型**（`HasType`）才算数——只「提到过这个名字」的模组记进 `mentionedBy`，不背锅。一行上叠着好几层标签时（`[Verse] [TeamBuilders] …`）取最里面那个；连标签都没有，就用栈顶那帧的命名空间（`at TeamBuild.Mod_TeamBuild..ctor`）顶上。
- **`ArchoMonitor.log` 这种 JSON-lines 会先摊平**：整条异常链塞在 `message` 里用 `\r\n` 转义，不摊平只能看到第一行，既拿不到 `--->` 原因也拿不到补丁类。摊平只对 JSON 行生效，文本日志走原路径。
- **兼容修復类模组抄进日志的「已跳过旧补丁类」单独标 `skipped`**，不进提示、不抬判定。
- **`full_check` 新增 `log` 节**（参数 `includeLog`，默认 true，约 0.6 秒）：报错总数、类型加载失败组数、装补丁就失败组数，加最多 `top` 条明细；日志超过两天没更新就只标 `info`（`stale`），说的是上次启动而不是现在这批模组。

本机实测（`ArchoMonitor.log`，635 条报错）：3 组装补丁失败——自家 `MicvChan17Compat.Patch_VelTranspilerSkip.TargetMethod()` 返回 null（归到 *[MICVCHAN] 1.7 兼容修复*）、*Team Builders* 的 `method null`、以及一条被兼容修復模组跳过的 *RigorMortis* 旧补丁类。`Player.log.try10` 上从 3 组涨到 4 组（多认出 Team Builders），耗时 3.2–3.3 秒，与改前持平；1.6 那份 6388 条日志 2.1 秒。

### 新增 — `scan_dll_behavior` 报告离线 DLL 行为形状

- 新增 build MCP 工具：遍历目录下每个 DLL/.rimunity，对原始字节（Latin1 + UTF-16LE 字符串匹配）匹配起进程、注册表、网络下载、反射加载、原生网络 API、混淆器痕迹等 token。不加载、不执行、不解析 IL。
- 强信号进独立证据桶；弱信号只加权。Harmony、引擎和常见第三方程序集豁免，单独计数。
- 命中只是形状线索、不是判决：加壳/混淆会藏起 token，匹配干净也不等于模组安全。工具离线运行、不上传；可疑文件仍交本机 AV 或人工复核。

### 新增 — 运行时脚本扫描、外联痕迹提取、本地已知坏样本台账

- 新增 `scan_mod_scripts`：把同一套脚本规则套到目录内所有运行时脚本（`.ps1`/`.bat`/`.cmd`/`.vbs`/`.js`/`.py`/`.sh`/`.reg` 等）。只读文本，不执行任何脚本。
- 新增 `extract_ioc`：离线正则从程序集和脚本里提取 URL、裸 IPv4、Telegram 链接/机器人端点、Discord/Slack webhook。webhook/Telegram/裸 IP 靠前，良性域名标记后置；不查信誉。
- 本地 `_State/known-bad.json` 台账（SHA-256 / 工坊 ID / packageId，人工维护）命中标记：`scan_dll_behavior` 按文件哈希、`check_shadow` 按 packageId 与工坊 ID 比对。台账只存本机、不入库不上传；缺失或读坏按空清单降级，不会卡住扫描。
- 三项均离线运行、不上传；命中仍是线索，不是判决。

### 变更 — 扩充离线形状覆盖，收紧脚本/IOC 误报

- `scan_dll_behavior` 补打包器/混淆器痕迹（UPX / Themida / VMProtect / ASProtect / MPRESS / PECompact / Enigma、Confuser 变体、Babel）、原生进程/下载/注入 API（`CreateProcess`、`URLDownloadToFile`、`WinHttpOpen`/`WinHttpConnect`、`CreateRemoteThread`、`WriteProcessMemory`），以及经验证的第二个 MZ/PE 内嵌镜像校验；其余原生内存/套接字/加密 API（`VirtualAlloc`、`WSAStartup`、`socket`、`connect`、`CryptEncrypt`）只作弱信号。
- 内嵌镜像检测会按第二个 `MZ` 的 `e_lfanew` 再校验 `PE\0\0` 签名，避免把填充/资源里偶然的字节对误判成内嵌可执行文件。
- `scan_mod_scripts` 补 Python/shell 执行与下载 token（`os.system`、`subprocess`、`__import__`、`urllib`、`requests`、shell 管道给 `bash`/`sh`/`cmd`/PowerShell）、动态 `eval`/`exec`/`compile`、base64 解码与 shell `source`；注释行（`#`、`//`、`::`、`'`、`REM`）先跳过再匹配。
- `extract_ioc` 把紧邻版本元数据（`AssemblyVersion`/`FileVersion`）的 IP 标为 `benign`；版本字样先去掉 UTF-16 空字节再匹配，回环与私网段此前已标良性。良性域名后缀按点分隔边界匹配，把良性词拼进前缀的仿冒域名不会被压到良性后面。
- 各项仍离线运行、不上传；命中仍是线索，不是判决。

### 修复 — `suspect` 的 `top` 被夹在 5 条，多出来的根因根本看不见

`topErrors` 原来写死 `Take(Math.Min(5, top))`，传 `top=20` 也只出 5 行；`typeFailures` 另有自己的 `Take(6)`。改之前那份 257 条报错的日志实际归成 41 组，但无论怎么传参只能看到 5 组——中间那些「只有 2 条的静态构造失败」和 `TypeLoadException` 永远露不出来。

- `topErrors` 与 `typeFailures` 都按 `top` 出，`Math.Clamp(top, 1, 50)`；默认仍是 10。
- 新增 `errorGroups` 与 `typeFailureGroups`（真正的组数），被截断时在 `next` 末尾直接写「共 N 组，只列了前 M 组，要看全调大 top」——不再让「列了 5 条」冒充「只有 5 条」。
- `top` 参数说明改成它同时管候选目标、报错分组与类型加载失败三处。

`Player.log.try10` 实测：`top=3` 出 3 组、`top=5` 出 5 组、`top=20` 出 20 组（`errorGroups` 恒为 41，`typeFailureGroups` 恒为 11），耗时 2.58–2.68 秒，与改动前持平；1.6 那份 6388 条报错的日志仍是 6 组、6382 条 NRE 单独一条。

### 修复 — `topErrors` 把一次故障数成三遍，还把词切成两半

RimWorld 报一次 Def 加载失败会打一串：外层 `Exception loading def from file (unknown): …` 加两条内层消息。按「消息前 160 字」分组，于是同一起 42 次被拆成 14/14/14 三行；而那 160 字的硬切还常切在半截单词上，行尾出现 `Verse.Int` 这种东西。

- 分组键改成**异常类型 + 对象**，不再用原文前缀。对象取「第一个像类型/Def 名的引号内容」（优先带点的），于是 `SpacerSpacer` 的三种写法并成一条 `count: 42`，而 `CombatExtended.ToolCE` 和 `CombatExtended.LoadoutPropertiesExtension` 因为对象不同仍是两条。
- 没有对象时退化成「异常类型 + 类型之前的文字」，所以不同模组各自的空引用不会被糊成一条：1.6 那份日志里 6382 条 NRE 仍是一条，和改动前一致。
- 每条新增 `variants`（并了几种写法）和最多两条 `examples`，合并不等于把原文藏起来。
- 展示截断改成按词边界并加省略号；解析时保留 400 字而不是 160 字，好让截断有地方落。

`Player.log.try10`（257 条报错）实测：TechLevel 那三行 14 并成一行 42，`IndustrialIndustrial` 同样并成 39，两个 CombatExtended 类型缺失仍是独立两条。`suspect` 在这份日志上仍约 2.7 秒。

### 新增 — `suspect` 能说出「哪个模组的类型加载不了 / 静态构造炸了」

这两类错从来不落在补丁栈上：栈里只有引擎帧和模组自己的初始化代码，于是「谁在补这个方法」这套推断完全没有落点。但日志那一行本身就点了类型名，往往还带程序集名，这够用了。

- **`typeFailures[]`** —— 按三种句式各收一条：`Could not load type 'X' from assembly 'Y'`、`Error in static constructor of X: …`、`Error in <模组>, assembly name: A, method: T:M, exception: …`。每条带解析出的 `mod`、`packageId`、`dll`、`enabled`，能查的还带 `typePresent`。
- **解析分三层**：先查启用中的 DLL（程序集文件名精确匹配），再查本地停用的模组，最后查工坊索引；后两层用「去掉点与大小写后比对包名/目录名」的模糊匹配——`AlentuonsInterfaceDock` 对 `Alentuon.InterfaceDock` 只差一个复数，纯子串匹配正好漏掉。
- **`enabled: false` 是答案，不是解析失败。** 当前 1.7 日志里这两条都是「模组启用时留下的旧账」，明说比含糊说「没认出归属」有用。
- **`typePresent` 把两种完全不同的 bug 分开**：那个 DLL 里真的没有这个类型（编的是别的游戏版本，或它依赖的东西没了），还是类型在、挂掉的是它引用的别的东西。只在类型名带命名空间时才查——日志 `method:` 字段经常只写类名，拿类名比全名会造出「DLL 里没有」这种假阴性。
- 这几条提示排在「按补丁重叠反推」**前面**（前提是没有补丁安装失败），点名的比推断的可信。

本机实测：1.7 日志给出 *Alentuon's Interface Dock*（`Alentuon.InterfaceDock.IDockPanel`，未启用，类型在）和 *Spotted (Continued)*（`Spotted.Harmony.Patcher`，启用中，类型在）；1.6 日志给出四条 `Error in <模组>…` 加 Targeting Modes 的静态构造。12k 行日志跑 3.3–3.7 秒，和改之前基本一致。

### 修复 — 只发旧版本目录的模组整个看不见，抢同一处的另一方也叫不出名字

同一个现象背后是两个 bug：明明存在的冲突，`suspect` 报 `transpilerConflict: false`。

**那个模组根本没进扫描。** `ActiveDlls` 只认模组根目录和「名字正好等于当前版本」的子目录，别的版本目录一律当旧版本遗留丢掉。但游戏在没有当前版本目录时会回退到「不高于当前版本的最高那个」——这正是「About 声明支持 1.7、却只发 `1.5`/`1.6` 程序集」的模组能在 1.7 上跑起来的原因。新增 `FallbackVersionDir` 找出那个目录，`ActiveDlls` 把它留下，补丁索引在这台 636 模组的机器上从 470 涨到 **646** 个 DLL，也就是 176 个此前从没被索引过的程序集。

**那条补丁不在补丁表里。** 静态提取只读 `[HarmonyPatch]` 特性；在构造函数里手写 `harmony.Patch(..., transpiler: ...)` 的模组自然什么特性都没有。但装补丁失败那行日志点了目标方法名，于是 `alsoPatchedBy` 多了第二个来源：哪些启用模组的程序集里出现了这个方法名的字符串。

- 现在每条 `alsoPatchedBy` 都带 `evidence: "patch-table" | "dll-strings"`，`verdict`/`next` 会说明自己靠的是哪一路，不再把推断说成查表结果。
- **`likelyTranspiler` 必须收紧。** 最初的规则是「这个 DLL 里有名字带 `Transpiler` 的方法」，结果命中了只是调用该方法的 More Faction Interaction (Continued)。现在要求那个 `*Transpiler*` 方法挂在「类型名里含目标类型名」的类上（`Patch_Pawn_RelationsTracker.Transpiler` 对 `RimWorld.Pawn_RelationsTracker`）——AnomalyPatch 手写注册的正是这个形状。
- **字节搜索自己也有个假阴性**：按标识符边界判断的前提是名字从字符边界开始，可 .NET 元数据 `#US` 堆里每个字符串前面是长度前缀字节，那个字节可能正好是 ASCII 数字（`0x38` 就是 `"8"`），真命中被判成「更长的名字的一部分」丢掉。旁证这条路改成裸字节搜索，Def 名那条路保留边界判断。

拿真实 `Player-prev.log` 实测：`alsoPatchedBy` 点名 `1trickPwnyta's Anomaly Patch`（`dll-strings`、`likelyTranspiler: true`），`transpilerConflict` 为 `true`；More Faction Interaction 单独列出、`likelyTranspiler: false`，并附一句「别一起停」。12.5k 行的日志跑完约 3.5 秒。

### 新增 — `suspect` 听得见「装补丁的时候就炸」

有一类报错，日志自己直接点名了凶手，以前却是盲区。Harmony 装补丁失败时会打：

```
Error during patching RimWorld.Pawn_RelationsTracker :: Single SecondaryLovinChanceFactor(Verse.Pawn)
  with: pre  | post: Void SecondaryLovinChanceFactorPostfix(...) | trans: IEnumerable<CodeInstruction> ...
```

它下面那串栈全是 `HarmonyMod` / `HarmonyLib` / CLR 的帧，按「排除基础设施」的口径一个都不剩；而这一行本身又不含「Exception」字样，签名解析直接跳过了它。

- **`patching[]`** —— 每次安装失败一条：`target`、`signature`、`kinds`（只算真挂上的那几种，Harmony 在没有 prefix 时会打一个空的 `pre` 标签）、`errorType`、`error`，以及 `patcher`——拿栈里第一个帧的命名空间根去对已启用模组的程序集名（`AlienRace.AlienHarmony` → `AlienRace.dll` → Humanoid Alien Races）。`alsoPatchedBy` 列出同一条目标上的其它启用模组，`transpilerConflict` 在其中也有人补 transpiler 时为真。
- **verdict 与 `next` 优先说这个**：两个 transpiler 改同一条指令，各自都假设「我拿到的是原版 IL」，谁后装谁就把对方塞进去的调用喂错参数类型。提示直接让人停一个再跑，而不是从头二分。
- **`IsErrorHead` 改成先剥 `时间戳 + 级别 + [Tag]` 再判断**——以前是拿原始行判断，于是 `Error during patching …` 永远匹配不上，而 `Exception in SetupToils for pawn …` 能匹配纯属侥幸（时间戳里正好有冒号）。现在这两类都是显式认的，Verse 那几条不带 Exception 类名的兜底文案也写进了规则。

拿真实 `Player-prev.log` 实测：工具现在会说「Humanoid Alien Races 正在给 `RimWorld.Pawn_RelationsTracker.SecondaryLovinChanceFactor` 装 postfix+transpiler 时被 JIT 拒收」——这一串手查时开了一整轮 ILSpy 才对上。`ArchoMonitor.log`（JSON-lines、没有安装失败）结论不变。

### 新增 — 四个工具，回答「那我现在该干什么」

- **`full_check`**（loadout，21 个工具）——一次调用跑完第一个问题真正需要的四件事：排序、packageId 顶替、内容指纹、最新存档。返回 `level`（`blocking` / `review` / `clean`）、每项一段摘要，以及排好序的 `next`。维护者这台 1.7 上：813 ms，`blocking`，排序硬错误 2 条、警告 1 条、例外 1 条、顶替 218 组、无指纹台账、最新存档 `安哈特.rws` 631 个模组匹配。每段走的都是对应单工具同一份代码，数字不会两处不一致。
- **`check_assets`**（loadout）——贴图引用对着磁盘核。索引原版资产（`Assets.zip`：Core 一份，每个 DLC 各一份）与所有启用模组的 `Textures`，再走遍 Defs 里的 `texPath` / `texturePath`。报缺文件、大小写不符、0 字节、被多个模组同时提供，并按模组汇总（`missingByMod`）。1.7 实测：23,886 个 def 文件、64,630 个贴图文件、36,628 条引用 → 缺 1,531、大小写不符 25、多模组重复 448，约 12 秒。缺图在游戏里就是粉图/白图，日志只会说一句「找不到纹理」。
- **`emit_client_config`**（loadout）——生成三个服务的 `mcpServers` 片段，`RIMWORLD_ROOT` 填好，按运行中的服务逐级往上找 exe（源码检出时三个 `bin/Release` 都能找到），并说明各客户端该贴到哪。只出文本，不写任何客户端配置。
- **`report_bundle`**（log，6 个工具）——把一次分析合成可直接粘贴的 Markdown：整体统计、高频签名（带指向模组与置信度）、可疑模组表、排好序的下一步。就是为「把日志贴出去求人看」这个场景做的。只读。

### 变更 — `suspect` 拿两份真实崩溃日志重测了一遍

第一版是在「全是加载期噪声」的日志上调的，问题一上真实 `Player.log` 就露了：榜首是 `Verse.Log.Error`，因为每条崩溃栈都是先打日志，而日志器又被好几个模组补过。由此改了三处：

- **日志器与基础设施帧一律排除**——`Verse.Log*`、`Verse.AI.JobUtility`（错误恢复的包装方法）、`HarmonyLib.*`。崩溃栈最上面那几帧是报信的人，不是嫌疑人。
- **栈里的 Harmony 标注当成一等证据**。有些日志带 `- POSTFIX RunAndGun: Verse.AI.JobDriver.SetupToils <- ...` 这种行，现在解析成 `annotated`（模组、类型、目标、命中数），优先级高于其他一切，包括 RimArcho 的 `roles`。补在 `HarmonyLib.*` 或 `Verse.Log*` 上的标注直接丢掉——补在日志器上的补丁每条栈都有，说明不了任何事。
- **`topErrors` 原样列出前几条报错头**，顺手剥掉 `2026-12-03 17:43:54.301 ERROR [Verse]` 这种前缀，重复的自然并成一条。没有重叠时不再只说「没有候选」，而是把报错念出来——`TypeLoadException` 里那句 `AlentuonsInterfaceDock` 就是这么被读出来的。

两份真实日志，都来自这台机器：

- `Player-prev.log`（12,486 行）：判定 `Achtung` 在 `Verse.AI.JobDriver.TryActuallyStartNextToil` 上（FINALIZER/PREFIX），外加 `RunAndGun` 与 `YokaiVillage` 在 `Verse.AI.JobDriver.SetupToils` 上的 POSTFIX——正好是 `HaulAIUtility.IsInHaulableInventory` 那个 NullReference 底下压着的那一对。13 条签名，3.0 秒。
- `Player.log`（11,075 行）：没有标注、也没有重叠；判定是「不是补丁重叠问题」，`topErrors` 念出 `System.TypeLoadException: Could not load type 'Alentuon.InterfaceDock.IDockPanel'` ×2、`ReflectionTypeLoadException ... LeaveItToPros`，以及 `TeamBuilders` 因为缺参数 `c` 跳过补丁。对这份日志来说，这就是诚实的答案。
### 新增 — `doctor`，以及一个能直接发给「没装 .NET 的人」的包

- **`doctor`**（loadout，25 个工具）——第一次用先跑的自检。报告：`RIMWORLD_ROOT` 解析到哪、`<根>\<版本>\Data` 与 `Mods` 在不在、认出多少个模组、来自哪个源（`mods_dir` / `workshop`）、有几个 `.rws` 和最新的是哪个、`suspect` 会读哪份日志、最后写入时间、`_State` 能不能写、手上这个 exe 是自包含单文件还是框架依赖版。返回 `ok` / `warn` / `fail` 和排好序的 `next`；除一个写完立刻删掉的探针文件外不写任何东西。本机实测 84 ms，除了一条它本来就该说出来的事实——源码构建仍然需要 .NET 10——全部通过。

  这一条是针对发布帖下那两句评论做的：「先说装 .NET 10，一半人看到这句就关了」，以及「从哪进啊，我下了 1.1.7 没找着按钮」。按钮确实没有，因为这些都是 stdio MCP 服务；诚实的做法是把它写清楚、给一个不需要运行时的包，再给一条命令回答「路径对不对」。
- **`publish.ps1`**（仓库根）——`dotnet publish` 加 `PublishSingleFile`、`SelfContained`、`IncludeNativeLibrariesForSelfExtract` 和压缩：三个单文件各约 37 MB，附 `SHA256SUMS.txt` 与一个 zip。实测 37.5 / 37.2 / 37.2 MB，每个工程 4–8 秒，zip 共 96.5 MB。单文件版跑 `doctor` 冷启动 1.06 秒（第一次要自解压），并且能正确认出自己是自包含版。
- **`docs/getting-started-zh.md`**（中英各一份）——新增第 0 节：解压、把 `RIMWORLD_ROOT` 指到**包含** `1.7\` 的那一层、把 exe 接进客户端（或者让 `emit_client_config` 直接打出那段配置）、跑 `doctor`。也明说了没有窗口、没有按钮这件事。

`doctor` 判断单文件的方式是看同目录有没有 `RimworldLoadoutServer.dll`，而不是读 `Assembly.Location`——后者在单文件里恒为空，这个走法先换来一条 IL3000 警告才被换掉。
### 新增 — `suspect`：把报错栈放到补丁表旁边

- **`suspect`**（loadout，24 个工具）——「200–400 个模组里到底哪个在搞我」这个问题的入口。按修改时间找日志（`<root>/<版本>-SaveData/Player.log`、RimArcho 的 `ArchoMonitor.log` 与 `-prev`、`RimDoctor/Logs/*.log`、LocalLow 的 `Player.log`），Unity 明文栈和 RimArcho 的 JSON-lines 都读，只保留落在「别人补过的方法」上的栈帧。目标精确相同给满权重；只是撞上同一个**类型**的别的方法的，降权并标 `match: sameType`；warning（不是 `Exception` 开头）的栈只算异常栈的四分之一。每条候选都带原始报错文本，可以拿去反驳，而不是只能信。

  更有用的那一半：日志是 RimArcho 的话，里面本来就带 `context.relatedModIds` 和 `roles`——哪个模组在补的那一侧、哪个只是出现在栈里。这部分作为 `attribution` 输出，另加 patch→stack 配对 `pairs`；它比从补丁表反推更可信，两者冲突时看 `note` 的说明。维护者这台 1.7 上：530 行、524 条报错、413 个非引擎栈帧、其中 9 个能找到补丁，2.7–3.0 秒。日志自己把 Loading Progress 标成 167 条报错的补丁方、把 `local.micvchan.compat17` 标进 176 个栈——正是没有这半边时只能靠猜的那一对。

  明确不做的：运行中拦截错误（那是 Harmony 补丁类模组的活）、自动二分启动游戏（rimbisect 已经做了）、以及判定某个补丁「写错了」——栈落在原版方法上只说明补丁在这条路径上，不说明它是 bug 源头。`ArchoMonitor.log` 还被 RimArcho 占着时，用 `FileShare.ReadWrite | FileShare.Delete` 打开；真打不开就返回 `{error: "log_read_failed", log}`，而不是抛一段读取器自己的栈。
### 修复 — `check_shadow` 把 junction 当成第二份副本

- `Mods\` 下有些目录是指向 `steamapps\workshop\content\294100\<id>` 的 junction，同一个物理目录被两条路径各枚举一次，就成了两份副本——573 组 `high` 里有 355 组是假的。`BuildShadow` 现在先按解析后的真实路径（`DirectoryInfo.LinkTarget` → 全路径 → 小写）在组内去重再分组：**573 → 218**。剩下 218 组是真的两份物理副本（本地 `P_<id>` 移植包对着工坊原件），这正是这个工具该报的状态。`full_check` 沿用修正后的口径。

### 变更 — `check_assets` 自己也吃了三轮药

- 原版打包条目的名字是 `Foo.png.dds.split` / `Foo.psd.dds.split`，DLC 的 zip 又去掉了 Core 才有的 `Resources/Textures/` 前缀。两处都剥掉再比对，缺失数 3,486 → 3,009 → 2,114。
- `Graphic_Random` 的 Def 把 `texPath` 指到**目录**，文件是 `<path>/<末段>A…D`；解析器现在也试这个形状（`Graphic_Multi` 另有 `_north/_south/_east/_west`），并且不再让 `Mods\P_<id>` 与它的工坊副本按 packageId 重复扫。缺失 2,114 → **1,531**。
- `duplicatePaths` 不再把「模组覆盖原版贴图」算成重复——那是常态。现在只算两个及以上**模组**提供同一路径：1,012 → 448。
- 抽查过，是真缺不是解析噪声：`VanillaExpanded.VFEPropsandDecor`（484 条）引用的 `Things/Wrecks/Wreck_T3*` 只在装了载具包时才有，磁盘上确实找不到。

### 新增 — 再来两个，补上前四个答不了的两个问题

- **`save_defs`**（loadout，23 个工具）——存档对着配置核：`.rws` 里每一处 `<def>` 对上 Core、各 DLC、启用模组的 Defs 与 Patches 里的 defName，缺的那些再回头指到「已安装但没启用」的模组。游戏在代码里现造的 def——`Blueprint_*`、`Frame_*`、`Corpse_*`、`Meat_*`、`Aptitude*`、`Techprint_*`、`ChemicalDependency_*`、`AddictionImmune_*`——单独标成「生成」，不算坏。1.7 实机存档（631 模组）：108,235 处引用归并成 2,298 个不同 def，定义清单 29,189 个文件里 54,617 个 defName，缺 77 个，其中 76 个是代码生成，真孤儿 1 个（`BB_BunkBedTripleGuest`）。约 9 秒，全是读 XML。
- **`patch_overlap`**（loadout）——从 DLL 元数据里读 `[HarmonyPatch]` 算 Harmony 重叠，不加载、不运行任何程序集：1,133 个 DLL（按版本目录筛过、junction 折算成一份物理副本、`Source/` 下的构建产物跳过）→ 552 个带补丁的 DLL、2,306 个目标、6,362 条补丁。493 个方法被两个以上模组补，205 个被三个以上补。这里排头的：`Verse.Pawn.GetGizmos`（16 个模组）、`Verse.Pawn.Kill`（14）、`RimWorld.PlaySettings.DoPlaySettingsGlobalControls`（11）。prefix / postfix / transpiler 从特性读，也从 `PatchAll` 隐式绑定的 `Prefix` / `Postfix` 方法名读。首扫约 3.8 秒，之后约 3.0 秒。

### 变更 — 一个缓存索引，替代 1,400 个小文件

- 原来每个 DLL 写一个 JSON，每次调用再把这堆文件全打开一遍：`patch_overlap` 的 7.6 秒大半花在遍历目录和开文件上，不是读元数据。现在是一个 `_State/loadout/harmony/index-<version>.json`，用「每个文件 path|size|mtime」的签名判断是否复用；遍历模组时跳过 `Textures` / `Sounds` / `Languages` / `Defs` / `Patches` / `Source` / `obj` / `.git`。8.7 秒 → 冷启 3.8 秒、命中 3.0 秒；DLL 数 1,403 → 1,133，因为 `Source/*/bin` 和 `obj` 里的构建产物游戏根本不会加载。

### 修复 — `save_defs` 和 `patch_overlap` 原先自己标出来的两个边界

- **`save_defs` 现在能指出「这个 def 是模组在代码里起的」。** 一个缺失的 defName，如果命名族解释不了、也不在未启用模组里，就去当前配置实际加载的每个 DLL 的字节里找它：UTF-16 字面量（编译器放在 `#US` 堆里的那种）和 UTF-8 常量（`const string` 落在 `#Blob` 里的那种）都查。命中就标成「模组代码生成（模组名）」并从 `unexplained` 里扣掉；新增 `codeGeneratedInMods` / `codeDlls` 两个字段说明归属了几条、读了多少个 DLL。查找带前后边界判断，`BB_Bunk` 不会命中 `BB_BunkBedTripleGuest2`。本机 1.7 存档：读 469 个 DLL 约 1.6 秒，一条也没归属——`BB_BunkBedTripleGuest` 确实不在任何已安装程序集里，所以那一条仍然是真孤儿，这就是诚实答案。
- **`patch_overlap` 现在能看见手写的补丁。** `harmony.Patch(...)` 不带特性，只能进 IL 反推：没引用 Harmony 的 `Patch` / `PatchAll` / `CreateClassProcessor` 的程序集整份跳过（正是这一层便宜筛选让这趟扫描开得起），命中调用之后才把方法体里的 `ldtoken` 操作数解析成 `Type.Member`。这类条目标 `manual`，同目标已有特性条目就并进去。它是字节级扫描、不是完整 IL 解码，所以输出里的 note 写明了这一点；新增 `manualTargets` 统计含 `manual` 的重叠组数（这台机器上 5 组，例如 `RimWorld.ForbidUtility.IsForbidden`，既有 transpiler 特性又有一处手写补丁）。
- 特性条目之间不再按目标合并：同一模组对同一方法写两个 prefix 就是两条，和以前一样。只有 `manual` 会折进去。

### 更正 — DLL 统计把每个版本的副本都算了一遍

- 两个工具都会把 `1.7` 旁边 `1.1` … `1.6` 目录里的 DLL 一并算进去（老过滤器只认 `1.4`–`1.7`，而且拿绝对路径匹配，路径里带着游戏根 `E:\RimWorld\1.7`，根本分不清版本目录和根目录）。像 HugsLib、Achtung、RangeFinder 这种每个游戏版本各带一份程序集的，被重复数了好几遍。
- 现在按游戏的规则解析：有 `LoadFolders.xml` 就只读它给当前版本列的子目录（外加根目录），没有就只读根目录和当前版本目录；版本目录名带不带 `v` 前缀都认。结果：实际加载 **469 个 DLL**，不是 1,133 个，其中 244 个带补丁（占比 52%，和以前一致——减少的是版本副本，不是覆盖）。
- 更正后的 1.7 口径：**469 个 DLL → 244 个带补丁 → 1,946 个目标 → 2,836 条补丁；372 个方法被 2 个以上模组补，132 个被 3 个以上补**。排头：`Verse.Pawn.GetGizmos`（13 个模组）、`Verse.Pawn.Kill`（12）、`Verse.Game.FinalizeInit`（10）。冷启 2.7 秒，命中缓存 2.4 秒。

### 新增 — `full_check(deep=…)` 把两项深检并进来，可以只挑一项

`full_check` 加了 `deep`，不是开关而是档位：`off`（默认）、`defs`、`patches`、`both`。默认关，因为它不是同一个量级的开销：原来那四件事读的是 XML 元数据和存档头，这一对要读存档里的 Def 引用和每个启用程序集的 IL。只想要存档对账、不想多等一次扫 DLL，或者反过来，就是这个分档的用处。

- `defs` 段——跑 `save_defs`，只留摘要：存档引用的 def 里有多少没有定义、其中多少是代码生成的（游戏或模组）、多少能指到「装了但没启用」的模组、多少谁都解释不了。只有最后一类会把这一段抬成 `warning` 并给一条 `next`；解释得通的缺失不算错。前五条明细直接内联。
- `patches` 段——跑 `patch_overlap`，只留摘要：扫了多少 DLL、多少目标、多少条补丁、多少方法被 2 个以上模组补、多少被 3 个以上补。固定 `info`——补丁重叠是风险信号，不是判定，372 处重叠的整合包照样能稳定运行。最热的五个目标连模组清单一并内联。
- 两段都是调现成工具拿结果，不是抄一份逻辑，所以 `deep` 跑出来的数字和单独调 `save_defs` 不会不一致。

每段自己带 `elapsedMs`，账可以分开算，不用只盯着一个总数。

维护者这台 1.7（631 个模组）实测：`off` 0.5 秒，`defs` 10.9 秒，`patches` 2.5 秒，`both` 13.2 秒——defs 那段是 469 个 DLL 的字节级搜索，patches 那段走的是热缓存。结果：`blocking`，77 个缺失 def 里 1 个解释不了，372 个重叠目标里 132 个被 3 个以上模组补。给一个认不出的值不会报错：按 `off` 跑，并在 `next` 里说一声。
## [0.6.0] — 2026-12-02

### 变更 — 改用 net10.0，并提供不用装运行时的下载

- **三个工程全部改为 `net10.0`**（原 `net8.0`），两个 workflow 都钉 `dotnet-version: '10.0.x'`。动因是安装成本：`RimworldDataServer` 本来就是 `net10.0`，为它装过 .NET 10 的机器仍然启动不了这三个——`runtimeconfig.json` 要的是 `Microsoft.NETCore.App 8.0.0`，而 roll-forward 默认不跨大版本，除非显式设 `DOTNET_ROLL_FORWARD=LatestMajor`。现在整套只占一条运行时线。验证方式是逐个启动构建好的 server 读 `tools/list`：5 / 18 / 16 个工具。
- **release 现在有两个附件。** `-win-x64.zip` 仍是框架依赖（约 2 MB，需要 .NET 10 运行时）；`-win-x64-selfcontained.zip` 是每个 server 一个单文件 `*Server.exe`，运行时打在包里（约 100 MB）。两者同一次运行、同一个 tag 构建。不可变保护现在分别跟踪两个文件名，对已发布 tag 手动跑仍然什么都不覆盖，两个 digest 各报一次。
- **文档统一写 .NET 10**：双语 README、CONTRIBUTING、getting-started、beginner-guide、与 DataServer 搭配页、安全说明。
- **README 的 `rimworld-loadout` 工具表补上了服务端实际有的工具**：13 → 18 行；`workshop_info`、`av_check`、`av_scan_all`、`interop_status`、`set_interop` 早就发了，文档里一直没有。

**Archive note（2026-12-02）。** v0.6.0 下载页的校验值单元格把文件名和体积一起重复在了哈希前面——打包用的函数把它的控制台输出连同 digest 一起返回了，页面两行都印了出来。哈希本身是对的，核对用这两个值：

- `rimworld-mcp-v0.6.0-win-x64.zip` —— `6a6b205891db238a6031266d003c84ef87bdb70e72276aa37a1541a19004ee1c`（1.90 MB）
- `rimworld-mcp-v0.6.0-win-x64-selfcontained.zip` —— `4bc60de1492dbd054041b9dd988a2210ac321c09bc7911926e52789267b0fc2d`（98.62 MB）

workflow 现在只返回哈希。页面正文已于 2026-12-02 更正——只改文字：两个附件一个字节都没动，页面上现在印的就是上面这两个校验值。

## [0.5.2] — 2026-12-02

### 新增 — 顶替分组并入工坊副本，以及批量 AV 扫描

- **`check_shadow` 把工坊副本并入撞车分组。** 此前只对版本 `Mods` 目录分组；现在 Steam 工坊 `content/294100` 的副本也纳入，跨目录顶替（一份在工坊、一份在本地，或两份都在工坊）会被摊开而不是漏掉。每条副本标注 `source`（`mods_dir` / `workshop`）。
- **新增 `av_scan_all` 工具。** 遍历所选模组的代码与可执行文件（DLL/.rimunity/exe/scr/com/pif/msi/cpl），串行走同一套带本地缓存的杀软判定。默认关闭（`RIMWORLD_AV_CHECK=1` 才调引擎）；引擎命中仍是弱线索，不能单独定高危。

## [0.5.1] — 2026-12-02

### 修复 — 缓存层改为降级而非抛异常

两个缓存装饰器 `CachedAvVerdictSource` 与 `CachedWorkshopSource` 都把台账路径解析与缓存读取包进防御性 try/catch：文件读不到（被隔离/锁定、拒绝访问）或缓存目录不可写时，缓存层跳过缓存、直扫内层源，本次结果也不落缓存。此前 `File.OpenRead`、缓存目录或台账失败会穿透到 MCP 工具调用，而不是返回带不可用原因的判定/信息。编译保持 0 警告 / 0 错误。

## [0.5.0] — 2026-12-02

### 新增 — 实测工坊字段、等级/更新日志页面兜底、AV 判定本地缓存

- **工坊 API 字段已联网实测。** 匿名 `GetPublishedFileDetails` 返回标题、作者、订阅、收藏、浏览量、时间戳和标签；**不**返回好评/差评与评分，这些字段留空。既有 `commentsOpen` 兜底已对着真实详情页确认命中。
- **资料页与更新日志兜底。** 资料页取作者等级（`friendPlayerLevelNum`）；显式隐私档位匿名读不到，只有等级渲染出来才记 `public`，否则留空。变更日志页取条目数（更新标题数）与不同日期数（按每条 `<p id="unix 时间戳">` 转 UTC 日期去重）。
- **AV 判定本地缓存。** `CachedAvVerdictSource` 包住 Kaspersky 源，按文件 SHA-256 把判定存到 `_State/av/<hash>.json`（7 天 TTL）；同一文件不重复扫描，文件内容一变哈希就变、会重扫。缓存只存本机判定结果，绝不上传。AV 仍是按文件按需调用，不对整个模组列表批量跑。
- **仍然够不着。** 公开跨站警告检索不做自动化（没有稳定的公开搜索）；账号归属或作者盗号无法从本地/公开元数据核验。真实恶意样本的威胁名布局仍未复核——EICAR 是非恶意测试串。

### 新增 — 628 个模组两轮验收的运行期错误台账

`docs/runtime-errata.md` / `docs/runtime-errata-zh.md`（wiki `Runtime-Errata` / `Runtime-Errata-zh`）把一次完整的 1.7 验收写成数字而不是印象：启动、载入 1.6 写出的 72 MB 存档、3 倍速跑九个游戏小时、退出到桌面，两轮——干净退出，`Application Error` 事件 0 条，`InvalidProgramException` / `TypeLoadException` 均为 0。

其中两条结论比这次测试本身更有用：

- **Vulkan 降级会一级级往下锁，而且不是驱动的锅。** Waylith 在配置目录旁维护 `VulkanFallbackStage.txt` 与 `VulkanInit.pending`；初始化失败会把 stage 往上抬（0 → 2 → 3），并把自带的 `vulkan-1.dll`（1.4.363）换成系统的（1.3.261）。但**正常**退出也会把 `pending` 留成 `1`，下一次启动据此判定"上次死在 Vulkan 初始化里"，于是再抬一级，直到回不来。启动前把两个文件都写成 `0`（是写，不是删：删掉的会被 Steam 云在几秒内复原，改过内容的不会），两轮都稳在 stage 0 加自带 loader。
- **244 条 ERROR，载入之后只剩 1 条。** 全部集中在载入的那两秒里，之后七分钟只产生一条。其中约九成是同一个动画目录被多个种族模组按素体各注册一次——代价是载入时间和内存，不是崩溃源。页面上写清了哪些签名值得归因、哪些不值得，以及最花调试时间的两种失败形态：硬编码 1.6 IL 偏移的 transpiler 用 `InvalidProgramException` 打掉整个方法，以及打在模组 DLL 方法上的 Harmony 补丁装得干干净净、日志一声不响，然后被内联掉。

同时把"明确不修、原因如下"的条目也写了进去——错误数下降不算修复生效的证据，同一个场景行为正确才算。

### 新增 — 邻居更强时，工具可以退场

GitHub 上 `rimworld mcp` 已经有 47 个仓库，其中好几个覆盖了这套工具覆盖的地面：RimArcho 排序并保存同一份 `ModsConfig.xml`；RimSage（104★）与 Subcore 回答 Def 和源码问题比任何 XML 扫描都准；RimDocPlus 做静态排序分析加逐模组调用栈归因；Rimmerge 维护带持久决策的冲突台账。重叠本身不是问题——同一个问题有两套答案才是。

现在由 `<root>/_State/mcp-interop.json` 决定，三个 server 都认：

```json
{ "shadows": [ { "tool": "sort_plan", "by": "ToumanLin/RimArcho", "reason": "同一份 ModsConfig，两个写入口" } ] }
```

被登记的工具是**从 `tools/list` 里被移除**，而不是调用时报错：`McpServerTool.Create` 取代了 `WithToolsFromAssembly`，工具根本没进注册表。本机实测——loadout server 13 → 11（登记 `sort_plan` / `sort_apply`）、log server 5 → 4（`log_attribute`）、build server 16 → 15（`api_check`），并在 stderr 打出让位理由。改文件在下一次列表请求生效，按 mtime 重读，不用重启。

两个工具驱动它：`interop_status`（十项能力、各归谁、当前屏蔽了什么）、`set_interop(confirm=true, shadow=…, by=…, reason=… / unshadow=…)`。默认是空的——悄悄消失的工具比功能重叠的工具更难查，没人拍板之前不藏任何东西。

README 加了「邻居们，以及谁该管哪件事」一节，并把这个清单里没有对手的四项写清楚：存档兼容、`packageId` 顶替（含未启用副本）、内容指纹、以及判定上一次启动读的是哪份 `ModsConfig.xml`。


### 修正 — `check_load_order` 现在按日志判断「上一次启动到底读了哪份 `ModsConfig.xml`」

一台机器上可以有多份 `ModsConfig.xml`，而那个看起来最自然的猜测——「游戏读的是 `%USERPROFILE%\AppData\LocalLow\Ludeon Studios\RimWorld by Ludeon Studios\Config`」——一旦带 `-savedatafolder` 启动就站不住。`Logs\Player.log` 里写着 `Save data folder overridden to E:\RimWorld\1.7-SaveData`，紧跟着的调用栈是 `GenFilePaths.get_SaveDataFolderPath() → FolderUnderSaveData() → get_ConfigFolderPath()`：配置目录**就是** `<存档目录>\Config`。1.6 那边有自己的 `1.6-SaveData\Config\ModsConfig.xml`（628 条，`ver=1.6.4871`）也是同一个道理，那是 1.6 自己写出来的。

所以这条检查不再写死路径：先从日志里读上一次启动的覆盖值，只有日志里没有这行（即没带参数的启动）才退回 LocalLow 那份；而且只有那份确实是**另一个文件、内容也不同**时才报 `config_copy_diverged`。当前这份安装上它保持沉默——日志指向 `E:\RimWorld\1.7-SaveData`，正是被检查的那个文件。早前某次不带参数启动留下的 LocalLow 副本，从此只算一个陈旧残留，不再被当成第二种权威来源。

### 修正 — 自相矛盾的声明不再被当成「装坏了」

剩下的三个硬错误不是三个排错。两个是真的，靠挪两个模组解决了；第三个是模组自己的 `About.xml` 里写了两句相反的话，而体检工具一直在随便挑一句、把另一句当错误。

- `dependency_order_ignored`（info）：A 依赖 B，**同时**声明 `loadBefore B`，而 B 也声明 `loadAfter A`。两份文件其实一致地说「A 在前」，于是那句依赖只当「必须启用」、不再参与排序，而不是永远满足不了。`Layered Wall Destruction` ↔ 它的 `Additional Patches` 就是这个形状，以前每跑一次报一次 error。
- `declaration_conflict`（info）：同样是自相矛盾，但 B 没有表态。此时按依赖排——补丁的 DLL 和 `PatchOperation` 都需要目标先加载——`loadBefore` 那句当无效声明，不算违规。`Miho - Monotail Patch` 属于这种。
- 已知例外：`<root>\_State\loadorder-exceptions.json`，一个 `{packageId, code, reason}` 数组。命中的问题降成 `info`、带上理由，列在 `waived` 里而不是计入 errors/warnings。「我们决定就这么放着」变成一条有理由的记录，而不是体检悄悄闭嘴。

实测（627 个启用模组）：3 个 error + 6 个 `load_after_violation` warning → **0 error，1 warning，1 waived，2 info**。两处搬动是 `[MICVCHAN] 堕天使任务奖励修复` 344 → 432（挪到它依赖的 `BetterMiliraFallenAngel` 之后）和 `Miho - Monotail Patch` 441 → 442（挪到本体之后）。waived 的是 `Nivarian Race`，它要求排在 `[FSF] Complex Jobs` 之后：Complex Jobs 自己 loadAfter 了约 110 个模组，而 Nivarian 后面还挂着 11 个附属模组，往哪边搬都是拿一个 warning 换几个 error。剩下那条 warning 是 Ratkin 的 `packageId` 改名——那是「Def 可能对不上」的实话，不是排序问题。

那三条 `[MICVCHAN]` 调试补丁的 `load_after` 警告，错的是声明不是顺序。这几个模组是故意前置的：救援补丁必须在目标的静态构造跑起来之前就挂上，也就是必须比目标先加载。所以只把这几条的 `loadAfter` 改成 `loadBefore`，各自的 `About.xml` 里写了理由。顺序一个没动，也不需要额外排序规则把它们钉在前面。

### 新增 — 与 RimArcho 共存，这次在写路径上真的拦住了

RimArcho 自带 MCP server，两边动的是同一份 `ModsConfig.xml`。此前唯一的防线是 `environment` 块里的一句话——那是建议，不是拦截，而且字段名还写错了。

- `sort_apply` 现在会识别「这份配置由 RimArcho 管理」（旁边有 `ModsConfig.xml.rimarcho.bak`）并**拒绝写入**，返回 `error: managed_by_rimarcho`，附备份路径与两条明确出路。传 `overrideRimArcho: true` 才真写，并返回 `rimArchoWorkspaceStale: true`：它那份 workspace 副本已经落后，除非你去 RimArcho 里重新载入（TUI 按 `L`），它下次 save 会把旧顺序放回来。
- `check_load_order` 返回 `authority`：`defAndPatch` → RimArcho（它合并 Def、模拟 `PatchOperation`），`packageIdAndOrder` → 这边（含未启用副本）。把分工写进结果，好过让 agent 自己拿两边的错误数去比——那两样数的不是同一件事。
- `sort_plan` 照常在受管的安装上预演，并附 `rimArchoNote`：方案本身有效，只是落盘前要选一条路。
- 刻意不做的：不拉起 `archo.exe`，不读 `archo.db`。包一个 61 MB 的二进制，等于继承一份无从审计的行为，还丢掉「这个工具只读文件」这条让它能被当证据的性质。

实测（本机确实装着 archo）：`sort_apply{confirm:true}` 返回 `managed_by_rimarcho`，`ModsConfig.xml` 仍是 24,724 B / `21:05:03` 未被改动；`check_load_order` 返回 `active: 620, errors: 4` 并带 `authority`；`sort_plan` 返回 `beforeCount: 626, afterCount: 626, moveCount: 0` 并带 `rimArchoNote`。`overrideRimArcho` 的落盘路径已实现但没实跑——去改一份没人要求改的加载顺序，不叫测试。

### 修正 — 版本化依赖不再串版本，`strict` 也不再是藏起来的开关

`check_load_order` 一直报 Elite Bionics Framework 在 1.7 上依赖 HugsLib。它不依赖：那条依赖写在 `modDependenciesByVersion` 的 `v1.0`–`v1.5` 里，模组自己的说明也写着 HugsLib 是 optional。原因是目标版本没有对应段时，代码拿「所有版本段的并集」兜底，于是 1.7 凭空继承了 v1.5 时代的要求。现在只认 `<v1.7>`，缺段就是没有；`loadAfterByVersion` / `loadBeforeByVersion` 走同一条规则，而且是第一次被真正读进来。缓存 schema 升到 3，旧目录会被重建而不是悄悄沿用旧解析结果。

同一件事的另一半：`check_load_order` 说 3 个错误，`sort_plan` 说 `moveCount: 0`。那不是 bug，是默认模式——About.xml 的约束只有加 `-Strict` 才是硬的。这个开关脚本里有、MCP 里没有，现在 `sort_plan` 与 `sort_apply` 都能传 `strict`。在同一套 626 模组的安装上实测：默认 0 位移，`strict` 608 项换位外加断开 3 个依赖环——这正是默认该保守的理由，以前只是没人说出口。

验证：修完 `check_load_order` 的错误从 4 条降到 3 条，消失的那条正是 RimArcho 的 `problems` 也从未报过的假阳性。

### 变更 — 依赖只在真正用到的地方升

`ZstdSharp.Port` 0.8.5 → 0.9.1 收下了，验证方式是拿同一份 75 MB zstd 存档解压，输出与 0.8.5 逐字节一致。`Microsoft.Extensions.Hosting` 11.0.0 一个月内被拒了三次（#3、#4、#5），理由值得写下来：它是 .NET 10 那条线，这三个工程是 `net8.0`，而 `ModelContextProtocol` 2.4 钉的是 `Extensions` 8.x——所以那不是升版本，是把三个 server 一起重定向。`dependabot.yml` 现在忽略 `Microsoft.Extensions.*` 的 semver-major；那三个 PR 是带着这条理由关掉的，不是并进一个没人测过的运行时混搭里。

### 修正 — `docs/external-tools` 之前是凭记忆写的 RimArcho

那一页写着 `sort_apply` 会返回 `environment.archoManagesThisConfig: true`、`list_mods` 会报 `archoPresent`。这两个字段在任何版本里都不存在。现在这一段改成真实字段名、拒绝写入的行为、分工表和单向的引用语法（`pkg:` 可搬，`#id` / `p:` / `log:E` 不行）。

## [0.4.0] — 2026-12-01

### 变更 — 已发布的 release 不再被覆盖

`softprops/action-gh-release` 会把附件重新传上去，所以对已有的 tag 重跑发布工作流，等于就地替换那次 release 的附件。v0.3.0 上真发生过：07:12 发布，08:33 一次验证性运行把附件重写了。手里拿着第一份 zip 的人再也对不上页面——而且那次运行构建的是默认分支而不是 tag，换上去的根本不是这个 tag 的代码。

工作流现在先查再动：构建、算出 SHA-256、把校验值写进 release 正文，然后三选一——新建 release、给没有附件的 release 补一个、或者停下并把前后两个校验值并排列出来。要覆盖必须显式传 `mode=replace`。`actions/checkout` 固定在要发布的 tag 上，附件因此永远来自 tag 指向的那棵树；生成发布说明的脚本从默认分支取，因为更早的 tag 里还没有它。

已验证：对 v0.3.0 用默认模式跑一次，页面上的校验值仍是 `sha256:f2409f9d…`，而这次构建是 `775d5e53…`。两者不同，而这正是从前会被悄悄覆盖掉的那种情况。

### 新增 — 供应链的两道检查：packageId 撞车，与内容指纹台账

要防的攻击并不稀奇：一个模组写着别人的 `packageId`，躺在 `Mods` 里**没启用**，而游戏解析的是 id 而不是"你勾上的那个模组"，谁先被枚举到就加载谁。2026 年 5 月工坊上就有两个模组用这套路的变体投毒，官方给出的处置是删除、验证文件、扫毒。

- `check_shadow` —— 把发现的每个模组按 `packageId` 分组，报出撞车的组，**包括没启用的那些副本**（普通模组列表看不到的部分）。每组带：枚举序号（游戏遍历的同一顺序）、工坊 `publishedFileId` 与目录号是否一致（对不上就是"转载改包"的形状）、工坊副本与本地副本是否并存。另外列出长得不像 packageId 的写法：没有句点、含 `[a-z0-9._-]` 之外字符、长到会在界面上被截断。
- `check_fingerprint` —— 记住你验证存档那天每个启用模组的 DLL 长什么样，报 `changed`（同目录内容变了）、`shadow`（同 id 又多一份）、`repackaged`（原来装着 A 的目录现在写着 B）、`gone`（目录或 id 不见了）。
- `save_baseline` 现在会在记基线时顺手刷新这份台账。没载入过存档就不许记基线的规矩不变，而这条限制在这里格外重要：指纹只对"你真的验证过的状态"有意义。
- 开销刻意做成了不对称：干净的比对只是一次目录遍历——文件数、总字节、最新时间戳；只有这三样里有一个动了，才去读文件算哈希。
- 边界写进了 `docs/mod-safety.md` / `docs/mod-safety-zh.md`：两个工具都拦不住模组运行（没有程序集加载钩子）、证明不了模组干净（比的是你曾接受过的状态）、也看不见运行期下载的东西。它们只负责把歧义摊开；删掉两份重名副本中的哪一份，仍然是人的决定。

已在真实的 629 模组环境验证：`check_shadow` 767 ms 返回零撞车，并对合成样本正确报出 `high`——工坊副本写着受害者的 `packageId`、`publishedFileId` 与目录号对不上。`check_fingerprint` 用 5.3 秒记录 621 条 / 1,283 个 DLL，随后一次比对零哈希、报"一致"；只改时间戳时 `hashed=1, changed=0`；分别塞入 DLL、加一份同名副本、把目录整包换名时，正确报出 `changed` / `shadow` / `repackaged`。

### 变更 — MCP SDK 2.1 → 2.4，以及它暴露出来的 stdout 污染

三个服务的 `ModelContextProtocol` 都升到 2.4.0。只编译是全绿的，而这恰恰是必须真跑一遍的理由：**2.4 把 stdio 传输的日志提到了 Information 级，而 Console 提供程序会把低于 stderr 阈值的日志写到 stdout**——客户端收到的会是被 `info: ...` 插进中间的 JSON-RPC 流，直接解析失败。

- `RimworldLogServer` 与 `RimworldLoadoutServer` 原本是 `LogToStandardErrorThreshold = Warning`，在这个场景里是错的值：警告进 stderr，其余（包括新增的传输日志）全进 stdout。两者现改为 `Trace`，所有日志一律进 stderr，stdout 只剩协议流量。
- 用真实 stdio 逐个驱动验证：`initialize` → `tools/call` 跑 `list_logs`、`list_mods`、`config`、`game_status`，返回均为纯 JSON；`list_mods` 一次解析 629 个模组（621 个启用）。
- 如果你也基于这个 SDK 写服务：别让 Console 提供程序停在默认阈值。当 stdout 就是那条线时，`Trace` 是唯一安全值。

### 新增 — 游戏回路：启动、盯日志、给判决，外加下一个模组的骨架

模组开发里最贵的不是写代码，是**为了确认改动有没有炸而反复启动游戏**。这一版用五个工具盖住了这条回路，以及下一个模组的起点。

- `game_status` —— 现在跑着什么（PID、内存、是否响应、窗口标题）、解析到哪个可执行文件、安装实际在写哪份日志、启用了多少模组。只读。
- `game_launch` —— 启动可执行文件，按有界的秒数观察，只回报"变了什么"：进程有没有退出、日志涨了多少字节、冒出了哪些异常类型。已有实例在跑时直接拒绝，因为两个实例会抢 `ModsConfig.xml` 和同一份日志。
- `smoke_test` —— 一次调用跑完整条：干净起点检查 → 启动 → 盯日志增量 → `pass` / `warn` / `fail_fast`，并把每个判决的含义写在返回里。`dryRun: true` 只打印计划，不启动任何东西。
- `game_stop` —— 先正常关闭，只有 `force` 与 `confirm` 同时给才强杀；强杀会丢掉未保存的殖民地。
- `scaffold_mod` —— 生成一个**第一次就能编过**的模组：带 packageId 校验的 `About.xml`、同时要 1.6 与 1.7 时按版本分流的 `LoadFolders.xml`、各版本的 `Defs` / `Patches` / `Languages` / `Assemblies`、Harmony 启动类、`.gitignore`，以及一份写明本机实际参考程序集路径的 README。目标目录非空时默认拒绝写入，除非给 `force`。
- 边界现在写出来而不是靠猜：这些服务只拿到进程句柄和日志文件，拿不到屏幕。`docs/testing.md` / `docs/testing-zh.md`（wiki `Testing` / `Testing-zh`）写明哪些是自动的、每个判决能证明什么不能证明什么，以及四个**不报错**的 GUI 坑——窗口在别的桌面、复用旧坐标、不清空就往输入框里打字、去找窗口而不是走进程接口关闭。

在本机实机核对过：`game_status` 报出了正在跑的 1.7 会话（PID、5.99 GB 常驻、830 KB 日志、632 个启用模组）；每条拒绝路径都返回自己的错误码（`confirm_required`、`already_running`）而不是堆栈；`scaffold_mod` → `build_mod` 把生成的骨架编到 0 错误 0 警告，并通过 `api_check`。这次测试还抓到模板在调用已过时的无参 `Harmony.PatchAll()`，现在显式传自己的程序集。**没有**端到端跑过的：真正的冷启动——当时已有会话在跑，为了测一个工具去关掉别人的殖民地不值得。启动那条路径就是 `Process.Start` 加上 `smoke_test` 已经跑过的同一个日志增量读取器。
### 新增 — 点名数据侧，把交接写清楚

这套工具此前从未明说 [RimworldDataServer](https://github.com/afbqwer/RimworldDataMCP) 是另一半而不是竞争者。写之前先对着本机 `afbqwer/RimworldDataMCP` 的克隆核过（14 个工具、.NET 10、`defdb.db` 缓存）。

- `docs/rimworlddataserver.md` / `docs/rimworlddataserver-zh.md`（wiki `RimworldDataServer` / `RimworldDataServer-zh`）——数据侧管什么（Def 继承与 patch 合并、本地化、逐版本程序集路径），这边管什么（日志、顺序健康度、编译与 API 静态校验、存档、可疑文件），以及真正会咬人的三处共存点：`_Compat` 在所有 Mods 目录之外、`sort_apply` 不会逼 `defdb.db` 重建（activeOrder 本身就在缓存键里）、这边任何工具都不原地改写模组 XML。
- 最值得知道的一次交接：它的查询默认只含启用中的内容，所以由**未启用**模组定义的 Def，和"这个 Def 不存在"长得一模一样。`diagnose` 把两者分开，并指向 `includeInactive=true`。
- 明确不建第二份 Def 数据库：同一份事实两个缓存会各自过期，而输出里没有任何东西告诉你哪一份是错的。
- 两份 README、`docs/index`、`docs/external-tools` 都已交叉引用；`publish-wiki.ps1` 现在映射 24 个页面。

### 新增 — Wiki 侧边栏与页脚，生成而不是手写

24 个页面只靠 Home 里一张表导航，在手机上是个阅读问题。

- `publish-wiki.ps1` 现在会写 `_Sidebar.md`，GitHub 会把它渲染在每一页左侧：英文列表、中文列表，然后是仓库／issue／release 链接。页面名取自发布页面用的同一份 `$map`，所以改名不会再留下死链——映射里没有的源文件会直接报错，而不是悄悄产出 404。
- 侧边栏刻意做成平的：每种语言 11 条，不做层级，因为 wiki 左栏只有约 200px 宽。
- `_Footer.md` 同样是生成的，一行写清：项目由 AI 协同、许可与维护者、中英双语的 issue 分诊规范入口，以及"AI 起草的回复会明确标注"这条承诺。

### 新增 — 回复规范与分诊台账

只请求更多信息的回复，现在是有据可查的失败模式，而不是风格选择。

- `docs/issue-triage.md` / `docs/issue-triage-zh.md`（wiki `Issue-Triage` / `Issue-Triage-zh`）——每个 issue 必须以**已修**、**可执行的绕法**、**明确不修并给出原因**三种结局之一收尾。回复走三段式：先归因到具体代码路径，再给对应答案，最后才是一个具体的一次性问题。若提问者是被本仓库里的东西卡住，规则是先修我们这边再回复，而不是让他们绕路。
- `sync-issues.ps1` 现在维护 `_State\issues\TRIAGE.md`：只在缺失时创建，新条目追加，已有行绝不覆盖。列为：编号、类型、卡住什么、我们的答案、状态、是否已回复。
- 在没有 issue 的仓库上也会建出空台账，让机制先于第一份报告存在。

### 新增 — 写明 AI 协同，并让 issue 闭环落在本地

项目现在明确说明自己是怎么造出来的，issue 也不再是只有维护者开浏览器才看的地方。

- `docs/ai-collaboration.md` / `docs/ai-collaboration-zh.md`——谁决策、谁写、谁验证，助手不被允许声称什么，以及这对提 issue 的人意味着什么。两份 README 都有链接，wiki 页为 `AI-Collaboration` / `AI-Collaboration-zh`。
- README 徽章，以及 `README.md` / `README.zh-CN.md` 首屏的一段说明。
- `sync-issues.ps1`——把每个 issue 连同评论拉进 `<RIMWORLD_ROOT>\_State\issues\`，生成 `INDEX.md` 与每个 issue 一个 markdown 文件，于是分诊与修复都对着真实代码做。同一个脚本负责回复（`-Reply <n> -Body ...` / `-BodyFile`）、关闭（`-Close <n>`），并可用 `-AiDrafted` 在回复前置一句"AI 助手起草，维护者已确认"，让页面上那句承诺是机制保证而不只是习惯。
- issue 内容刻意落在仓库**之外**：那是别人的话，不是项目源码。

### 新增 — 文档双语

`docs/` 下每一页现在都有中英两份，顶部一行 `**English** | [中文](...)` 切换。英文页保留原文件名，所以九个既有 GitHub Pages 地址（如 `compat-mods.html`）仍然有效；中文页统一 `*-zh.md`。

- 中文对应页：`index-zh.md`、`getting-started-zh.md`、`troubleshooting-zh.md`、`cookbook-zh.md`、`compatibility-layer-zh.md`、`compat-mods-zh.md`、`external-tools-zh.md`、`security-zh.md`、`faq-zh.md`。
- `getting-started.md` 与 `troubleshooting.md` 原先只有中文，现在两份都有；中文正文移到 `-zh` 文件，而不是丢掉。
- `publish-wiki.ps1` 映射全部 18 个文件，于是 wiki 上英文页旁边有了 `Home-zh`、`Compatible-Mods-zh`。
- `troubleshooting.md` 补了两条实实在在踩过的坑：40,000 文件 / 3.3 GB 的 junction 重复计数，以及怎么在不屏蔽整个可执行文件类别的前提下放行一个预加载器。

<details>
<summary><strong>更早的版本 —— 0.3.0 及以前</strong>（点击展开）</summary>

## [0.3.0] — 2026-12-01

> **归档说明（2026-12-01 记）。** v0.3.0 页面上的附件是发布当天 08:33 由一次验证性运行重传的，那一次签出的是默认分支（`a918f88`）而不是 tag（`17e79bf`），所以那个 zip 从来不是这条记录里的代码；校验值 `sha256:f2409f9d…`。工作流现在把 `checkout` 钉在 tag 上、并拒绝碰已发布的附件——见上面 0.4.0。当时在那页正文里补过一条脚注；那页后来跟第一天其他 release 一起下架了，所以这条记录现在只剩下这里。

### 新增 — 存档可移植性

带压缩模组写出的存档是 zstd 帧，不是 XML。发给一个没装那个模组的玩家，对方游戏直接打不开。两个工具把这个从"一句解释"变成了"可以处理"。

- **`save_format`**（只读）——读 `.rws` 的前四个字节，报出 `zstd` / `gzip` / `zip` / `xml`，并指出是哪个启用中的模组干的（按 `AmCh.SaveFileCompression`、`Revolus.Compressor`、`Mlie.SavegameCompressor`、`InsertKey.RWSCompressor`、`Keepercraft.RimKeeperSaves` 匹配），以及对面会发生什么。
- **`save_plain`**——解压到 `_State\plain\` 下的**新**文件，原档一个字节不动，并回读输出前几个字节证明它以 `<?xml` 开头。处理了 UTF-8 BOM，真实存档都有，而朴素的"看第一个字节"会误判。实测：5,280,818 B 的 zstd → 75,175,986 B 的 XML。

### 修复 — `scan_mod` 会跟进目录 junction

`scan_mod` 原本用 `RecurseSubdirectories = true` 加 `AttributesToSkip = 0`。本意是看得见隐藏与系统文件，实际效果是**走进了 junction**，挂在 `<版本>\Mods\` 下的工坊目录被数了第二遍。一个 36,888 文件的安装报出 `files: 40000, truncated: true, 3.3 GB`——真实数字是 36,888 文件 / 1.66 GB。

现在扫描自己用栈递归，把 junction 记为 `link`（等级 `review`）且不深入。隐藏与系统文件照旧上报，因为不再靠 `AttributesToSkip` 控制这两件事。

### 新增 — 给 `scan_mod` 加白名单

`ignore` 接受逗号分隔、不区分大小写的路径子串，`<root>\_State\scan_allow.txt` 每次调用都会合并进来（一行一条，`#` 注释）。这是给"自己构建的、或已经核过的"文件用的——另一种做法是屏蔽整个类别，而那会把下一个真问题一起藏起来。

### 新增 — 按模组类别写的文档

- `docs/compat-mods.md`——按它们在磁盘上改了什么分组（存档编码、补丁框架、预加载器、存档操作），每条都带 `packageId`、冲突集合，以及该由哪个工具处理。
- `docs/external-tools.md`——RimArcho、工坊、反编译器：各自拥有哪个文件，按什么顺序互相覆盖。

## [0.2.0] — 2026-12-01

### 安全 — `rimworld-build` 默认不再执行模组代码

模组工程根目录可以带一个 `build.ps1`。`build_mod` 原先是无条件执行它，等于任何下载来的模组只要带了那个文件，任意 PowerShell 就隔一次调用。这条路现在设了闸。

- **`build_mod` 不主动跑 `build.ps1`。** 它用 `csc` 编译，并在新的 `script` 字段里返回脚本的 `sha256`、字节数、行数与发现项。`method` 显示 `csc (build.ps1 未执行)`。产出的 DLL 一样，只是跳过脚本的后处理，而这件事 `install_dll` 能覆盖。
- 新参数 **`runProjectScript`**（默认 `false`）用于重新选择执行工程脚本。
- 新参数 **`allowUnsafeScript`**（默认 `false`）。当脚本评级为 `dangerous` 时，只给 `runProjectScript: true` 会返回 `method: blocked`、`exitCode: -3` 和命中的那些行，而不是执行它。
- 新工具 **`inspect_script`**——不执行就给脚本做指纹：sha256、行数，以及两级发现项。`dangerous`：下载即执行、动态执行、`-EncodedCommand`、超过 200 字符的 base64 块、拉起进程／服务／注册表、反射加载。`suspicious`：执行策略、向系统或启动目录写入、凭据路径、混淆。注释行跳过；超过 2 MB 的文件只做指纹，不逐行扫。
- 新工具 **`scan_mod`**——列出不该出现在模组目录里的东西：可执行文件、脚本、以可执行扩展名结尾的双扩展名、无扩展名的 `MZ` 文件、符号链接与 junction（不跟进）、超过 32 MB 的文件、隐藏或系统属性、带 `<!DOCTYPE`/`<!ENTITY` 的 XML、`Assemblies\` 之外的程序集。结论：`clean` / `review` / `suspicious`。
- `SECURITY.md` 与新的[安全模型](https://micvchan.github.io/rimworld-mcp/security-zh.html)页写明到底什么会被执行、什么不会。短版本：任何模组 DLL 都不会被加载——所有程序集分析都走 `System.Reflection.Metadata`。

### 新增

- Pages 站点上的 `docs/security.md`。
- `publish-wiki.ps1` 在临时 wiki 克隆里设置 git 身份，让全新的 `%TEMP%` 检出也能提交。

### 修复

- `publish-wiki.ps1` 曾把失败的 `git commit` 当成成功，并打印 `Everything up-to-date`。现在 commit 与 push 都检查 `$LASTEXITCODE`。

## [0.1.0] — 2026-12-01

首个公开版本。三个 MCP server，20 个工具。

### `rimworld-log`

- `list_logs`、`log_summary`、`log_attribute`、`log_diff`、`log_watch`
- 把六位数行的日志收敛成可归属的错误签名，并为每条指出背后的模组
- 读取 `*-SaveData` 下的 `ArchoMonitor.log` / `ArchoMonitor-prev.log`，RimArcho 录的会话不用复制文件就能分析
- `log_watch` 按字节偏移读，重复调用不会把同一条日志算两次

### `rimworld-loadout`

- `list_mods`、`check_load_order`、`check_save`、`sort_plan`、`sort_apply`、`save_baseline`
- `compat_plan`——对目标版本给每个启用模组评级：`ready` / `dll_clean` / `xml_only` / `needs_testing` / `broken`
- `compat_pack`——在 `_Compat/<版本>/` 下做升级副本，只改副本的 `About.xml` 并生成 `LoadFolders.xml`；`packageId` 保留，老存档才能继续对上
- `save_upgrade`——改写 `gameVersion`，按精确匹配、再按归一化的同模组识别重绑 `modIds` 里的旧 `packageId`，先备份，再回读证明改到位了
- 写出的 zstd 帧带 frame content size，与 RimWorld 自己产出的格式一致
- 返回 `environment` 块：RimArcho 是否安装、它是否管理这份 `ModsConfig.xml`、以及它下次保存会覆盖这里写入的顺序

### `rimworld-build`

- `config`、`list_projects`、`build_mod`、`api_check`、`check_mod`、`install_dll`、`type_info`、`audit_mods`、`diagnose`
- 静态检查比较参数个数、完整参数类型与基类链，而不只是成员名；Harmony 的 attribute 目标从 attribute blob 读，不靠猜字符串
- `audit_mods` 按 SHA-256 逐 DLL 缓存，第二次只复查变化的部分，并在缓存旁写完整 CSV
- `strictVersion=true` 跳过属于其他版本的 DLL——这是 11,871 条混版本错误与 561 条可行动错误之间的差别
- `diagnose` 闭合跨工具的那一环：从日志签名里提取类型名、查目标版本的原版索引、遍历每个模组程序集找出谁定义谁引用、扫 patch XML 里的 `Class=`
- 与 `.dll` 同等对待 `.rimunity`——RimWorld 1.7 改名后的模组程序集格式，同一个 PE 容器
- `build_mod` 接受 `extraRefs`，于是兼容补丁可以对着另一个模组的程序集编译

### 仓库

- MIT 许可
- 双语 README（`README.md` 英文，`README.zh-CN.md` 中文），配真实输出的截图
- push 与 PR 都跑三个工程的 CI
- 全部本地运行：不联网，缓存在 `<RIMWORLD_ROOT>\_State\`，随时可删

</details>

[Unreleased]: https://github.com/micvchan/rimworld-mcp/compare/v0.7.0...HEAD
[0.7.0]: https://github.com/micvchan/rimworld-mcp/compare/v0.6.0...v0.7.0
[0.6.0]: https://github.com/micvchan/rimworld-mcp/compare/v0.5.2...v0.6.0
[0.5.2]: https://github.com/micvchan/rimworld-mcp/compare/v0.5.1...v0.5.2
[0.5.1]: https://github.com/micvchan/rimworld-mcp/compare/v0.5.0...v0.5.1
[0.5.0]: https://github.com/micvchan/rimworld-mcp/compare/v0.4.0...v0.5.0
[0.4.0]: https://github.com/micvchan/rimworld-mcp/compare/v0.3.0...v0.4.0
[0.3.0]: https://github.com/micvchan/rimworld-mcp/compare/v0.2.0...v0.3.0
[0.2.0]: https://github.com/micvchan/rimworld-mcp/compare/v0.1.0...v0.2.0
[0.1.0]: https://github.com/micvchan/rimworld-mcp/tree/v0.1.0



