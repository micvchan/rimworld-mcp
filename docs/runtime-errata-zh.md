---
layout: default
title: 运行期错误台账
---

# 一台 628 个模组的 1.7 实机，到底会打出什么

**中文** | [English](runtime-errata.md)

这一页不是教程，是一台机器上两轮完整验收的记录：数字、每个数字意味着什么，以及两个看起来像硬件故障、其实不是的失败模式。目的只有一个——让 1.7 日志里的红字变得可读，因为其中绝大部分都不是"等着崩"。

下面的结论全部来自 `Player.log`、`ArchoMonitor.log` 和该机器的 Windows 事件日志。"感觉挺稳"不构成任何一条结论。

## 测试条件

| | |
| --- | --- |
| 游戏 | `1.7.5021 (64-bit) rev1365`，unstable，编译于 2026-11-26 |
| 运行时 | `.NET 10.0.15-waylithclr.dev`，Harmony 3.0.4.0 |
| 模组 | 启用 628 个，`ModsConfig.xml` 628 条 |
| 存档 | 72.40 MiB，由 `1.6.4871` 写出，记录 623 个模组 |
| 显卡 / CPU | Radeon RX 7900 XTX，Vulkan 1.3.277 / Ryzen 7 9800X3D |
| 分辨率 | 2560×1440 |
| 驱动 | 有意留在较旧的 Adrenalin 版本（新版对 7000 系仍有已知问题） |

做法：启动 → 载入该存档（模组数不一致的提示框是预期的，存档记录 623、当前 628，选"仍然载入"）→ 3 倍速跑 9 个游戏小时 → 退出到桌面并确认。

结果，两轮一致：进程两秒内结束，日志以 `INFO Log closed.` 收尾，`Application Error` 事件 **0** 条，`InvalidProgramException` **0**、`TypeLoadException` **0**、`Error while instantiating a mod` **0**。当初引出一堆排查的 `coreclr.dll 0xc0000005`，两轮都没有复现。

这个 72 MB 存档的载入耗时：2 分 35 秒。

## Vulkan 降级会一级一级往下锁

这是那个"看着像显卡驱动问题"的东西。Waylith 在配置目录旁边维护两个小文本文件：

```text
%LOCALAPPDATA%Low\Ludeon Studios\RimWorld by Ludeon Studios\VulkanFallbackStage.txt
%LOCALAPPDATA%Low\Ludeon Studios\RimWorld by Ludeon Studios\VulkanInit.pending
```

Vulkan 初始化失败、或者只是**被认为**失败时，引擎会把 `VulkanFallbackStage` 往上抬（0 → 2 → 3），并放弃自带的 `vulkan-1.dll`（1.4.363），改用系统那份（1.3.261）。这部分算正常设计。坑在另一个文件：**正常退出也会把 `VulkanInit.pending` 留成 `1`**，下一次启动把它读成"上次死在 Vulkan 初始化里"，于是再抬一级。到 3 之后它不会自己回来。

| 时刻 | `VulkanInit.pending` | 这次启动做了什么 |
| --- | --- | --- |
| 23:44 | 1（上一轮正常退出留下的） | `Vulkan fallback stage 2: the previous launch died inside Vulkan initialisation`，改用系统 loader 1.3.261 |
| 00:05 | 0（人工写入） | 日志里没有 fallback 行，用自带 loader 1.4.363，`GPU [0] AMD Radeon RX 7900 XTX (Vulkan 1.3.277)` |
| 00:19 | 又是 1（退出时写的） | 下一轮本来会再掉一级 |

修法是启动前把两个文件都**写成 `0`**——注意是写，不是删：删掉的配置文件会被 Steam 云同步在几秒内复原，改过内容的不会。这样处理之后，两轮验收都稳定在 stage 0 加自带 loader。

这和显卡没关系，所以重装或升级驱动在这里不会有任何变化。

## 载入期的 ERROR 不是崩溃

第二轮产生了 244 行 `ERROR`，全部落在载入的那两秒里（`00:12:02`–`00:12:03`）；之后 7 分钟的游戏过程只产生 1 条。所以错误条数不是健康指标，**载入完成后仍在复现、且能归因到具体模组的错误**才是。

| 签名 | 条数 | 是什么 |
| --- | --- | --- |
| `Tried to register the same list of load IDs twice. pathRelToParent=/animations_drivenPawns` | 约 90 | 多个种族/动物模组把同一个动画目录给每种素体都注册了一遍；无害，代价是内存和载入时间 |
| `MatFrom with null sourceTex` | 8 | 材质引用了不存在的贴图路径 |
| `Could not find class MoveSteamGeyser.Building_SteamGeyserPlus` | 7 | 某个 Def 指向模组已经不再附带的类 |
| `Could not load reference to NivarianMotherShipRequestCurrencyDef named PowerCoin/VolatileReactive` | 若干 | 改名后的 Def 仍留在存档或别的模组 XML 里 |
| 缺 GameComponent 类型（Playlist、WASD，均已卸载） | 2 | 存档里的旧组件，数据被丢弃，其余正常 |
| `Could not resolve` 交叉引用 | 3 | XML 引用了不存在的 Def，该字段不加载 |

