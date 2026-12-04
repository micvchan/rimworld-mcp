---
layout: default
title: RimWorld MCP 工具集
---

[English](index.md) | **中文**

三个独立的 [MCP](https://modelcontextprotocol.io) server，把 RimWorld 模组排错里最耗时的部分变成工具调用。

针对的是一个具体处境：几百个模组、1.6 和 1.7 并装、一个坏掉类型刷满几万行日志、每改一次配置都要重启一次游戏才能验证。

**非官方。** 与 Ludeon Studios 无关。你需要自己那份合法游戏副本。

## 从哪开始

| | |
| --- | --- |
| **[安装与接入](getting-started-zh.md)** | 编译、接进 MCP 客户端、用 `config` 确认路径 |
| **[小白入门指南](beginner-guide-zh.md)** | 面向非开发者：前置条件、让 AI 帮你装、装好先跑什么 |
| **[常见问题](troubleshooting-zh.md)** | 找不到安装目录、什么都没归因、存档坏了 |
| **[配方集](cookbook-zh.md)** | 真实任务、确切调用、输出怎么读 |
| **[兼容层](compatibility-layer-zh.md)** | 1.6 模组怎么跑到 1.7 上，旧存档为什么还能载入 |
| **[1.6 → 1.7 升级流程手册](upgrade-runbook-zh.md)** | 实际顺序：双版本安装、风险分级、移植副本、存档升级、冒烟验收、作者复核 |
| **[兼容模组分类](compat-mods-zh.md)** | 按「改了什么」分类：存档编码、补丁框架、预加载器，各自对应哪个工具 |
| **[外部程序](external-tools-zh.md)** | RimArcho、工坊、反编译器——谁覆盖谁的文件，什么顺序 |
| **[与 RimworldDataServer 搭配](rimworlddataserver-zh.md)** | 数据侧管什么、这边管什么、中间怎么交接 |
| **[自动测试回路](testing-zh.md)** | 启动游戏、读日志增量、`pass` / `warn` / `fail_fast`，以及哪一段仍然要人来做 |
| **[运行期错误台账](runtime-errata-zh.md)** | 628 个模组的 1.7 实测两轮：Vulkan 降级如何一级级锁死、244 条载入期 ERROR 为何不是崩溃、以及悄悄失效的补丁目标 |
| **[模组安全](mod-safety-zh.md)** | 会藏住盗用模组的 packageId 撞车，以及能发现 DLL 变动的指纹台账 |
| **[工坊元数据增强](workshop-enrichment-zh.md)** | 可选联网层：Steam API 点赞/订阅 + 按条目本地缓存；作者等级与更新历史仍未覆盖——默认关闭 |
| **[安全模型](security-zh.md)** | 这些工具会执行什么、永远不执行什么、怎么在跑之前先看一个模组 |
| **[FAQ](faq-zh.md)** | 它不做什么，以及为什么 |

## 三个 server

| server | 工具数 | 用来干什么 |
| --- | --- | --- |
| `rimworld-log` | 5 | 十万行日志压成一条条可归因的错误签名，每条都点名背后的模组 |
| `rimworld-loadout` | 25 | 模组清单、加载顺序体检、packageId 撞车与内容变动检查、试跑排序、存档与清单比对、1.6 模组移植到 1.7、存档编码判定与明文导出 |
| `rimworld-build` | 16 | 编译模组、静态验证 API、整机批量审计、跨工具归因、扫描可疑文件与脚本、启动与冒烟测试、生成模组骨架 |

三者互相独立，装哪个都行。它们共享同一套路径约定和同一个 `_State` 缓存目录。

## 一个例子说清思路

日志写 `Could not load type 'Verse.PawnRenderer' from assembly 'Assembly-CSharp'`。在 627 个模组的规模上，读这一行告诉不了你该关谁。

`diagnose` 接住这个签名，查 1.7 的原版索引，再把每个模组程序集的元数据走一遍，找出谁**引用**了这个类型，给一个结论：原版有这个类型但被某个补丁替换了／某个没启用的模组定义了它／没有任何东西定义它，而这里有引用它的十一个模组。这是能直接行动的信息，不是一份还要你自己读的文件。

## 全部在本地跑

运行时不联网，不上传任何东西，没有遥测。缓存在 `<RIMWORLD_ROOT>\_State\` 下，随时可删，下次调用会重建。

## 源码与发布

- 代码与完整 README（英文与中文）：[github.com/micvchan/rimworld-mcp](https://github.com/micvchan/rimworld-mcp)
- 预编译包：暂未发布，按 [CONTRIBUTING](https://github.com/micvchan/rimworld-mcp/blob/master/CONTRIBUTING.md#releasing) 自行构建。[releases](https://github.com/micvchan/rimworld-mcp/releases) 一次只上一个版本，且有值得下载的东西才会上。
- 提问与半成品配置：[discussions](https://github.com/micvchan/rimworld-mcp/discussions)
- Bug：[issues](https://github.com/micvchan/rimworld-mcp/issues)

MIT 许可。作者：micvchan。
