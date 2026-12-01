---
layout: default
title: 外部程序
---

[English](external-tools.md) | **中文**

# 外部程序

那些坐在 RimWorld 之外、却动同一批文件的程序。知道它们动手的先后顺序，比知道其中任何一个的细节都有用。

## 共享的那一小块

这一页里几乎所有冲突都能落到两个文件：

- **`<版本>-SaveData\Config\ModsConfig.xml`** —— 启用的模组与它们的顺序
- **`<版本>-SaveData\Saves\*.rws`** —— 存档本身

任何写这两个文件的程序，都能让工具的报告过期。这些工具从不跨外部写入做缓存，每次调用都重新读盘。它们做不到的是：阻止下一个程序在你之后把文件改回去。

## RimArcho

一个在 Steam 之外分发的模组／存档管理器，有 CLI、TUI，也自带 MCP server（`archo mcp`，stdio）。它维护自己的数据库，而不是每次点击都去改 `ModsConfig.xml`，并且认为自己是启用列表的持有者。

| | |
| --- | --- |
| 状态 | `%APPDATA%\RimArcho\` —— `archo.db`（SQLite）、`backups\saves\`、`cache\source\<dll hash>\` |
| 它唯一会写的游戏文件 | `<版本>-SaveData\Config\ModsConfig.xml`，时机是你在 RimArcho 里保存；上一份留在 `ModsConfig.xml.rimarcho.bak` |
| 这几个工具怎么发现它 | `check_load_order` / `sort_plan` / `sort_apply` 返回的 `environment` 块：`installed`、`dataDir`、`modsConfigManaged`、`backup` |

**唯一必须知道的一件事：** RimArcho 编辑的是自己的 workspace 副本，按它自己的时机落盘——通常是你从它的启动器关游戏那一刻。在这里排好的顺序只能撑到它下次保存：那次保存会用它存的列表替换整个文件，而且因为它改的是早先读进内存的副本，你后来写进去的东西它并不知道。

所以写路径默认拒绝。遇到它管理的配置，`sort_apply` 返回 `error: managed_by_rimarcho`，附上备份路径与两条出路：用 RimArcho 自己排（`archo sort` 再 `archo save`），或者传 `overrideRimArcho: true`，写完之后在 RimArcho 里重新载入这份配置（TUI 里按 `L`），让它那份副本别继续过期。走覆盖这条路写成功时，结果里带 `rimArchoWorkspaceStale: true`，说的还是同一件事。`sort_plan` 照常预演，另外附一句 `rimArchoNote`。

### 哪个 server 答哪类问题

两边都出诊断，最自然的冲动是两边都问、然后比数字。别比——它们数的不是同一样东西。

| 问题 | 问谁 |
| --- | --- |
| 这个模组是不是另一份的副本、版本之间改了什么 | RimArcho（`find_mods`、`get_mod`、`list_changes`） |
| 这个模组加了哪些 Def、patch 有没有命中、某条 Harmony 补丁在不在 | RimArcho（`get_def`、`get_patches`、`get_harmony`、`explain_relation`） |
| `Player.log` 里那些报错归谁 | RimArcho（`analyze_log`） |
| 把这个方法反编译给我看 | RimArcho（`read_source`） |
| 同一个 `packageId` 在两处、其中一份还没启用 | **这几个工具** —— `check_shadow`；RimArcho 的 `problems` 不看未启用的副本 |
| DLL 从上次验证到现在有没有变 | **这几个工具** —— `check_fingerprint` |
| 这份存档配当前列表能不能载入 | **这几个工具** —— `check_save` |
| 启动／盯／停游戏、冒烟测试、建模组骨架、编译 | **这几个工具** —— `rimworld-build` |

`check_load_order` 把这条分工写进了一个字段，读结果的 agent 不用事先知道：`authority.defAndPatch` → RimArcho（它合并 Def、模拟 `PatchOperation`），`authority.packageIdAndOrder` → 这里（含副本层）。

看着像矛盾的数字，通常不是矛盾。RimArcho 的 `problems` 数的是缺依赖／未启用依赖、Def 父级缺失、abstract 撞名、patch 没命中以及日志里推导出来的条目；`check_load_order` 只数 `packageId` 唯一性和排序约束。「7 个错误」和「4 个错误」对同一套安装可以同时成立。

### 几件刻意不做的事

- **不包 `archo.exe`。** 理由和这一页其他部分一样：一个把 61 MB 二进制当子进程调、而那个二进制内部行为无从审计的工具，它的输出不能再当证据用。两边并排跑，谁也不驱动谁。
- **不读 `archo.db`。** 那是内部 SQLite 结构，不是接口。唯一稳定的入口是 `archo` 自己。
- **引用只能单向搬。** `pkg:<packageId>` 可以直接搬——去掉前缀就是这几个工具认识的 packageId；`#<4 字母>`、`p:<6 位>`、`log:E3` 是 RimArcho 自己的 id，解析要它的库，只能让它自己展开。

