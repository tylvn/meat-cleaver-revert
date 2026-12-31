# Meat Cleaver Revert（切肉刀回调）

简体中文 | [English](README.md)

面向 **《杀戮尖塔 2》**（v0.115.0）的独立模组，将先古遗物「切肉刀」（Meat Cleaver）在篝火处的「烹饪」选项回调到测试版数值：

| 版本 | 烹饪选项 |
| --- | --- |
| 原版 v0.115.0 | 从牌组中移除 2 张牌，获得 **5 点生命上限** |
| 启用本模组 | 从牌组中移除 2 张牌，获得 **9 点生命上限** |

## 为什么是 9 点？

切肉刀「烹饪」在测试版（v0.98 历史数值）为 +9 生命上限，正式版下调为 5。本模组原地回调该数值，不新增遗物 ID，也不替换原版遗物。

## 兼容性

本模组专为与你已安装的其它模组（尤其是遗物数据统计类模组）共存而设计：

- **无框架依赖**：仅引用 `sts2.dll` 与游戏自带的 `0Harmony.dll`。
- **不跳过原版方法体**：没有任何返回 `false` 的 prefix，也不替换 `CookRestSiteOption.OnSelect` 的异步状态机；原版的选牌移除流程与 `CreatureCmd.GainMaxHp` 调用全部照常执行。
- **StatTheRelics / RelicLedger / RelicTracker / MoreStatistic**：这些模组通过监听真实的 `CreatureCmd.GainMaxHp` 调用及生命上限变化差值来统计，因此「Max HP Gained」和「Cards Removed」会自动记录 **9**，而不会与任何写死的原版数值冲突。
- **TimeMachine**：其历史版本 `CookText.Postfix` 与 `CookEffect.Prefix` 不受影响；`LocString.Add("MaxHp", 9m)` 按键覆盖，双方数值一致为 9。
- **全 17 种语言**：`OPTION_COOK.description` 在所有语言中使用 `{MaxHp}` 动态占位符，因此只需恢复描述数值即可自动更新篝火按钮描述，无需附带 PCK 或语言覆盖文件。
- **「烹饪」关键词悬浮提示与百科大全**：`static_hover_tips:COOK.description`（鼠标悬停切肉刀遗物、烹饪关键词及百科大全中显示）把数值写死在文本里而非使用 `{MaxHp}`，模组在读取时重写该条目，使全部语言都显示 **9**（含原版仍写 5 的语言）。

### 实现原理（五层独立保护）

1. **描述数值**：Harmony transpiler 修补 `CookRestSiteOption.get_Description`，把编译进 IL 的 `_maxHpGain = 5` 常量改为 `9`；postfix 兜底，防止其它模组覆盖描述令牌。
2. **实际生命上限增益**：Harmony transpiler 修补编译器生成的 `CookRestSiteOption.<OnSelect>d__*.MoveNext`，把传给 `CreatureCmd.GainMaxHp` 的 `5m` 改为 `9m`。
3. **运行时兜底**：`CreatureCmd.GainMaxHp` 的无状态 prefix 检查调用栈，仅当来自 `CookRestSiteOption` 的异步状态机时把 `5m` 提升为 `9m`；其它来源的生命上限变化完全不受影响。
4. **烹饪关键词文本**：`LocTable.GetRawText(string)` 的 postfix 在读取时重写 `static_hover_tips:COOK.description`（`[green]5[/green]` → `[green]9[/green]`），覆盖遗物悬浮提示、关键词提示与百科大全的 17 种语言。
5. **运行时验证**：在 `CookRestSiteOption.OnSelect` 上挂轻量 prefix/postfix，首次烹饪完成后在日志中记录真实生命上限变化，便于确认实际生效数值。

每层独立 try/catch 安装，单层失败只会写错误日志，不会导致游戏崩溃。

## 安装

### Steam 创意工坊（推荐）

订阅 [Steam 创意工坊的 Meat Cleaver Revert](https://steamcommunity.com/sharedfiles/filedetails/?id=3867056060)，并在游戏内 Mod 管理器中启用。

### 手动安装

将 `MeatCleaverRevert.dll` 与 `MeatCleaverRevert.json` 复制到：

```
<Slay the Spire 2>/mods/MeatCleaverRevert/
```

无需 PCK 文件。

## 从源码构建

需要 .NET 10 参考程序集与 Roslyn（首次运行自动下载）以及本机《杀戮尖塔 2》安装。

```bash
python build.py                # 构建并安装到游戏 mods 目录
python build.py --no-install   # 仅构建
```

可用 `STS2_GAME_DIR` 覆盖游戏路径，`STS2_TOOLS_DIR` 指定本地 Roslyn + .NET 10 参考程序集缓存。

## 验证

基于本机已安装 `sts2.dll`（v0.115.0）的独立 Harmony 测试验证通过：

- `5/5` 保护层全部安装成功；
- `CookRestSiteOption.Description` 修补后 IL 中 `{MaxHp}` 常量为 `9`；
- `CookRestSiteOption.<OnSelect>d__9.MoveNext` 修补后 IL 中 `GainMaxHp` 常量为 `9`；
- `CreatureCmd.GainMaxHp` prefix 对非烹饪调用无误触发；
- `static_hover_tips:COOK.description` 在英文与简体中文样本下返回 `[green]9[/green]`，其它键/表不受影响，原版已写 9 的语言保持不变。

实际在游戏内完成一次烹饪后，日志会输出 `[MeatCleaverRevert] Cook verified at runtime: Max HP X -> Y (+9).` 以确认生效数值。

## 免责声明

Slay the Spire 2 玩家自制模组，与 Mega Crit Games 无关。卸载后自动恢复原版 5 点生命上限。
