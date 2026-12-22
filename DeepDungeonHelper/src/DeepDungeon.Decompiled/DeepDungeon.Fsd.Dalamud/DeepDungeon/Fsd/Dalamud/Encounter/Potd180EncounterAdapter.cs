using BossMod;
using BossMod.Heavensward.DeepDungeon.PalaceOfTheDead.DD180Dendainsonne;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Encounter;

internal static class Potd180EncounterAdapter
{
	internal static void BeforeHints(BossModule? module)
	{
		if (module is DD180Dendainsonne module2)
		{
			DendainsonneComponentAccess.DisableManualBurst(module2);
		}
	}
}