由此得到两条判断规则。第一，"日志一片红"和"游戏坏了"是两个问题，分界线在时间上：载入完成之前，还是之后。第二，重复注册这类报错值得反馈给作者，理由是载入时间和内存，不是稳定性。

同样的区分也适用于补丁失败。一个硬编码 1.6 IL 偏移的 `Transpiler` 在 1.7 上不会温柔地报个错——它产出非法 IL，把整个方法打掉，报 `InvalidProgramException`。这种时候你看到的是一条吓人的错误，而不是两百条警告。

## 悄悄失效的补丁目标

这个构建里，只有 `Assembly-CSharp` 内的方法被配置为可补丁化且禁止内联。对**模组 DLL** 里的方法打 Harmony 补丁，仍然会"成功"：Harmony 找得到方法，补丁装上了，没有任何异常——然后 JIT 把原方法体内联，补丁永远不会执行。症状是某个功能"什么都没做"，而日志干干净净。

两条可行路线，按优先级：改模组读的数据（XML、Def、设置），或者改这个模组自己的源码重新编译。从外面打补丁不在此列。

## 一类值得认识的 bug：没有 def 的 giver

`JobGiver_GetJoy` 这类对象的行为来自 `JoyGiverDef`。用 `new` 直接构造出来的实例，`def` 是 null，而 `TryGiveJob` 里第一处解引用就会抛：

```text
Exception in Verse.AI.ThinkNode_PrioritySorter TryIssueJobPackage: System.NullReferenceException
  at RimWorld.JobGiver_GetJoy.TryGiveJob
  at RimWorld.JoyGiverFeed.GetJoyJob
  at ...MoodWorkUtility.MakeJoyJob
  at ...JobGiverWork_Patch.Postfix
```

从下往上读，它像是原版的问题，因为顶上几帧都是原版。其实不是：postfix 抛了异常，异常穿进 think tree，于是每个找工作的小人都要付一次代价——这是热路径，每个小人每次搜索一条。

修法是用 `JoyGiverDef` 构造（`Activator.CreateInstance`，再赋 `giver.def`）而不是 `new`；同时把 postfix 整个包进 `try/catch`，让热路径上的失败代价是"这次不插队"，而不是"这个小人这次找不到工作"。

## 静态构造只失败一次，就永远失败

WorkTab 的工作表和 Numbers 的数值表都变成了一个空窗口——只剩左上几个小按钮和一条滚动条。日志是这么说的：

```text
Exception filling window for WorkTab.MainTabWindow_WorkTab:
  System.TypeInitializationException: The type initializer for 'WorkTab.LabelUtilities' threw an exception.
  ---> System.ArgumentNullException: Value cannot be null. (Parameter 'method')
   at HarmonyLib.AccessTools.MethodDelegate[DelegateType](...)
   at WorkTab.LabelUtilities..cctor()
   at WorkTab.LabelUtilities.VerticalLabel(...)
   at WorkTab.PawnColumnWorker_WorkType.DrawVerticalHeader(...)
```

`LabelUtilities` 的静态构造要反射 Unity 内部的 `GUIClip`，拿一个"裁剪矩形"的委托。这个 build 的 `UnityEngine.GUIClip`（来自 `UnityStubs.dll`）有 `Unclip(Vector2)`、`topmostRect`、`GetTopRect()`，**没有 `visibleRect` 属性**。于是 `PropertyGetter` 返回 null，`MethodDelegate` 抛异常，这个类型在本次会话里就彻底废了——之后每一次访问都抛 `TypeInitializationException`，不是返回错误值，是根本不给机会。类初始化时的一次反射失手，打掉两张表，4046 条日志同源。

修法是保留模组二进制，只把它 cctor 里的字符串字面量 `"visibleRect"` 换成 `"topmostRect"`（Unity 语义里是同一个最外层裁剪矩形，而且 Stub 里确实有）。改发布 DLL 里的一个字符串，比重新编一个第三方模组改动小得多；而这件事 Harmony 补不了——类型已经初始化失败，没有可补的目标了。

之后在同一个存档上实测：工作表正常画出 23 名殖民者和全部竖排工作表头，数值表的预设可以切换并正常出数据，手术表正常绘制；该会话 `TypeInitializationException` = 0。

值得记住的普遍结论只有一句：`TypeInitializationException` 是单向门。读它最里面那层异常，一次修掉；比数它刷了多少条错误有用。

## 明确不修的部分

- 重复的动画 load ID：作者侧问题，影响观感与载入时间。
- 存档里失效的 GameComponent：存档来自装着那些模组的时候，游戏丢弃数据的行为是正确的。
- 搬运途中 `RimKeeperAnimals` × `FiveSecondRule` 的空 Map 报错：需要模组侧判空，代价是一次搬运任务。

一份写着"不修，原因如下"的台账，比只统计"错误变少了"的台账有用。同样地，错误数下降不被当作修复生效的证据——证据是同一个场景现在行为正确，上面那两轮跑的就是这个。
