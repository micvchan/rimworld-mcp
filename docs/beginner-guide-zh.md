---
layout: default
title: 小白入门指南
---

[English](beginner-guide.md) | **中文**

# 小白入门：安装并使用这套工具

本页假设你不是开发者。这里讲清楚工具是干什么的、最省事的上手方式，以及装好之后先做什么。编译细节见 [安装与连接](getting-started-zh.md)。

## 你要装的是什么

三个小程序（叫「MCP 服务器」），供 AI 助手调用，帮你排查 RimWorld 模组问题：

- **rimworld-log** —— 读游戏日志，指出是哪个模组造成的错误。
- **rimworld-loadout** —— 检查模组清单里有没有重复、加载顺序问题、文件被改动。
- **rimworld-build** —— 扫描模组里有没有可疑文件、校验引用、编译模组。

工具本身不进游戏，只读取你硬盘上的文件。

## 开始之前

- Windows，已合法安装 RimWorld 1.6 和/或 1.7。
- 装好 .NET 10 SDK（编译步骤需要 SDK，光有运行时不够）。
- 游戏目录都放在同一个根目录下，例如 `E:\RimWorld`，里面有 `1.6` / `1.7`。
- 一个支持 MCP 的 AI 客户端——也就是你对话用的助手，能连上这些服务器。

## 最省事的方式：让 AI 帮你装

如果你的 AI 客户端支持 MCP，可以把安装交给它，不用自己敲命令：

1. 把本仓库克隆到你想放的位置。
2. 让助手去做：
   - 从 `src/` 编译三个服务器；
   - 把 `config/mcp.example.json` 复制进客户端配置并改好路径；
   - 调用 `rimworld-build` 的 `config` 工具，把结果读回来。
3. 看自检结果：每个 `exists` 都应该是 `true`。哪个路径不对，就把正确的 Steam 或 RimWorld 目录告诉助手，让它更新配置。

可以直接把示例配置和下面这句话发给它：

> 编译这三个 RimWorld MCP 服务器，接进我的客户端配置，然后跑 `config` 自检；报告任何不存在的路径。

## 手动方式（精简版）

1. 克隆仓库：

   ```powershell
   git clone https://github.com/micvchan/rimworld-mcp
   ```

2. 在仓库目录里编译三个服务器：

   ```powershell
   dotnet build -c Release src/RimworldLogMCP
   dotnet build -c Release src/RimworldLoadoutMCP
   dotnet build -c Release src/RimworldBuildMCP
   ```

3. 把 `config/mcp.example.json` 复制进 MCP 客户端配置。把 `<仓库路径>` 换成真实仓库路径，填好 `RIMWORLD_ROOT`（Steam 不在默认位置时再填 `RIMWORLD_STEAM`）。
4. 重启客户端，然后调用 `rimworld-build` 的 `config`。

## 装好之后先做什么

- **启用来路不明的模组之前**：先别勾选。用 `check_shadow`（loadout）看有没有撞车或改包痕迹，再用 `scan_mod`（build）扫可疑文件；确认干净再启用。
- **存档确认能载入之后**：跑 `save_baseline`，把这个验证过的状态记下来，方便以后更新后对比。
- **每次模组更新之后**：跑 `check_fingerprint`，看基线之后文件有没有变。
- **游戏被错误刷屏时**：`list_logs` → `log_summary` → 看 `byMod` 里是谁在出问题。

## 遇到问题怎么办

- 找不到路径：`config` 工具会列出每个解析到的路径；在那里修正 `RIMWORLD_ROOT` / `RIMWORLD_STEAM`。
- 觉得某个模组可疑：[模组安全](mod-safety-zh.md) 讲了这些检查能看到什么、看不到什么。
- 更多命令和例子：[配方集](cookbook-zh.md)、[排障](troubleshooting-zh.md)。

## 隐私说明

一切都在本地运行。不联网调用、不上传任何内容。缓存在 `<RIMWORLD_ROOT>\_State\` 下，随时可以删。
