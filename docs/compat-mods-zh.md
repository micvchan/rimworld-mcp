---
layout: default
title: 兼容模组分类
---

[English](compat-mods.md) | **中文**

# 兼容模组，按类别

一个模组只有在相对某个东西的时候才是「兼容」的。这些工具真正在意的是**一个模组在磁盘上改了什么**——那是静态检查能看见、能描述、能绕开的东西。

这一页把真正改变安装形态或存档形态的模组分组，并写明每一组由哪个工具应对。不在表里不代表不安全，只代表它没改这些工具需要推理的任何东西。

## 存档编码

存档发给别人打不开，最常见的一类原因。这些模组改写 `.rws` 在磁盘上的存储方式，所以用了其中之一写出的存档，没有它的玩家就打不开。

| 模组 | packageId | 做什么 | 与谁冲突 |
| --- | --- | --- | --- |
| Save File Compression | `AmCh.SaveFileCompression` | 把 `.rws` 写成 zstd 帧，不再是明文 XML | `Revolus.Compressor`、`Mlie.SavegameCompressor`、`InsertKey.RWSCompressor`、`Keepercraft.RimKeeperSaves` |
| Compressor (Revolus) | `Revolus.Compressor` | 同一个思路，另一套实现 | 与上者互斥 |
| Savegame Compressor (Mlie) | `Mlie.SavegameCompressor` | 较老的压缩器，gzip 时代 | 互斥 |
| RWS Compressor | `InsertKey.RWSCompressor` | 同一思路 | 互斥 |
| RimKeeper Saves | `Keepercraft.RimKeeperSaves` | 同一思路 | 互斥 |

**这五个只能启用一个。** 它们各自把其余四个写进 `incompatibleWith`，也各自宣称拥有存档格式。同时启用两个是加载顺序错误，游戏在读到存档之前就会报出来。

### 工具怎么应对

- `save_format` 读 `.rws` 的头四个字节，告出 `zstd`／`gzip`／`zip`／`xml`，然后点名是哪个**已启用**的模组在负责，并说清后果：对方游戏是**打开失败**，不是显示成乱码。
- `save_plain` 解压到 `_State\plain\` 下的**新文件**，原存档一字节不动，写完回读首字节确认输出真的以 `<?xml` 开头。那份明文就是你发给没有压缩模组的人的东西。

本机一份 5.3 MB 存档的实际输出：

```
encoding        zstd (28 B5 2F FD)
compressedBy    AmCh.SaveFileCompression  （第 567 位）
save_plain      5,280,818 B  ->  75,175,986 B 明文 XML
verify          通过：明文 XML（带 UTF-8 BOM）
```

4 倍多的体积差就是这个模组存在的理由，也是别人没有它就读不了的理由。

## 补丁框架

| 模组 | packageId | 角色 |
| --- | --- | --- |
| Harmony | `brrainz.harmony` | 每一个代码补丁模组都依赖它，必须排在最前 |

Harmony 不是可以「审计掉」的可选设施，它就是那个机制本身。工具检查的是另一个东西：一个模组的补丁**是否匹配目标版本的签名**。`check_mod` 静态读 `[HarmonyPatch]` 的目标，`api_check` 验证引用的成员还在不在。签名不匹配不会大声失败，它会静默丢掉那个补丁，通常还连带整批。

注意 1.7 需要 Harmony 3.x。老模组里带的 2.x `0Harmony.dll` 会被最新的那个盖掉，但如果某个模组把自带副本钉在 `Assemblies\` 里，启动就会失败。

## 性能与预加载器类

| 模组 | packageId | 改了什么 |
| --- | --- | --- |
| QWQ 性能辅助 | `QWQ.PerformanceEX` | 带一个预加载器（`Preloader\FastStartPreloader.dll`）、一个 `Native\` 重定向、若干 fallback 程序集，以及辅助用 exe |

这类模组**故意**把东西放在不寻常的位置。预加载器必须在游戏自身程序集加载之前跑，所以它不能待在 `Assemblies\`。`Native\` 是有意的重定向，不是放错了。

这正是 `scan_mod` 的输出必须「读」而不能「照办」的场景：它会把那些 `.exe` 和 `Native\` 下的程序集列成 `suspicious`——作为事实是对的，作为判决是错的。解决办法是加白名单，而不是关掉整个类别：

```
# <root>\_State\scan_allow.txt
Preloader\FastStartPreloader
```

每行一个路径子串，不区分大小写，会自动合并进每一次 `scan_mod`。加完之后仍然可见的，就是你还没背书的那部分。

## 存档内容改写类

| 模组 | packageId | 动了什么 |
| --- | --- | --- |
| Character Editor | `Mlie.CharacterEditor` | 直接改写存档里的小人记录 |

这一组不改容器，只改内容。风险面更窄但更尖：它们能写出引用了「你已经删掉的模组」里 Def 的存档。`check_save` 正是靠把存档的 `modIds` 和启用列表做差集来抓这一类。

## 怎么往这一页加东西

一条有用的条目需要三样：`packageId`（工具靠它匹配）、磁盘上的效果（改了什么）、冲突集（还有谁宣称同一件事）。你手上有改加载顺序、改存档编码、改程序集加载方式的模组，就属于上面某张表——开 issue 或 discussion。
