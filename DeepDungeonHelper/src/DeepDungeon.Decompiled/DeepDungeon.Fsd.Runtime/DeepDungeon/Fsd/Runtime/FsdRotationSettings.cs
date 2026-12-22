using System;

namespace DeepDungeon.Fsd.Runtime;

public sealed class FsdRotationSettings
{
	public FsdRotationProvider Provider { get; set; } = FsdRotationProvider.Custom;

	public string CustomEnableCommand { get; set; } = string.Empty;

	public string CustomDisableCommand { get; set; } = string.Empty;

	public void NormalizeProvider()
	{
		if (!Enum.IsDefined(Provider))
		{
			Provider = FsdRotationProvider.Custom;
		}
	}

	public bool TryValidate(out string error)
	{
		if (!Enum.IsDefined(Provider))
		{
			error = "请选择自动输出插件。";
		}
		else if (Provider == FsdRotationProvider.Custom && (string.IsNullOrWhiteSpace(CustomEnableCommand) || string.IsNullOrWhiteSpace(CustomDisableCommand)))
		{
			error = "请选择自动输出插件。";
		}
		else
		{
			if (Provider != FsdRotationProvider.Custom || (IsSingleSlashCommand(CustomEnableCommand) && IsSingleSlashCommand(CustomDisableCommand)))
			{
				error = string.Empty;
				return true;
			}
			error = "自订输出需要有效的启用及关闭指令。";
		}
		return false;
	}

	public static bool IsSingleSlashCommand(string? command)
	{
		if (string.IsNullOrWhiteSpace(command))
		{
			return false;
		}
		ReadOnlySpan<char> span = MemoryExtensions.Trim(command);
		if (span.Length > 1 && span[0] == '/' && !char.IsWhiteSpace(span[1]))
		{
			return span.IndexOfAny('\r', '\n', '\0') < 0;
		}
		return false;
	}
}
