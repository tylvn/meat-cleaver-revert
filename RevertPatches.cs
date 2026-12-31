using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.RestSite;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Logging;

namespace MeatCleaverRevert;

/// <summary>
/// IL-level value replacements plus a stateless runtime guard.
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
/// </summary>
public static class RevertPatches
{
	private static bool _descriptionTranspilerVerified;
	private static bool _cookTranspilerVerified;
	private static bool _guardVerified;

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
					codes[j - 1] = new CodeInstruction(OpCodes.Ldc_I4, ModEntry.RevertedMaxHp);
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
					codes[j - 1] = new CodeInstruction(OpCodes.Ldc_I4, ModEntry.RevertedMaxHp);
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
		return $"DescriptionTranspiler={_descriptionTranspilerVerified}, CookTranspiler={_cookTranspilerVerified}, Guard={_guardVerified}";
	}
}
