# Meat Cleaver Revert (切肉刀回调)

[简体中文](README.zh-CN.md) | English

A standalone mod for **Slay the Spire 2** (v0.115.0) that reverts the Ancient relic **Meat Cleaver** (`MEAT_CLEAVER`) "Cook" Rest Site option to its beta value:

| Version | Cook option |
| --- | --- |
| Vanilla v0.115.0 | Remove 2 cards from your Deck and gain **5 Max HP** |
| With this mod | Remove 2 cards from your Deck and gain **9 Max HP** |

## Why 9 Max HP?

The beta / v0.98 historical value of Meat Cleaver's Cook option was +9 Max HP (also preserved by TimeMachine's historical relic effects). The current release reduced it to 5. This mod restores the beta number in place without adding a new relic ID or replacing the vanilla relic.

## Compatibility

This mod is designed to coexist with your existing mod list, especially relic statistics and tracking mods:

- **No framework dependency** — only `sts2.dll` and the game's bundled `0Harmony.dll`.
- **No `prefix` returning `false` and no method body replacement** — the vanilla `CookRestSiteOption.OnSelect` async state machine, card-removal prompt and `CreatureCmd.GainMaxHp` call all still execute normally.
- **StatTheRelics / RelicLedger / RelicTracker / MoreStatistic**: they observe the real `CreatureCmd.GainMaxHp` call and the actual Max HP delta, so `Max HP Gained` and `Cards Removed` automatically record **9** instead of 5. No hard-coded vanilla numbers are overwritten in those mods.
- **TimeMachine**: its historical `CookText.Postfix` and `CookEffect.Prefix` are untouched; `LocString.Add("MaxHp", 9m)` overwrites by key, so both mods agree on 9.
- **All 17 game languages**: `OPTION_COOK.description` uses the `{MaxHp}` dynamic token in every language, so restoring the description value automatically updates the Rest Site button without shipping a PCK or language overrides.
- **"Cook" keyword hover tip & Compendium**: the static `static_hover_tips:COOK.description` string (shown when hovering the Meat Cleaver relic, the Cook keyword, and in the Compendium) hard-codes the number instead of using `{MaxHp}`. The mod rewrites that lookup so it also reads **9** in every language (including the two locales that still shipped 5).

### How it works (5 independent layers)

1. **Description value** — Harmony transpiler on `CookRestSiteOption.get_Description` replaces the compiled `_maxHpGain = 5` constant feeding `LocString.Add("MaxHp", ...)` with `9`; a postfix re-enforces the token if another mod overwrote it.
2. **Cook Max HP gain** — Harmony transpiler on the compiler-generated `CookRestSiteOption.<OnSelect>d__*.MoveNext` replaces the `5m` constant passed to `CreatureCmd.GainMaxHp` with `9m`.
3. **Runtime guard** — a stateless prefix on `CreatureCmd.GainMaxHp` checks the caller stack and upgrades `5m` to `9m` only when the call originates from `CookRestSiteOption`'s async state machine; all other Max HP gains are unaffected.
4. **Cook keyword text** — a postfix on `LocTable.GetRawText(string)` rewrites `static_hover_tips:COOK.description` (`[green]5[/green]` → `[green]9[/green]`) on lookup, covering the relic tooltip, hover tips and the Compendium in all 17 languages.
5. **Runtime verification** — a lightweight prefix/postfix pair on `CookRestSiteOption.OnSelect` logs the real Max HP delta of the first Cook once, so the game log proves which number actually reached the creature.

Each layer is installed independently with try/catch; a failure in one layer logs an error without crashing the game.

## Installation

### Steam Workshop (recommended)

Subscribe to [Meat Cleaver Revert on the Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3867056060) and enable it in the in-game Mod Manager.

### Manual

Copy `MeatCleaverRevert.dll` and `MeatCleaverRevert.json` into:

```
<Slay the Spire 2>/mods/MeatCleaverRevert/
```

No PCK file is required.

## Building from source

Requires .NET 10 reference assemblies and Roslyn (downloaded automatically on first run), plus a local Slay the Spire 2 installation.

```bash
python build.py                # build and install into the game's mods folder
python build.py --no-install   # build only
```

Set `STS2_GAME_DIR` to override the game path, or `STS2_TOOLS_DIR` to reuse a local Roslyn + .NET 10 ref cache.

## Verification

An isolated Harmony harness against the installed `sts2.dll` (v0.115.0) confirmed:

- `5/5` layers installed;
- `CookRestSiteOption.Description`: `{MaxHp}` constant is `9` in the patched IL;
- `CookRestSiteOption.<OnSelect>d__9.MoveNext`: `GainMaxHp` constant is `9` in the patched IL;
- `CreatureCmd.GainMaxHp` prefix has no false positives on non-Cook callers;
- `static_hover_tips:COOK.description` returns `[green]9[/green]` for English and Simplified Chinese samples, leaves other keys/tables untouched, and keeps locales that already said 9 intact.

When you actually cook once in game, the log shows `[MeatCleaverRevert] Cook verified at runtime: Max HP X -> Y (+9).`

## Disclaimer

Fan-made mod for Slay the Spire 2; not affiliated with Mega Crit Games. Uninstalling the mod restores the vanilla value of 5 Max HP.
