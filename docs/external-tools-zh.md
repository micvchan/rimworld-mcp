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

一个在 Steam 之外分发的模组／存档管理器。它维护自己的数据库，而不是每次点击都去改 `ModsConfig.xml`。

| | |
| --- | --- |
| 状态文件 | `%APPDATA%\RimArcho\archo.db`（SQLite） |
| 权威性 | 它认为自己是启用列表的持有者 |
| 怎么知道装了 | `list_mods` 会返回带 `archoPresent` 的 `environment` 块 |

**唯一必须知道的一件事：** RimArcho 会按它自己的时机写 `ModsConfig.xml`，通常是你从它的启动器关闭游戏那一刻。如果你用 `sort_apply` 排好顺序，然后通过 RimArcho 启动游戏，你的顺序可能在游戏读到文件之前就被它存的顺序替换掉。

工具的做法是报告而不是对抗——检测到数据库时，`sort_apply` 会返回 `environment.archoManagesThisConfig: true`，意思是「这个顺序能撑到 RimArcho 下次保存」。想让你的顺序真正留下来，就在 RimArcho 里改，先把游戏从它的管理里移出去。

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
