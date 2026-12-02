---
layout: default
title: 安装与连接
---

[English](getting-started.md) | **中文**

# 上手

> 第一次接触、或者不是开发者？先看 [小白入门指南](beginner-guide-zh.md)：前置条件、让 AI 帮你装好服务器、装好先跑什么。

## 1. 确认目录结构

工具假设你的游戏目录长这样：

```
E:\RimWorld\
├── 1.6\
│   ├── RimWorldWin64_Data\Managed\   ← 1.6 的引用程序集在这
│   └── Mods\
├── 1.7\
│   ├── Assembly-CSharp.dll            ← 1.7 直接把程序集放在根目录
│   ├── UnityStubs.dll
│   └── Mods\
└── _State\                            ← 工具自己生成的缓存，可随时删
```

如果你的目录不是这个形状，用 `RIMWORLD_ROOT` 指过去就行，只要它下面有 `1.6` 或 `1.7`。

## 2. 编译

```powershell
dotnet build -c Release src/RimworldLogMCP
dotnet build -c Release src/RimworldLoadoutMCP
dotnet build -c Release src/RimworldBuildMCP
```

三个都是独立的 `net10.0` 控制台程序，输出在各自的 `bin\Release\net10.0\`。

## 3. 配置

复制 `config/mcp.example.json`，把路径和 `RIMWORLD_ROOT` 改成自己的，粘进 MCP 客户端配置。

Windows 上建议用 `dotnet xxx.dll` 而不是 exe，升级 .NET 后不会因为 exe 绑定旧运行时失效。

## 4. 自检

调用 `rimworld-build` 的 `config` 工具。输出长这样：

```json
{
  "root": "E:\\RimWorld",
  "steam": "E:\\Steam",
  "localMods": { "path": "E:\\Steam\\steamapps\\common\\RimWorld\\Mods", "exists": true },
  "versions": [
    { "version": "1.7", "hasMods": true, "hasAssembly": true }
  ]
}
```

`exists` 全是 true 就说明配置对了。

## 5. 第一次跑会慢

`check_mod` 第一次需要扫全模组 DLL 建类型索引，几百个模组大约几秒到十几秒。之后命中缓存是毫秒级。索引存在 `_State` 下，删了会重建。

## 6. 典型用法

**看日志**：先 `list_logs` 确认读哪一份，再 `log_summary`，看 `byMod` 里谁在刷屏。

**改完验证**：改动前 `log_summary` 存一份，重启游戏复现，再 `log_diff` 对比，只看新增的错误。

**编译+体检**：`list_projects` 看哪些工程源码比 DLL 新，`build_mod` 编，`api_check` 查，`install_dll` 装。

**批量评估升级风险**：对每个可疑 DLL 跑 `api_check`，`byCode` 里的分布能直接看出问题是缺类型、缺成员还是签名漂移。
