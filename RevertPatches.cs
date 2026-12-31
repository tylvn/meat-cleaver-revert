using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Reflection.Emit;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using HarmonyLib;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.RestSite;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Logging;

namespace MeatCleaverRevert;

/// <summary>
/// IL-level value replacements, localization fix and a stateless runtime guard.
///
/// Vanilla CookRestSiteOption stores _maxHpGain as a private const int = 5, so the value
/// is inlined into two call sites:
///   1. get_Description(): locString.Add("MaxHp", 5m) -> every language's {MaxHp} token.
///   2. &lt;OnSelect&gt;d__*.MoveNext(): CreatureCmd.GainMaxHp(owner.Creature, 5m).
/// Rewriting only those two constant loads (and nothing else) means:
///   * the vanilla async state machine, card-removal flow and LocString remain intact;
///   * Harmony prefix/postfix hooks in StatTheRelics, RelicLedger and TimeMachine all run
///     as usual and record the true 9 Max HP gained;
///   * no localization files are needed and no other mod's patches are skipped.
///
/// The "Cook" keyword tooltip (static_hover_tips:COOK.description, shown on the Meat Cleaver
/// relic, in hover tips and in the Compendium) is a separate hard-coded string that still
/// says "5" in 15 of the 17 languages, so it is rewritten at lookup time as well.
/// </summary>
public static class RevertPatches
{
	internal const string CookTipKey = "COOK.description";
	private const string StaticHoverTipsTable = "static_hover_tips";

	private static bool _descriptionTranspilerVerified;
	private static bool _cookTranspilerVerified;
	private static bool _guardVerified;
	private static bool _tipVerified;
	private static bool _cookRuntimeVerified;

