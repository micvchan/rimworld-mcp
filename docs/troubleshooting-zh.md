---
layout: default
title: 排障
---

[English](troubleshooting.md) | **中文**

# 常见问题

## 报错「找不到 RimWorld 目录」

没设 `RIMWORLD_ROOT`，自动探测也没找到带 `1.6` / `1.7` 子目录的路径。

设置环境变量，或者在 MCP 客户端的 `env` 里加：

```json
"env": { "RIMWORLD_ROOT": "E:\\RimWorld" }
```

然后跑 `config` 工具确认。

## 报错「找不到 Steam 目录」

自动探测只覆盖常见安装位置。装在别的盘就显式给：

```json
"env": { "RIMWORLD_STEAM": "F:\\SteamLibrary" }
```

## 索引建得很慢 / 结果里少了模组

索引扫两个地方：`<RIMWORLD_ROOT>\<版本>\Mods` 与本地自建模组目录。如果你的模组在别处，用 `RIMWORLD_MODS` 指过去。

索引有缓存，模组 DLL 没变时会直接复用。新增或更新模组后会自动增量，不用手动清。

## 误报「找不到某类型」

先看 `warn` 还是 `error`：

- `warn` + 类型名带别的模组前缀：多半是可选兼容补丁引用了你没装的模组，正常
- `error` + 类型名是你熟悉的原版类型：可能是该类型被你装的某个前置模组替换了，用 `type_info` 查一下目标版本里到底有没有
- 参数个数对但类型报不符：这是真的签名漂移，看报错里给出的目标版本签名

## 编译时找不到引用程序集

1.7 的程序集直接在游戏根目录，1.6 的在 `RimWorldWin64_Data\Managed`。如果 `config` 里 `hasAssembly` 是 false，说明该版本目录不完整（Steam 里补一次完整性验证）。

## 工具调用直接失败，只有一句「An error occurred」

MCP 客户端会把异常详情吃掉。看客户端的 server 日志（stderr），里面会有完整堆栈，第一条通常就是路径问题。

## 扫描报出四万个文件、3.3 GB

这是 0.2.x 的已知 bug，0.3.0 已修。`<版本>\Mods\` 下的纯数字目录通常是指向 `steamapps\workshop\content\294100\<id>` 的 junction，旧版扫描会沿着链接进入，等于把工坊整棵树又数一遍。现在遇到目录级 reparse point 只记 `link`、不进入。同一台机器修前报 40000 文件 / 3.3 GB，修后是 36,888 文件 / 1.66 GB，与 `Get-ChildItem -Recurse -File -Force` 完全一致。

## 扫描把预加载器报成可疑

有些性能类模组（例如 `QWQ.PerformanceEX`）刻意把 DLL 和 exe 放在 `Preloader\`、`Native\` 下，因为它们必须在游戏程序集之前加载，或必须站在 `Assemblies\` 之外。这是设计，不是投毒。

不要为此关掉整个 `executable` 类别。写白名单：

```
# <RIMWORLD_ROOT>\_State\scan_allow.txt
Preloader\FastStartPreloader
```

每行一个路径子串，不区分大小写，自动合并进每次 `scan_mod`。加完之后还看得见的东西，就是你还未背书的部分。

## 想彻底重来

删掉 `<RIMWORLD_ROOT>\_State\`，下次调用会重建。不会动游戏文件、模组文件和存档。
