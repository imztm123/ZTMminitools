using System.Collections.Generic;
using Lumina.Excel.Sheets;

namespace DeepDungeon.Fsd.Dalamud;

internal static class FsdSkillCatalog
{
	private static readonly Dictionary<uint, FsdSkillInfo> Cache = new Dictionary<uint, FsdSkillInfo>();

	public static FsdSkillInfo GetOrRegister(uint actionId)
	{
		if (Cache.TryGetValue(actionId, out var value))
		{
			return value;
		}
		Action? action = Service.DataManager.GetExcelSheet<Action>()?.GetRow(actionId);
		if (!action.HasValue)
		{
			return default;
		}
		ClassJob? valueNullable = action.Value.ClassJob.ValueNullable;
		FsdSkillInfo fsdSkillInfo = new FsdSkillInfo(action.Value.Name.ToString(), NormalizeRange(action.Value.Range, valueNullable.HasValue ? new int?(valueNullable.Value.Role) : ((int?)null)), (int)action.Value.EffectRange, IsValid: true);
		Cache[actionId] = fsdSkillInfo;
		return fsdSkillInfo;
	}

	internal static float NormalizeRange(float rawRange, int? classJobRole)
	{
		if (rawRange >= 0f)
		{
			return rawRange;
		}
		bool flag;
		if (classJobRole.HasValue)
		{
			int valueOrDefault = classJobRole.GetValueOrDefault();
			if ((uint)(valueOrDefault - 3) <= 1u)
			{
				flag = true;
				goto IL_0027;
			}
		}
		flag = false;
		goto IL_0027;
		IL_0027:
		if (!flag)
		{
			return 3f;
		}
		return 25f;
	}
}
