using Dalamud.Game.ClientState.Objects.Types;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Combat;

internal readonly record struct CombatTargetChoice(IBattleChara? Target, string Source, bool HoldFire = false);
