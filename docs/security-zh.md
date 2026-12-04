---
layout: default
title: 安全模型
---

[English](security.md) | **中文**

# 安全模型

这些工具读你机器上的模组文件并给出报告。这些文件包括不是你写的那部分：工坊下载、别人的发布包、论坛帖里的 zip。所以真正该问的不是「安不安全」，而是「它到底会执行什么」。

## 永远不会执行的东西

**任何模组 DLL 都不会被加载或执行。** 所有程序集分析——`api_check`、`check_mod`、`audit_mods`、`diagnose`、`type_info`——都走 `System.Reflection.Metadata` 和 `PEReader`，把元数据表当字节读。三个 server 里没有任何一处 `Assembly.Load`、`LoadFrom`、`Activator.CreateInstance` 或 `AssemblyLoadContext`。一个模组的静态构造函数、Harmony 补丁、`[StaticConstructorOnStartup]` 类永远不会触发，因为进程根本不承载它们。

**运行时不联网。** 不上传，没有遥测，工具在 Steam 和游戏都关着的时候照样能用。

**不做 XML 实体展开。** 模组 XML 用 `XDocument.Load` 解析，在 .NET 10 下默认 `DtdProcessing.Prohibit`、`XmlResolver` 为空。模组 XML 里的 XXE payload 没法通过这些工具读本地文件。

## 会执行的东西，以及条件

模组代码能被执行的路径只有一条：`build_mod`。

一个模组工程根下可能带 `build.ps1`。历史上 `build_mod` 只要发现它就执行，因为项目就是这么把自己的产物装出去的。但一个你刚下载的工坊模组也有根目录，里面的脚本就是任意 PowerShell。

现在的行为：

| 调用 | 发生什么 |
| --- | --- |
| `build_mod`（默认） | `build.ps1` **不执行**。工具用 `csc` 直接编译，并返回脚本的 sha256、大小、行数，让你看见自己跳过了什么。`method` 显示 `csc (build.ps1 未执行)` |
| `build_mod` 加 `runProjectScript: true` | 脚本执行——除非它被判为 `dangerous`，那就会返回 `method: blocked`、`exitCode: -3` 和命中的行 |
| 再加 `allowUnsafeScript: true` | 即使被判危险也执行。只在你亲自读过那个文件之后用 |

用 `csc` 编出来的 DLL 是一样的。唯一失去的是脚本做的后处理（比如复制到带版本号的目录），那个可以用 `install_dll` 补。

代码里另外两处进程启动不由模组内容驱动：`csc.dll` 本身，以及 `rimworld-loadout` 里排序用的脚本——那是本工具集自带的文件。

## 动手之前先看一个模组

有两个工具专门干这个，都不执行任何东西。

`scan_mod` 遍历一个目录，列出不属于正常模组内容的东西：

- 可执行文件（`.exe`、`.scr`、`.com`、`.pif`、`.msi`、`.cpl`）与脚本（`.ps1`、`.bat`、`.cmd`、`.vbs`、`.js`、`.hta`、`.lnk`、`.jar`、`.py`、`.sh`、`.reg`）
- 末段是可执行类型的多重扩展名（`portrait.jpg.exe`）
- 没有扩展名、但头两个字节是 `MZ` 的文件
- 符号链接与 junction，带目标——扫描不跟随
- 超过 32 MB 的文件、带隐藏或系统属性的文件
- 含 `<!DOCTYPE` 或 `<!ENTITY` 的 XML
- 待在 `Assemblies\` 之外的程序集（游戏不会加载，但审计会读到）

它返回 `verdict: clean | review | suspicious`。`clean` 是什么都没匹配上；`review` 是有值得看一眼的（一个构建脚本、一个游离的程序集）；`suspicious` 是真的出现了可执行文件或链接。

`inspect_script` 只看一个脚本，并给它分级。两档：

- **dangerous** —— 下载并执行（`Invoke-WebRequest`、`DownloadString`、`curl`、`wget`）、动态执行（`Invoke-Expression`、`Add-Type`）、`-EncodedCommand`、超过 200 字符的 base64 块、进程／服务／注册表操作、反射加载
- **suspicious** —— `Set-ExecutionPolicy`、往 `C:\Windows` 或启动目录写、凭据路径、基本混淆

注释行会被跳过，所以 `# curl is not used here` 不会触发规则。超过 2 MB 的文件只做指纹，不逐行扫。

## HTTP 模式只绑本机回环

服务默认走 stdio。`serve-http.ps1` 用 `--http <端口>` 启动同一份 exe，多出一个 `http://127.0.0.1:<端口>/mcp` 的 Streamable HTTP 端点，给只肯填一个 URL 的客户端用。三条约束让它不至于变成后门：

- **只绑回环。** 监听地址是 `127.0.0.1`，不是 `0.0.0.0`。局域网里的机器、以及任何端口转发，都连不上。
- **没有鉴权，是故意的。** 没有 token 可泄，因为边界就是 socket 本身：只有本机进程能连。把绑定地址改到对外，等于把 `install_dll`、`build_mod`、`set_interop`——一条能写 `Mods\` 和 `ModsConfig.xml` 的路径——交给那个网段里的每个人。真要远程用，走隧道（`ssh -L 8811:127.0.0.1:8811 ...`），不要改绑定。
- **和 stdio 同一套闸门。** HTTP 端点跑的是同一批工具，过同一个 `McpInterop.VisibleTools` 过滤器，覆盖前照样备份，会写盘或会启动游戏的操作照样要 `confirm`。
- **桥接就是上游的权限。** `RimworldStdioBridge` 自己不加任何检查：`:8814` 上那几个工具是 RimArcho 的，它们能改加载列表、能启动游戏。把那个端口当成它前面那个二进制一样敏感，也要接受「规则是 Archo 的，不是我们的」。

## 它不是什么

它不是杀毒软件，也不声称能识别恶意代码。`clean` 的意思是「没有已知形状的模式匹配上」，这和「安全」是两件事。它给的是身份：脚本的 sha256，下次再见到能确认是同一个文件；以及一份「这段代码想干什么就能干什么」的行清单，读它们是个两分钟的活，而不是两千行。

一个铁了心要搞事的模组作者不需要 `build.ps1`——他可以塞一个游戏自己会加载的 DLL 进去。这些工具守的是自己那条边界：**MCP server 进程不会变成模组代码的第二条、无人审计的执行通道。**

## 报告

两个渠道，选哪个有区别：

- **模组内容绕过上面这些门直接到达执行、写入跑出预期根目录、备份声称成功但其实不是原件** —— 走私下的 [Security → Report a vulnerability](https://github.com/micvchan/rimworld-mcp/security/advisories/new)。公开 issue 里写清"怎么走到执行"，等于给下一个想干这事的模组作者写说明书。
- **其余** —— 静态检查漏判、判定错、工具拒绝执行，都是普通 bug。开普通 issue，带上模组结构和你的调用。

细节在 [SECURITY.md](https://github.com/micvchan/rimworld-mcp/blob/master/SECURITY.md)。
