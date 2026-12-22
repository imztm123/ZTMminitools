using System;
using System.Text.RegularExpressions;

namespace DeepDungeon.Fsd.Core;

public static class SaveSlotUiPolicy
{
	public static bool IsBlockingMessage(string label, string? failedLabel, string? completedLabel)
	{
		if (string.IsNullOrWhiteSpace(failedLabel) || !(label == failedLabel))
		{
			if (!string.IsNullOrWhiteSpace(completedLabel))
			{
				return label == completedLabel;
			}
			return false;
		}
		return true;
	}

	public static bool TryParse(int index, string? progress, string? emptyLabel, string identity, bool enabled, out SaveSlotSnapshot slot, out string error)
	{
		slot = default;
		error = $"存档 {index + 1} 的进度文字尚未载入或无法识别。";
		if (index < 0 || string.IsNullOrWhiteSpace(progress) || string.IsNullOrWhiteSpace(emptyLabel))
		{
			return false;
		}
		progress = progress.Trim();
		bool flag = string.Equals(progress, emptyLabel.Trim(), StringComparison.Ordinal);
		int result = 0;
		if (!flag)
		{
			MatchCollection matchCollection = Regex.Matches(progress, "[0-9]+");
			if (matchCollection.Count != 1 || !int.TryParse(matchCollection[0].Value, out result))
			{
				return false;
			}
		}
		slot = new SaveSlotSnapshot(index, flag, result, progress, identity, enabled);
		error = string.Empty;
		return true;
	}
}
