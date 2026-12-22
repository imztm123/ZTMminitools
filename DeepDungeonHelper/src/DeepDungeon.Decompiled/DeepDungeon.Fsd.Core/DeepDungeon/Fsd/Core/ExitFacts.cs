namespace DeepDungeon.Fsd.Core;

public readonly record struct ExitFacts(bool Transitioning, bool InDuty, bool AtEntrance, bool RestExitPresent, bool InCombat, ExitUiKind Ui, bool DutyExitPresent = false);