## Steam 工坊

不是你要运行的程序，却是大部分文件的来源。两个事实决定了其他一切：

- 工坊模组在 `steamapps\workshop\content\294100\<id>` 下，并且**原地更新**。你上周审过的模组，这周可能是另一个构建——`audit_mods` 里的哈希就是为了抓这个。
- 同一个 `packageId` 下，`<版本>\Mods\` 的本地副本优先于工坊副本。这正是「用修好的副本顶掉坏掉的原始版本、又不用取消订阅」的做法。

目录 junction 在这里非常常见：`<版本>\Mods\<id>\` 这个条目其实是指向工坊目录的链接。`scan_mod` 会把它们报成 `link`，并且**不进入**，这样同一批文件不会被数两遍。在这件事修好之前，一个 36,888 文件的安装会报出 40,000 个文件、3.3 GB，因为工坊那一棵树被沿着链接又走了一遍。

## 反编译器

`ilspycmd` 不属于这个工具集，但当静态检查不够、必须回答「这个 `.rimunity` 到底干了什么」时，它是最快的路：

```
ilspycmd -l c  <文件>.rimunity          # 列出类型
ilspycmd -t RimWorld.DefOfHelper <文件> # 单个类型，完整签名
```

`.rimunity` 就是改了扩展名的普通 PE 程序集，不需要任何特殊处理就能读。注意 `Verse.DefOfHelper` 不存在——那个 helper 类型住在 `RimWorld` 里，这个五秒钟的检查能省掉一小时的困惑。

## RimworldDataServer 与 DecompilerServer

另外两个读同一套安装的 MCP server，值得和这些工具一起跑：

- **[RimworldDataServer](https://github.com/afbqwer/RimworldDataMCP)**（`afbqwer/RimworldDataMCP`，.NET 10）——Def 数据库，继承与 patch 已解析，缓存成 `defdb.db`，另有本地化和逐版本的程序集路径。
- **[DecompilerServer](https://github.com/pardeike/DecompilerServer)**——接住那些程序集路径，返回真正的 C# 而不是元数据。

它们只读不写，破坏不了这里的东西。唯一有交集的是缓存：DataServer 的 `defdb.db` 以 XML 的修改时间／长度加上内容包顺序与 activeOrder 为键，所以 `sort_apply` 之后不需要重建，而这套工具从不在原地改写模组 XML。

各自做到哪里为止、中间的交接怎么做，在这单独一页：**[与 RimworldDataServer 搭配使用](rimworlddataserver-zh.md)**。

## 这些工具不碰的东西

- **不注入进程。** server 只读文件、只 spawn `csc` 去编译。它们从不挂到运行中的游戏上，不改内存，不加载模组程序集。
- **不联网。** Steam、工坊、游戏都可以关着。
- **不往模组树和 `_State` 之外写**，除了 `SECURITY.md` 里明确列出、且先做备份的那几处写入。

这条边界是刻意的：一个诊断工具一旦开始改运行中的游戏，它的报告就不再是可信的证据。

## 实践中的权威顺序

当游戏和工具对「哪个模组列表才是真的」有分歧时，按这个顺序读：

1. 磁盘上的 `ModsConfig.xml` —— 游戏下次启动实际会加载的东西
2. RimArcho 的 `archo.db` —— 如果 RimArcho 保存，会覆盖第 1 条的东西
3. `list_mods` / `check_load_order` 的输出 —— 调用那一刻第 1 条的快照

第 3 条看着不对，重跑一次，它不缓存。第 1 条看着不对，去查第 2 条。
