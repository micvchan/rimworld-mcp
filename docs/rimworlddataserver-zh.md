---
layout: default
title: 与 RimworldDataServer 搭配使用
---

[English](rimworlddataserver.md) | **中文**

# 与 RimworldDataServer 搭配使用

这里的三套 server 不依赖 [RimworldDataServer](https://github.com/afbqwer/RimworldDataMCP)，单独装也能用。但在几百个模组的安装上，两边管的是同一个问题的不同半边，一起用能省掉大量猜。

## 两边各是什么

RimworldDataServer（仓库 `afbqwer/RimworldDataMCP`，14 个工具）是**数据侧**：游戏与模组发现（packageId、启用状态、重复检测）、把每个内容包的 XML 建成 Def 数据库（解析继承、应用 patch，落成 `defdb.db` 增量更新）、以及本地化（`DefInjected` 与 `Keyed`）。它还能给出某个模组在指定版本实际会加载哪个程序集，交给 DecompilerServer 的 `load_assembly`。自己构建需要 .NET 10 SDK。

这套工具是**故障侧**：日志、加载顺序健康度、编译与程序集静态校验、存档。

一句话：DataServer 告诉你**游戏数据里是什么**，这套工具告诉你**这次启动为什么红字、下一步会坏在哪**。

## 它不做的，这边接住

| 问题 | RimworldDataServer | 这边 |
| --- | --- | --- |
| 一次会话里 220 条报错，分别是哪个模组 | 没有日志类工具 | `log_summary` / `log_attribute` / `log_diff` / `log_watch` |
| 这个 DLL 还能不能对 1.7 编译？Harmony 目标还在不在？ | 只给路径，转交 DecompilerServer，不编译也不比对签名 | `api_check` / `check_mod` / `audit_mods` / `type_info` |
| 这个顺序合不合法？存档能载入那次是什么样？ | 只报启用状态与重复，不评判顺序 | `check_load_order` / `sort_plan` / `sort_apply` / `save_baseline` |
| 没装存档压缩模组的玩家能打开这个档吗 | 完全不碰存档 | `save_format` / `save_plain` / `check_save` / `save_upgrade` |
| 这个模组里有没有 exe、假双扩展名、带 DTD 的 XML、目录链接 | 不扫描 | `scan_mod` / `inspect_script` |

## 这边不做的，它接住

- 整个加载顺序上的 Def 继承与 patch 合并——合并后的 XML、`get_def_patches`、模板
- "这个 Def 中文叫什么"——`find_translation`、`list_languages`
- "这个模组在 1.7 到底加载哪个 DLL"——这边只知道构建产物和静态元数据

这里**刻意不建第二份 Def 数据库**。同一份事实两个缓存会各自过期，一旦两边对不上，你没法判断谁错。一个数据主人比两个好。

## 一个比看上去更重要的交接

DataServer 的查询范围默认只含**启用中**的内容。当某个 Def 或某条翻译像是找不到时，一种很常见的原因是它由已安装但未启用的模组定义——而在数据服务内部，这和"它根本不存在"长得一模一样。

`diagnose` 能把这两种情况分开：它遍历每个模组的程序集（不论启用与否），并标出哪些模组实际是启用的：

```
log_summary { path: "latest" }            -> 模组 + packageId + 类型
diagnose    { text: "<那段签名>" }         -> "由 X 定义，而 X 未启用"
```

然后到 RimworldDataServer 里：

```
initialize_def_database { includeInactive: true }
get_def_data            { defName: "..." }
```

没有这一步，很自然的结论是"这个 Def 没了"，接下来一小时就花在为某个只是被关掉的东西写补丁上。

反过来也成立：`log_attribute` 给出的 `packageId` 正好是 `search_mods` / `get_mod_info` 的入参，所以"日志里这是哪个模组"可以直接接成"它装在哪、会加载哪个 DLL"，不用重新敲一遍。

## 两边读的是同一批文件

谁也不从属于谁，两边都读 `<版本>\Mods` 和工坊目录。有三处要注意：

- `compat_pack` 的副本落在 `<root>\_Compat\<版本>\`，在所有 Mods 目录之外，DataServer 不会把它当成已安装模组。若你把副本拷进 `<版本>\Mods` 而原模组还启用着，DataServer 会报 `packageId` 重复——这就是 `duplicate_package_id` 从另一侧看到的同一件事。
- `sort_apply` 只改 `ModsConfig.xml`。按其当前代码，DataServer 会察觉 activeOrder 变化并对缓存条目重排，不重新解析 XML，所以排完序不需要整体重建。真正触发重解析的是增删改模组文件，而且只解析变动的那几个。
- DataServer 的缓存键是文件的修改时间与长度。若有工具原地改写模组 XML 而这两个值都不变，它看不出来。这套工具不会这么做：`install_dll` 写新 DLL 后回读校验，其余写入都落在 `_State` 或 `_Compat`。

## 两边一起跑

一份客户端配置里四条 MCP 条目：

```json
{
  "mcpServers": {
    "rimworld-data":    { "command": "X:\\tools\\RimworldDataServer.exe", "args": ["--game-dir", "E:\\RimWorld"] },
    "rimworld-log":     { "command": "X:\\tools\\RimworldLogServer.exe" },
    "rimworld-loadout": { "command": "X:\\tools\\RimworldLoadoutServer.exe" },
    "rimworld-build":   { "command": "X:\\tools\\RimworldBuildServer.exe" }
  }
}
```

运行时不同：DataServer 针对 .NET 10，这套工具针对 .NET 8。两个都装着是正常的，互不冲突。

## 这页不作的主张

- 没有对所有 DataServer 版本做过回归。上面的工具名取自它当前的 README 与 `Tools/` 目录；名字改了，分工不变，只是调用要换写法。
- 这里的"盲点"指**不在它的范围内**，不是 bug。数据服务不读日志是设计取舍，不是缺陷。
