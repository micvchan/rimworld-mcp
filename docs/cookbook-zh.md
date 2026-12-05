---
layout: default
title: 配方集
---

[English](cookbook.md) | **中文**

# 配方集

真实任务、确切的调用、输出怎么读。没有一条是假设出来的——每一条都是让人做出这个工具的那个处境。

动手之前先调一次 `rimworld-build` 的 `config`。它会把所有解析到的路径打出来，这样装错根目录会表现为一行输出，而不是四次调用之后一个莫名其妙的失败。

---

## 「日志有四万行，我看不出哪里坏了」

```
log_summary  { "version": "1.7" }
```

按签名分组，不按行。每条不同的错误一行，带计数、首次与末次位置、一段样本堆栈，以及归属到哪个模组。

从上往下读：计数最高的通常是一个模组在死循环里失败，而不是四十个独立问题。在一次 281 行的会话日志上，它把 220 条压成 220 个签名，并把其中 124 条追到同一个种族模组。

如果两个签名看着一样却分开出现，说明它们在签名保留了的东西上不同——一个参数类型、一个帧。那个差别往往就是全部诊断。

```
log_attribute  { "text": "Could not load type 'Verse.PawnRenderer'" }
```

手上只有一条错误而不是整份日志时，它直接回答「这是谁的」：某个模组，还是原版。

---

## 「我加了个模组，游戏起不来了」

```
check_load_order  { "version": "1.7" }
```

依赖是否在被依赖者之前、有无环、有无重复 packageId——外加一个 `environment` 块。那个块比看上去重要：如果 `ModsConfig.xml` 由 RimArcho 管理，它下次保存会覆盖你在这里写的顺序，而报告会在你花一小时修一个活不过今晚的顺序之前先说出来。

```
sort_plan  { "version": "1.7" }
```

拿一份临时副本跑排序脚本，只 diff 结果。真实配置一个字节不动，所以在你还在犹豫的时候跑是安全的。

`sort_apply` 会写盘、先备份、游戏在跑时拒绝。这个拒绝是刻意的：游戏把配置握在内存里，退出时写回去，会话中途的修改会被静默丢掉。

**它不会把新模组加进 `activeMods`。** 排序只重排已经启用的东西。一个躺在 `Mods/` 里而不在列表中的模组仍然不生效——那是另一步，偷偷替你做了反而会是个意外。

---

## 「存档说它需要我明明装了的模组」

通常是 `packageId` 对不上，不是模组没装。存档记的是 ID；模组声明的是另一个 ID；两者哪怕差一个命名空间前缀，存档就报缺失。

```
check_save  { "version": "1.7" }
```

列出存档想要什么、本机装了什么、哪些缺。当一个模组被改名，这两个条目看着毫不相干——`Solaris.RatkinRaceMod` 对 `fxz.Solaris.RatkinRaceMod.odyssey`——工具会把它们标成「疑似同一个模组」，而不是留给你猜。

---

## 「这个模组停在 1.6，我想让它在 1.7 上跑」

```
compat_plan  { "version": "1.7", "source": "workshop", "grade": "xml_only" }
```

给每个已启用模组按目标版本分级：`ready`、`dll_clean`、`xml_only`、`needs_testing`、`broken`。从 `xml_only` 开始——没有 DLL、或者 DLL 通过了元数据检查的，是最便宜的一类。

```
compat_pack  { "version": "1.7", "packages": "Author.SomeMod", "confirm": true }
```

把模组复制到 `_Compat/1.7/MICVCHAN_UP_<id>/`，**只改副本的** `About.xml`，并生成一个 `LoadFolders.xml` 把 1.7 指向模组实际拥有的内容目录。原件永远不动。

**`packageId` 是刻意保留的。** 整个技巧就在这里：旧存档按 `packageId` 匹配，保留它意味着模组搬到 1.7 之后存档仍然认得它。

启用这个副本之前要知道两件事：

- `dll_clean` 表示元数据检查通过，不表示能跑。一个 DLL 可以只引用仍然存在的类型，然后在运行时行为错误。
- 原模组还启用着的时候不要启用副本。它们刻意共享同一个 `packageId`，加载顺序检查会（正确地）报 `duplicate_package_id`。

---

## 「我想让旧存档在 1.7 上继续能用」

```
save_upgrade  { "path": "latest", "version": "1.6", "gameVersion": "1.7.5021 rev1365" }
```

默认是空跑——只告诉你它会改什么。加 `confirm: true` 之后它才：

1. 备份成 `.bak-before-upgrade`
2. 改写 `<gameVersion>`
3. 重绑 `<modIds>` 里的老 `packageId`：先精确匹配，再归一化同模组检测，最后是你显式给的 `map`
4. 重新读回来，证明那些旧 ID 真的没了

本机没有对应物的 ID 会回到 `unresolved` 里。它们是列出来，不是被丢掉——因为静默删掉一条模组引用，正是殖民地丢掉家具的方式。

**它不做什么：** 它不为新版本砍掉的内容合成占位 Def。一份引用了「哪里都不再存在的 Def」的存档，仍然需要那一步，而那是对「这玩意儿该变成什么」的判断。

---

## 「我的模组在 1.6 编得过，1.7 编不过」

```
api_check  { "version": "1.7", "dll": "<你编出来的 DLL 路径>" }
```

不是比名字。它比参数个数、完整参数类型、基类链——`SetQuality(QualityCategory, ArtGenerationContext)` 多出一个可空参数会被报出来，不是被忽略——并且从 attribute blob 里读 Harmony 的目标，而不是猜字符串。

```
type_info  { "version": "1.7", "type": "Verse.PawnRenderer" }
```

检查说某东西没了的时候，这个告诉你实际存在的是什么：成员、参数个数、参数类型。最常见的发现是方法还在，签名没了。

