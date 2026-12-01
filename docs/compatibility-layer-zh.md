---
layout: default
title: 兼容层
---

[English](compatibility-layer.md) | **中文**

# 1.6 模组怎么跑在 1.7 上，旧存档为什么还能载入

这一页大部分内容之所以存在，是因为「RimWorld 1.7 改了 API」这个显而易见的解释并不是真正弄坏东西的那个。下面这些故障，是在一台 627 个模组的机器上真金白银买来的。

---

## `.rimunity` 就是一个 DLL

RimWorld 1.7 把模组程序集从 `SomeMod.dll` 改名成 `SomeMod.rimunity`，旁边坐着一个描述协议版本的小文件 `SomeMod.rimunity.json`：

```json
{ "protocol": 1, "minimumVersion": "0.1.11" }
```

文件本身仍然以 `MZ` 头开始。它是一个标准 PE 容器——普通 .NET 元数据，`System.Reflection.Metadata` 能读，能当程序集加载，任何 IL 工具都能反编译。就分析而言改名只是皮，但它弄坏了所有 glob `*.dll` 的工具。

就是这么一行假设，让整整一类 1.7 模组曾经对静态分析不可见：不是「不支持」，只是从来没被打开过。这里的所有工具现在两种扩展名都读。

**实际后果：** 你要写自己的检查器，就必须接受 `.rimunity`，否则你在静默跳过最新、也最可能已经坏掉的那批模组。

---

## `packageId` 是存档对模组的唯一把手

存档不存模组名，也不存文件夹路径。它存一串 `packageId` 字符串。对上了，存档就载入；少一个，它就报「missing mod」——哪怕那个模组就在那儿、已启用、正常工作。

这就是 `compat_pack` 在造 1.7 副本时**保留** `packageId` 的原因。它重写 `supportedVersions`，给显示名加前缀，生成 `LoadFolders.xml`——但 ID 不动。改 ID 会让每一个用过这个模组的存档坏掉，而没有任何好处。

这也是「原版和副本同时启用」会产出 `duplicate_package_id` 的原因。那不是检查的 bug，那是检查注意到有两个模组宣称同一个身份。

### 当 ID 是真的变了

模组作者确实会改包名——通常是接手维护时加命名空间前缀。存档于是握着一个没有任何东西回应的 ID。

`save_upgrade` 分三趟解决：

1. **精确匹配** —— 那个 ID 还在
2. **归一化同模组检测** —— `Solaris.RatkinRaceMod` 和 `fxz.Solaris.RatkinRaceMod.odyssey` 归一化到同一个核心，于是被当成同一个模组
3. **你显式给的 `map`** —— 用在归一化不够的场合

剩下的作为 `unresolved` 返回。列出来，不删除——不打招呼就从存档里删掉一条模组引用，正是殖民地悄悄丢掉家具的方式。

---

## 把存档写回去而不弄坏它

RimWorld 的存档是 zstd 压缩的 XML。要重写它，两个细节重要：

**帧的 content size 必须写。** 不带它的 zstd 帧在多数工具里解压正常，但 RimWorld 更严格。`save_upgrade` 写出的帧会带上它，跟游戏自己产出的一致，所以文件除了预期的修改之外读回来逐字节相同。

**靠重读验证，不靠相信写入端。** 写完之后，工具重新打开文件、解压、检查旧 ID 确实没了。「报告成功」和「文件真的变了」是两件事。

---

## DefOf 陷阱：绑定发生在什么时候

这就是那个「看着像模组坏了、其实不是」的故障。

RimWorld 的 `[DefOf]` 类持有按名字指向 Def 的静态字段，在启动时解析。如果解析发生在 Def 数据库载入之前，每个字段都留在 `null`——而且之后不会再试一次。

`[StaticConstructorOnStartup]` 类本应在 Def 载入之后运行。但一个模组构造函数只要碰到那个类，就会把它的静态构造函数提前拉进 `CreateModClasses`，而那一步跑在 Def 存在**之前**。每个 `GetDef` 都返回 `null`，每个字段都被设成 `null`，没有任何东西会去修它。

症状不是「DefOf 坏了」。而是：

```
NullReferenceException
  at SomeMod.GoodwillSituationWorker.GetNaturalGoodwillOffset(Faction other)
  at RimWorld.GoodwillSituationManager.Recalculate(...)
  at RimWorld.ITab_Pawn_Visitor.DoSlaveTab(...)
```

一个打不开的奴隶页签，罪名落到一个看着没问题的方法上。那个方法确实没问题——它解引用了一个从未绑定的字段。

**诊断：** 找那一行报告补了多少字段的日志，看答案是不是零。大范围扫描出现 `0 filled`，意思是绑定跑太早了，不是 Def 缺失。

**修复，而不碰原模组：** 一个独立的 `[StaticConstructorOnStartup]` 程序集，扫描所有已加载程序集里的 `[DefOf]` 类，对每个仍然是 `null` 但数据库里确实有对应 Def 的字段把它设上。再给受害方法挂一个 Harmony finalizer，让真正的修复到位之前症状是可存活的。

1.7 给 `DefOfHelper.RebindAllDefOfs` 加了一个 `earlyTry` 两阶段过程，那是原版侧对这个顺序问题的承认。它救不了一个在 `CreateModClasses` 期间就读了字段的模组。

---

## 成批失效的 Harmony 补丁

一个 Harmony 补丁在绑定时抛异常，这个异常能把整个 `PatchAll` 一起带走——于是只要有一个补丁方法写错，这个模组的**整套**补丁就静默地全都不生效。模组看起来加载了，出现在列表里，什么都不做。

最常见的原因是签名不匹配：

```csharp
[HarmonyPatch(typeof(MentalStateHandler), "TryStartMentalState")]
public static bool Prefix(Pawn __instance, ref bool __result)   // 类型错了
```

`__instance` 必须是声明类型。`MentalStateHandler` 不是 `Pawn`，于是 Harmony 拒绝，理由 *"Unrelated classes cannot describe the same non-null object"*——然后整个 `PatchAll` 里的其他东西一起走。

由此两条：

**按归属诊断。** 把补丁方法按声明它们的模组分组；一个失败意味着整组可疑，不只是失败的那个方法。

**私有字段是够得着的。** `MentalStateHandler.pawn` 在 1.7 里是私有的。兼容补丁用 Harmony 的 `___pawn` 参数读它，而不是去改原始程序集里的任何东西：

```csharp
public static bool Prefix(MentalStateHandler __instance, Pawn ___pawn, ref bool __result)
```

---

## 这里的「修好」是什么意思

整个兼容路线的原则是：**不改别人的模组。**

一个 1.6 模组被 `compat_pack` 带到 1.7，那是一份副本，重写了 `About.xml`、生成了 `LoadFolders.xml`——原目录里什么都不变。一个坏补丁靠在一个独立程序集里重新正确声明来修，并且带守卫：作者哪天自己修好了，它就自动让路。一个坏掉的 DefOf 绑定靠晚绑定来修，不是靠去编辑那个绑早了的模组。

代价是用户的 `Mods/` 里多了一个文件夹。好处是删掉那个文件夹就回到之前的确切状态，而且任何上游更新都不需要手工合并。
