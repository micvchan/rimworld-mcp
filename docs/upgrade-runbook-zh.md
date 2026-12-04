---
layout: default
title: 1.6 → 1.7 升级流程手册
---

[English](upgrade-runbook.md) | **中文**

# 1.6 → 1.7 升级，一步步来

[配方集](cookbook-zh.md)里一条问题对应一个工具。这一页是这些问题在一台机器上实际被解决的**先后顺序**：约 628 个已启用模组、一份 `1.6.4871` 写出的 72 MiB 殖民地存档，迁到 1.7（Waylith）引擎。它是可复用的路径——先搭什么、动游戏前查什么、模组怎么往前带、存档怎么保住、哪几段仍然要人来做。

原理在[兼容层](compatibility-layer-zh.md)。这里是操作流程。

## 0. 动手之前：两套互不覆盖的安装

默认存档目录（`%USERPROFILE%\AppData\LocalLow\Ludeon Studios\RimWorld by Ludeon Studios`）被本机所有版本共用。1.6 和 1.7 跑同一份 `Config`，两个安装会互相覆盖对方的 `ModsConfig.xml`，每次切换都会静默丢掉另一份加载清单。

所以每个版本都要有独立的存档目录，启动时带 `-savedatafolder=...`：

```
<RIMWORLD_ROOT>\1.6\                       游戏根目录（Unity：RimWorldWin64.exe）
<RIMWORLD_ROOT>\1.6-SaveData\             Config / Saves / Logs，仅 1.6 用
<RIMWORLD_ROOT>\1.7\                       游戏根目录（Waylith：RimWorld.exe）
<RIMWORLD_ROOT>\1.7-SaveData\              Config / Saves / Logs，仅 1.7 用
```

工坊模组由 Steam 原地更新。冻结的 1.6 应保留当时工坊模组的副本；1.7 通过目录 junction 链到实时工坊，跟随作者更新。本地自建模组指向同一份源码树，两版本共用。

关键检查：`config`（rimworld-build）能解析出两个根，各自的 `hasMods` 和 `hasAssembly` 都是 true。哪个是 false，先把目录布局修好再给模组分级——缺了程序集索引，后面每一条「找不到类型」都是漏报。

## 1. 先给风险分级，再碰任何一个模组

几百个模组不可能也不需要手工移植。先把已启用清单按目标版本分级：

```
compat_plan  { "version": "1.7", "source": "workshop", "grade": "xml_only" }
```

分级从便宜到难：

| 分级 | 含义 | 动作 |
| --- | --- | --- |
| `ready` | 已声明 1.7，引用可解析 | 不动 |
| `dll_clean` | 元数据通过：引用的类型/成员在 1.7 都还在 | 可作移植副本候选，但运行期仍未验证 |
| `xml_only` | 无 DLL，或元数据检查接受的 DLL | 最便宜的前向移植 |
| `needs_testing` | 引用未解析或元数据存疑 | 逐个看 |
| `broken` | 引用了 1.7 里不存在的类型/成员 | 不要打包；预期要改代码或换替代 |

批量审计，按 DLL 算哈希并缓存，第二次只重查变过的：

```
audit_mods  { "version": "1.7", "strictVersion": true }
```

`strictVersion: true` 是「报告」和「噪音」的分界。并装 1.6/1.7 的机器上不加它，两个版本混在一起报约 11,871 条错误；加上后剩约 561 个 DLL，清单才可行动。

读 `byCode` 的分布：一眼看出缺的是类型、成员，还是签名。

## 2. 以不动原件的副本把模组往前带

移植不编辑原模组。`compat_pack` 在 `_Compat/1.7/MICVCHAN_UP_<id>/` 下建一份 1.7 副本，**只改副本的** `About.xml`，并生成 `LoadFolders.xml`，把 1.7 指向模组实际拥有的内容目录：

```
compat_pack  { "version": "1.7", "packages": "Author.SomeMod", "confirm": true }
```

副本依赖两条规则：

- **`packageId` 刻意保留。** 存档只按 ID 匹配模组；保留它意味着搬到 1.7 之后旧存档仍认得这个模组。不要为了「适配 1.7」去改 ID。
- **原件和副本不要同时启用。** 它们刻意共享同一个 ID，加载顺序检查会报 `duplicate_package_id`——这是正确的：两个模组在宣称同一个身份。

分级证明不了两件事：

- `dll_clean` 是元数据通过，不是运行期通过。一个 DLL 可以只引用仍然存在的类型，被调用时仍然行为错误。
- 没有 DLL 的模组也可能出问题：`LoadFolders.xml` 只列了 `v1.6` 目录，模组在 1.7 下会**加载但没有内容**。生成的 `LoadFolders.xml` 覆盖这种情况；启用前先确认内容目录确实存在。

### 本地自建模组

自己编译的模组没有要保留的冻结副本。直接在源码 `About.xml` 上标 1.7，保持到开发树的 junction，两个版本看同一份源码。构建脚本把 DLL 写进这份源码树；不要手工把编好的 DLL 单独复制进另一个 1.7 目录。

## 3. 需要代码而不是打个标记的那些

分级为 `broken` 的模组——缺类型、掉成员、签名漂移——副本带不过去。开反编译器之前先拿静态答案：

