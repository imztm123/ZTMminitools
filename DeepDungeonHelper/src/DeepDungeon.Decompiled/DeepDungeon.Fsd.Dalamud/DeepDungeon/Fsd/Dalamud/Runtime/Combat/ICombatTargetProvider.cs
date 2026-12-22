namespace DeepDungeon.Fsd.Dalamud.Runtime.Combat;

internal interface ICombatTargetProvider
{
	bool TrySelect(in CombatTargetRequest request, out CombatTargetChoice choice);
}