	private static readonly FieldInfo? TableNameField =
		typeof(LocTable).GetField("_name", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

	private static readonly PropertyInfo? OwnerProperty =
		typeof(RestSiteOption).GetProperty("Owner", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

	/// <summary>
	/// Last-chance enforcement after the original Description getter returns: sets the
	/// {MaxHp} token to 9 even if another mod overwrote it. LocString.AddObj overwrites
	/// an existing key, so this is idempotent with TimeMachine's CookText.Postfix.
	/// </summary>
	public static void DescriptionPostfix(CookRestSiteOption __instance, LocString __result)
	{
		if (__result == null || !__instance.IsEnabled)
		{
			return;
		}

		__result.Add("MaxHp", ModEntry.RevertedMaxHp);
	}

	/// <summary>
	/// Replaces the integer loaded for the "MaxHp" dynamic variable in Description.
	/// </summary>
	public static IEnumerable<CodeInstruction> DescriptionTranspiler(IEnumerable<CodeInstruction> instructions)
	{
		List<CodeInstruction> codes = new List<CodeInstruction>(instructions);
		int patched = 0;

		for (int i = 0; i < codes.Count && patched == 0; i++)
		{
			if (codes[i].opcode != OpCodes.Ldstr || !(codes[i].operand is string key) || key != "MaxHp")
			{
				continue;
			}

			for (int j = i + 1; j <= Math.Min(i + 4, codes.Count - 2); j++)
			{
				if (IsDecimalFromIntCtor(codes[j]) && j > 0 && IsIntConstant(codes[j - 1]))
				{
					codes[j - 1] = WithReplacedConstant(codes[j - 1], ModEntry.RevertedMaxHp);
					patched++;
					break;
				}
			}
		}

		if (patched > 0)
		{
			_descriptionTranspilerVerified = true;
			Log.Info("[MeatCleaverRevert] Description IL patched: {MaxHp} constant -> 9.", 2);
		}
		else
		{
			Log.Warn("[MeatCleaverRevert] Description IL pattern not matched; relying on DescriptionPostfix.", 2);
		}

		return codes;
	}

	/// <summary>
	/// Replaces the integer loaded right before CreatureCmd.GainMaxHp in the async
	/// OnSelect state machine's MoveNext.
	/// </summary>
	public static IEnumerable<CodeInstruction> CookMoveNextTranspiler(IEnumerable<CodeInstruction> instructions)
	{
		List<CodeInstruction> codes = new List<CodeInstruction>(instructions);
		int patched = 0;

		for (int i = 0; i < codes.Count; i++)
		{
			if (codes[i].opcode != OpCodes.Call ||
				codes[i].operand is not MethodInfo target ||
				target.DeclaringType != typeof(CreatureCmd) ||
				target.Name != "GainMaxHp")
			{
				continue;
			}

			int start = Math.Max(0, i - 4);
			for (int j = i - 1; j >= start; j--)
			{
				if (!IsDecimalFromIntCtor(codes[j]))
				{
					continue;
				}

				if (j > 0 && IsIntConstant(codes[j - 1]))
				{
					codes[j - 1] = WithReplacedConstant(codes[j - 1], ModEntry.RevertedMaxHp);
					patched++;
				}
				break;
			}
		}

		if (patched > 0)
		{
			_cookTranspilerVerified = true;
			Log.Info($"[MeatCleaverRevert] Cook IL patched: {patched} GainMaxHp constant(s) -> {ModEntry.RevertedMaxHp}.", 2);
		}
		else
		{
			Log.Warn("[MeatCleaverRevert] Cook IL pattern not matched; relying on GainMaxHp runtime guard.", 2);
		}

		return codes;
	}

	/// <summary>
	/// Stateless last-chance guard: only when a vanilla 5 Max HP gain originates from
	/// CookRestSiteOption's async state machine, change the amount to 9 before the
	/// original CreatureCmd.GainMaxHp runs. All other callers are untouched.
	/// </summary>
	public static bool GainMaxHpPrefix(ref decimal amount)
	{
		if (amount != ModEntry.VanillaMaxHp)
		{
			return true;
		}

		try
		{
			StackTrace trace = new StackTrace(fNeedFileInfo: false);
			int frames = Math.Min(trace.FrameCount, 16);
			for (int i = 0; i < frames; i++)
			{
				string? declaringType = trace.GetFrame(i)?.GetMethod()?.DeclaringType?.FullName;
				if (declaringType != null && declaringType.Contains("CookRestSiteOption", StringComparison.Ordinal))
				{
					amount = ModEntry.RevertedMaxHp;
					if (!_guardVerified)
					{
						_guardVerified = true;
						Log.Info($"[MeatCleaverRevert] Runtime guard active: Cook Max HP gain 5 -> {ModEntry.RevertedMaxHp}.", 2);
					}
					break;
				}
			}
		}
		catch (Exception ex)
		{
			Log.Warn($"[MeatCleaverRevert] Runtime guard skipped: {ex.GetType().Name}: {ex.Message}", 2);
		}

		return true;
	}

	/// <summary>
	/// Rewrites the static "Cook" keyword hover tip / Compendium entry
	/// (static_hover_tips:COOK.description), which hard-codes the Max HP number instead of
	/// using the {MaxHp} placeholder used by the Rest Site option description.
	/// </summary>
	public static void LocRawTextPostfix(LocTable __instance, string key, ref string __result)
	{
		if (__result == null || key != CookTipKey)
		{
			return;
		}

		try
		{
			string? tableName = TableNameField?.GetValue(__instance) as string;
			if (tableName != null && tableName != StaticHoverTipsTable)
			{
				return;
			}

			string rewritten = RewriteCookTip(__result);
			if (rewritten != __result)
			{
				__result = rewritten;
				if (!_tipVerified)
				{
					_tipVerified = true;
					Log.Info($"[MeatCleaverRevert] Cook hover tip text patched: 5 -> {ModEntry.RevertedMaxHp}.", 2);
				}
			}
		}
		catch (Exception ex)
		{
			Log.Warn($"[MeatCleaverRevert] Cook hover tip patch skipped: {ex.GetType().Name}: {ex.Message}", 2);
		}
	}

	internal static string RewriteCookTip(string text)
	{
		if (text.Contains("[green]5[/green]", StringComparison.Ordinal))
		{
			return text.Replace("[green]5[/green]", $"[green]{ModEntry.RevertedMaxHp}[/green]", StringComparison.Ordinal);
		}

		// Some locales (ara, ind) already ship the reverted number; anything else that
		// still carries a standalone "5" is the Max HP amount (the card count is always 2).
		if (!text.Contains("9", StringComparison.Ordinal))
		{
			return Regex.Replace(text, @"(?<![0-9])5(?![0-9])", ModEntry.RevertedMaxHp.ToString());
		}

		return text;
	}

	/// <summary>
	/// Observes a Cook selection and records the real Max HP delta once, so the game log
	/// proves the reverted value is what actually reached the creature.
	/// </summary>
	public static void OnSelectPrefix(CookRestSiteOption __instance, ref int __state)
	{
		__state = -1;
		try
		{
			__state = GetMaxHp(__instance);
		}
		catch
		{
			__state = -1;
		}
	}

	public static void OnSelectPostfix(CookRestSiteOption __instance, Task<bool> __result, int __state)
	{
		if (__result == null || __state < 0 || _cookRuntimeVerified)
		{
			return;
		}

		__result.ContinueWith(task =>
		{
			try
			{
				if (task.Status != TaskStatus.RanToCompletion || !task.Result)
				{
					return;
				}

				int delta = GetMaxHp(__instance) - __state;
				if (delta == ModEntry.RevertedMaxHp)
				{
					_cookRuntimeVerified = true;
					Log.Info($"[MeatCleaverRevert] Cook verified at runtime: Max HP {__state} -> {__state + delta} (+{delta}).", 2);
				}
				else if (delta > 0)
				{
					_cookRuntimeVerified = true;
					Log.Warn($"[MeatCleaverRevert] Cook gained +{delta} Max HP instead of +{ModEntry.RevertedMaxHp}.", 2);
				}
			}
			catch
			{
				// Diagnostics only; never interfere with the Cook flow.
			}
		});
	}

	private static int GetMaxHp(CookRestSiteOption option)
	{
		Player? owner = OwnerProperty?.GetValue(option) as Player;
		return owner?.Creature?.MaxHp ?? -1;
	}

	private static CodeInstruction WithReplacedConstant(CodeInstruction original, int value)
	{
		CodeInstruction replacement = new CodeInstruction(OpCodes.Ldc_I4, value);
		replacement.labels.AddRange(original.labels);
		replacement.blocks.AddRange(original.blocks);
		return replacement;
	}

	private static bool IsIntConstant(CodeInstruction instruction)
	{
		OpCode op = instruction.opcode;
		return op == OpCodes.Ldc_I4 || op == OpCodes.Ldc_I4_S || op == OpCodes.Ldc_I4_M1 ||
			(op.Value >= OpCodes.Ldc_I4_0.Value && op.Value <= OpCodes.Ldc_I4_8.Value);
	}

	private static bool IsDecimalFromIntCtor(CodeInstruction instruction)
	{
		if (instruction.opcode != OpCodes.Newobj || instruction.operand is not ConstructorInfo ctor)
		{
			return false;
		}

		if (ctor.DeclaringType != typeof(decimal))
		{
			return false;
		}

		ParameterInfo[] parameters = ctor.GetParameters();
		return parameters.Length == 1 && parameters[0].ParameterType == typeof(int);
	}

	internal static string GetStatus()
	{
		return $"DescriptionTranspiler={_descriptionTranspilerVerified}, CookTranspiler={_cookTranspilerVerified}, Guard={_guardVerified}, TipText={_tipVerified}, CookRuntime={_cookRuntimeVerified}";
	}
}