```
check_mod  { "version": "1.7", "path": "<模组目录>" }
```

不用编译的整包体检：XML 里的 `Class=`、源码里的反射字符串、Harmony 目标。

---

## 「我这 600 个模组里，哪些在 1.7 上真的有风险」

```
audit_mods  { "version": "1.7", "strictVersion": true }
```

遍历该版本的模组目录，每个 DLL 算 SHA-256，按 DLL 缓存，第二次只重查变过的，并在缓存旁边写一份 CSV。

`strictVersion: true` 是「报告」和「噪音」的分界。在 1.6/1.7 并装的机器上不加它，审计把两个版本混在一起，产出 11,871 个错误；加上之后剩下 561 个 DLL，清单才可行动。

---

## 「两个模组打架，报错里的类型跟它们俩都没关系」

```
diagnose  { "text": "Could not resolve cross-reference: No SomeMod.DefType named Foo" }
```

跨工具的那一步。它抽类型名、查原版索引、走每个模组程序集的元数据看谁**定义**谁**引用**、扫补丁 XML 里的 `Class=`，然后按类型给结论：

- 原版有，但被某个补丁覆盖了
- 由某个没启用的模组定义
- 没有任何东西定义它，而这里有引用它的模组

最后一种最常见，也正是日志永远告诉不了你的那种：崩的那个模组不是错的那个。

---

## 「有东西变了，我不知道变了什么」

```
log_diff  { "a": "<旧日志>", "b": "<新日志>" }
```

只返回新增、消失、改变的签名。用于「加了这个模组之前是好的」——新出现的那个签名就是答案。

```
log_watch  { "version": "1.7", "offset": 0 }
```

给还在写的日志用。按字节偏移读，所以重复调用只返回新增的部分，而不是整份文件再来一遍。

---

## 「我想写模组，不只是看日志」

```text
scaffold_mod { "name": "My Tweaks", "versions": "1.7" }
```

然后一件一件生成，每一件都落在游戏那个版本真正会读的目录里：

```text
new_def   { "projectPath": "<模组>", "defType": "ThingDef", "defName": "MyIngot" }
new_comp  { "projectPath": "<模组>", "className": "CompMyThing" }
new_patch { "projectPath": "<模组>", "targetType": "Verse.Pawn", "method": "Tick", "kind": "postfix" }
```

`new_patch` 用**字符串**指定目标，所以只为了写个骨架不必先去引用对方的程序集。生成完它会编译并跑 `api_check`，拿版本索引核对目标：`Verse.Pawn.TickNope` 在同一次调用里就报 `harmony_missing_member`，而不是等进游戏才在日志里出现「undefined method」。

```text
dev_cycle { "projectPath": "<模组>", "confirm": true }
```

编译 → 装进该版本的 `Assemblies`（旧 DLL 自动备份）→ 每一阶段给一条结论。加 `"launch": true` 就顺带跑一次冒烟。不传 `confirm` 只打印计划；编译失败会停在编译，不会把在跑的游戏写出半份 DLL。

最后一阶段是整包体检，所以返回里直接告诉你刚装进去的这个 DLL 能不能加载，不用装完再单独调一次 `check_mod`。

## 「新加的 Def 在游戏里是红字，说缺贴图」

```text
new_texture { "projectPath": "<模组>", "texPath": "Things/Item/MyIngot" }
```

在 Def 期望的位置写一张 128×128 占位 PNG，先把东西跑起来，真素材慢慢找。只写占位图，已有贴图一概不碰。

```text
new_xml_patch { "projectPath": "<模组>", "op": "add", "targetDef": "Steel", "xpath": "statBases/StuffEffectMultiplierArmor", "value": "<li>1.2</li>" }
```

XML 补丁不用写 C#、不用重新编译：xpath 自动拼，`op` 覆盖 add / replace / insert / remove / setname，`ifMod` 包成「这个模组在场才生效」。手写最容易错的几处它都兜了：`value` 少个闭合标签会被补齐（返回里标 `valueRepaired`），闭合标签对不上直接拒（`invalid_value_xml`），同名文件不覆盖、回 `file_exists`。

## 「我的工程有好几个 csproj，编出来的产物是错的」

```text
build_mod { "projectPath": "<模组>/Source/Loadout/Loadout.csproj", "version": "1.7" }
```

指到 `.csproj`（或用 `projectFile` 参数）就按工程定义编：只编 `<Compile>` 列的源文件、按 `<AssemblyName>` 命名产物、按各个 `<HintPath>` 引程序集。只给目录的话是「目录下所有 `.cs` 编成一个 DLL」，多工程布局下 CLI 的 `Program.Main` 会一起进游戏程序集——编得过，产物还是错的。

返回的东西是用来核对的，不是用来相信的：`sources[]` 里不该有 CLI 的入口、`assemblyName` 该等于 `About` 期望的那个、`references[]` 里该有游戏自带的程序集。一个目录下有多个 csproj 又没指定的话，工具**拒编**（`exitCode -4` / `method refused` / 警告 `refused-multiple-projects`），不去猜——它不需要替你挑，只需要不给你一份错的。

同样的口径也管着 `dev_cycle`：

```text
dev_cycle { "projectPath": "<模组>", "projectFile": "<模组>/Source/Loadout/Loadout.csproj", "install": true, "confirm": true }
```

`projectFile` 会透传给 `build_mod`，一条命令「编对 + 装对 + 体检」。装完再核一眼 `install.assemblyName` 与 `install.packageId`：文件名和程序集名对不上会出 `assembly-name-mismatch` 警告——那通常意味着装进去的不是这个工程该有的产物（比如目录直编那份把 `Program.Main` 也带上了）。