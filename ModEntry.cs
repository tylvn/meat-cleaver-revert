using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using HarmonyLib;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.RestSite;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Modding;

namespace MeatCleaverRevert;

/// <summary>
/// Reverts the Ancient relic Meat Cleaver's "Cook" Rest Site option to the beta value:
/// remove 2 cards from your Deck and gain 9 Max HP (vanilla v0.115.0 grants 5).
///
/// Design goals:
///   * Standalone: only sts2.dll and the game's bundled 0Harmony.dll are referenced.
///   * No localization PCK: the {MaxHp} token in all 17 languages is fed by
///     CookRestSiteOption.Description, so restoring the number updates every language.
///   * The static "Cook" keyword hover tip / Compendium entry (static_hover_tips:
///     COOK.description) hard-codes the number, so it is rewritten at lookup time too.
///   * Stat-mod safe: no prefix returns false and no method body is replaced.
///     StatTheRelics / RelicLedger / RelicTracker observe the real Max HP delta (9),
///     and TimeMachine's historical CookEffect coexists without being skipped.
/// </summary>
[ModInitializer(nameof(Initialize))]
public static class ModEntry
{
	public const string ModId = "MeatCleaverRevert";
	public const int RevertedMaxHp = 9;
	public const int VanillaMaxHp = 5;
	private const int LayerCount = 5;

	public static void Initialize()
	{
		Harmony harmony = new Harmony(ModId);
		List<string> active = new List<string>();
		List<string> failed = new List<string>();

		Apply("DescriptionValue", delegate
		{
			MethodInfo? getter = typeof(CookRestSiteOption)
				.GetProperty("Description", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
				?.GetGetMethod(nonPublic: true)
				?? throw new MissingMethodException("CookRestSiteOption.Description getter was not found");

			harmony.Patch(getter,
				null,
				new HarmonyMethod(typeof(RevertPatches), nameof(RevertPatches.DescriptionPostfix)),
				new HarmonyMethod(typeof(RevertPatches), nameof(RevertPatches.DescriptionTranspiler)));

			Log.Info($"[MeatCleaverRevert] Patched CookRestSiteOption.Description: {{MaxHp}} = {RevertedMaxHp} (all languages).", 2);
		}, active, failed);

		Apply("CookMaxHpGain", delegate
		{
			Type? stateMachine = FindCookStateMachine()
				?? throw new TypeLoadException("CookRestSiteOption.<OnSelect>d__* state machine was not found");

			MethodInfo? moveNext = stateMachine.GetMethod(
				"MoveNext",
				BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
			if (moveNext == null)
			{
				throw new MissingMethodException($"{stateMachine.FullName}.MoveNext was not found");
			}

			harmony.Patch(moveNext,
				null, null,
				new HarmonyMethod(typeof(RevertPatches), nameof(RevertPatches.CookMoveNextTranspiler)));

			Log.Info($"[MeatCleaverRevert] Patched {stateMachine.Name}.MoveNext: GainMaxHp = {RevertedMaxHp}.", 2);
		}, active, failed);

		Apply("GainMaxHpGuard", delegate
		{
			MethodInfo? gainMaxHp = typeof(CreatureCmd).GetMethod(
				"GainMaxHp",
				BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
			if (gainMaxHp == null)
			{
				throw new MissingMethodException("CreatureCmd.GainMaxHp was not found");
			}

			harmony.Patch(gainMaxHp,
				new HarmonyMethod(typeof(RevertPatches), nameof(RevertPatches.GainMaxHpPrefix)));

			Log.Info($"[MeatCleaverRevert] Installed CreatureCmd.GainMaxHp runtime guard for Cook (5 -> {RevertedMaxHp}).", 2);
		}, active, failed);

		Apply("CookTipText", delegate
		{
			MethodInfo? getRawText = typeof(LocTable).GetMethod(
				"GetRawText",
				BindingFlags.Instance | BindingFlags.Public,
				null,
				new[] { typeof(string) },
				null)
				?? throw new MissingMethodException("LocTable.GetRawText(string) was not found");

			harmony.Patch(getRawText,
				null,
				new HarmonyMethod(typeof(RevertPatches), nameof(RevertPatches.LocRawTextPostfix)));

			Log.Info($"[MeatCleaverRevert] Patched static_hover_tips:{RevertPatches.CookTipKey}: hard-coded 5 -> {RevertedMaxHp} (relic tooltip + Compendium).", 2);
		}, active, failed);

		Apply("CookRuntimeCheck", delegate
		{
			MethodInfo? onSelect = typeof(CookRestSiteOption).GetMethod(
				"OnSelect",
				BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
				null,
				Type.EmptyTypes,
				null)
				?? throw new MissingMethodException("CookRestSiteOption.OnSelect was not found");

			harmony.Patch(onSelect,
				new HarmonyMethod(typeof(RevertPatches), nameof(RevertPatches.OnSelectPrefix)),
				new HarmonyMethod(typeof(RevertPatches), nameof(RevertPatches.OnSelectPostfix)));

			Log.Info($"[MeatCleaverRevert] Installed Cook runtime verification (logs the actual Max HP delta once).", 2);
		}, active, failed);

		if (failed.Count == 0)
		{
			Log.Info($"[MeatCleaverRevert] Active: {active.Count}/{LayerCount} layers ({string.Join(", ", active)}). Cook = remove 2 cards, gain {RevertedMaxHp} Max HP.", 2);
		}
		else
		{
			Log.Error($"[MeatCleaverRevert] Partially active: {active.Count}/{LayerCount} layers ({string.Join(", ", active)}); failed: {string.Join(", ", failed)}.", 2);
		}
	}

	private static void Apply(string name, Action install, List<string> active, List<string> failed)
	{
		try
		{
			install();
			active.Add(name);
		}
		catch (Exception ex)
		{
			failed.Add(name);
			Log.Error($"[MeatCleaverRevert] Could not install '{name}': {ex.GetType().Name}: {ex.Message}", 2);
		}
	}

	private static Type? FindCookStateMachine()
	{
		Type optionType = typeof(CookRestSiteOption);
		foreach (Type nested in optionType.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic))
		{
			if (nested.Name.StartsWith("<OnSelect>d__", StringComparison.Ordinal) &&
				nested.GetMethod("MoveNext", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) != null)
			{
				return nested;
			}
		}
		return null;
	}
}
