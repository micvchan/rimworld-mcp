---
layout: default
title: 安装与连接
---

[English](getting-started.md) | **中文**

# 上手

> 第一次接触、或者不是开发者？先看 [小白入门指南](beginner-guide-zh.md)：前置条件、让 AI 帮你装好服务器、装好先跑什么。

## 0. 最快路径：一个 exe，不用装 .NET

三个服务都是纯 MCP stdio 程序：没有窗口、没有托盘图标、没有按钮。「从哪进」这个问题的答案是——只能从 MCP 客户端进，所以解压之后找不到可点的东西是正常的。

`publish.ps1` 会打出自包含版本：三个单文件，各约 37 MB，运行时已经封在 exe 里。之后用 `doctor` 确认它能不能看到你的游戏目录。

1. 拿到 zip——release 附件，或者自己打：`pwsh -File publish.ps1`（输出 `dist/tools-<日期>-win-x64/`、一个 zip 和 `SHA256SUMS.txt`）。解压到路径短、没有空格的地方。
2. 把 `RIMWORLD_ROOT` 指到**包含** `1.7\` 的那一层（不是 `1.7\` 里面）。
3. 在 MCP 客户端里指向这个 exe。不想手写配置块的话，loadout 服务的 `emit_client_config` 会直接把 `mcpServers` 那段 JSON 连 exe 路径一起打出来。
4. 让 AI 调一次 `doctor`。它会告诉你：根目录解析到哪、`1.7\Data` 与 `Mods` 在不在、认出多少个模组、来自哪个源、存档与日志找没找到（以及 `suspect` 会读哪一份）、缓存目录能不能写、手上这个 exe 是自包含单文件还是框架依赖版。

出问题时第一件事也是跑 `doctor`：一秒内回答「我的路径对不对」，不用等别的工具扫十秒。本机实测：源码版 84 ms，单文件版冷启动 1.06 秒（第一次要自解压）。

下面是从源码构建的路径，想自己编的话按那个走。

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