```
api_check   { "version": "1.7", "dll": "<编出来的 DLL 路径>" }
type_info    { "version": "1.7", "type": "Verse.PawnRenderer" }
check_mod   { "version": "1.7", "path": "<模组目录>" }
```

- `api_check` 比参数个数、完整参数类型、基类链，并从 attribute blob 读 Harmony 目标。不是比名字：多出一个可空参数会被报出来，不会被忽略。
- `type_info` 在检查说某东西没了时，告诉你实际存在的是什么。最常见的发现是方法还在，签名没了。
- `check_mod` 不用编译就扫整包：XML 的 `Class=`、源码里的反射字符串、Harmony 目标。

这台机器上真金白银买来的、形状不好认的故障，记在[兼容层](compatibility-layer-zh.md)：`.rimunity` 改名、DefOf 提前绑定陷阱、一个补丁不匹配拖垮整批。别先默认「API 变了」，先读那一页。

### 用独立程序集修，不改原件

整条修复路线的原则是**不改别人的模组**。坏补丁在独立程序集里重新正确声明，带守卫：作者哪天自己修好，它就自动让路。坏的 DefOf 绑定靠晚绑定修，不是去编辑那个绑早了的模组。这台机器上那份独立程序集就是本地兼容包：补丁覆盖空类型守卫、选项分类上空的 `modContentPack`、DefOf 晚重绑，以及给受害热路径挂一个 Harmony finalizer，让真正的修复到位之前症状是可存活的。

## 4. 清单定好之后，再把旧存档带过来

这一步放在第 2、3 步之后，不要提前：存档要匹配的模组清单必须先就位。

```
save_upgrade  { "path": "latest", "version": "1.6", "gameVersion": "1.7.5021 rev1365" }
```

默认空跑。加 `confirm: true` 之后：备份成 `.bak-before-upgrade`、改写 `<gameVersion>`、重绑 `<modIds>` 里的老 `packageId`（精确匹配 → 归一化同模组检测 → 你显式给的 `map`），然后重新读回来证明旧 ID 确实没了。

它不做什么：

- 不为新版本砍掉的内容合成占位 Def。一份引用了「哪里都不再存在的 Def」的存档，仍然要判断这个东西该变成什么——另一个 Def、桩、还是不要。
- 本机没有对应物的 ID 回到 `unresolved`。列出来，不删除；不打招呼就从存档里删一条模组引用，正是殖民地丢掉家具的方式。

清单之外还要看存档编码。存档是压缩模组写的，另一边也要有同一个模组，否则文件直接打不开——见[兼容模组分类](compat-mods-zh.md)的存档编码一节。`save_format` 点名当前编码器；`save_plain` 解压到 `_State\plain\` 下的新文件，原件不动。

## 5. 对着运行中的游戏验证

静态检查是绊线，不是验收。来自[自动测试回路](testing-zh.md)的循环：

```text
game_status                 # 有没有在跑？哪个 exe、哪个日志
build_mod / install_dll     # 编译、安装（旧 DLL 自动备份）
smoke_test confirm:true      # 启动、读日志增量、pass / warn / fail_fast
log_summary                  # 给 smoke_test 抓到的东西归因
game_stop confirm:true       # 不留进程
```

各结论含义：

- `fail_fast` —— 观察窗口内退出；几乎总是启动崩溃。拿 `exceptionTypes` 去 `log_summary`，别继续点菜单。
- `warn` —— 活着，但增量里有异常行。某个模组加载失败而游戏撑住了。仍然是失败，要归因。
- `pass` —— 窗口内活着，没有新异常行。它证明「起得来、没新崩溃」；不证明某个功能能用、某份存档能读。

这台机器上的验收跑法：启动、载入存档（模组数量不符对话框——记录 623 对启用 628——选「仍然载入」）、在游戏里玩几个小时、干净退出。两轮下来，零 `Application Error` 事件、零 `TypeLoadException`、零 `InvalidProgramException`。背后的数字在[运行期错误台账](runtime-errata-zh.md)。

两个验收陷阱要记住：

- **载入期的红字不是崩溃。** 多数 `ERROR` 行落在载入头两秒内；载入结束后还重复出现的错误才是真正的健康信号。数错误条数不是指标。
- **补丁可能装上了却从不运行。** 打在另一个模组方法上的 Harmony 补丁报成功，然后 JIT 内联了原方法本体，补丁静默失效。「什么都没做」而日志干净的功能，属于这一类。

## 6. 作者追上来之后的复核

被你移植过的工坊模组后来原生声明 1.7 时，移植副本不会自动删。一次复核比对身份（`packageId`、名称、作者、PublishedFileId）、文件树与移植快照、DLL 哈希、危险特征扫描，留下一份报告。只有实机验证过之后才切回工坊版；移植副本归档，不删除。

这里的职责分工：Def/补丁/Harmony 运行期归因归 RimArcho；`packageId` 顶替、内容指纹、存档清单匹配、DLL/API 静态校验归这边。两边在日志上打架时，听 Archo Monitor 的运行期读数。

## 这份手册不覆盖的事

- 平衡、手感、「精神上是否兼容」——工具回答代码能不能绑定、引用能不能解析，其余是人来判断。
- Linux/macOS：路径解析假设的是 Windows Steam 布局。
- 任何联网查询：工坊订阅数、点赞比、评论、作者历史要另外、按显式请求去读；这里不主动向外发任何请求。
