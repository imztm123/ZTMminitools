// Deep Dungeon Helper modification notice:
// Native movement output with endpoint correction layer and repeat guards.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
#nullable disable warnings
using System.Numerics;
using Dalamud.Game.ClientState.Objects.SubKinds;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Utilities;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Coord;

public static class NativeNavigationOutput
{
	public static bool MustAbortForRejectedCorrection(NavigationCorrectionDecision decision, bool hasActiveRegion)
	{
		return decision == NavigationCorrectionDecision.CrossLayerRejected
			|| (decision == NavigationCorrectionDecision.RepeatedEndpointRejected && hasActiveRegion);
	}

	public unsafe static NavigationCorrectionDecision Apply(DirectMovementController controller, NavigationCommand command, Vector3 position, NavigationCorrectionGuard? correctionGuard = null, long planId = 0L, float? correctionTargetY = null, bool hasActiveRegion = false)
	{
		NavigationCorrectionDecision result = NavigationCorrectionDecision.Allow;
		Vector2? correction = command.Correction;
		if (correction.HasValue)
		{
			Vector2 valueOrDefault = correction.GetValueOrDefault();
			float targetY = correctionTargetY ?? position.Y;
			NavigationCorrectionDecision decision = correctionGuard != null
				? correctionGuard.Evaluate(planId, valueOrDefault, position.Y, targetY)
				: (NavigationBridgeSafety.IsCorrectionLayerAllowed(position.Y, targetY)
					? NavigationCorrectionDecision.Allow
					: NavigationCorrectionDecision.CrossLayerRejected);
			if (MustAbortForRejectedCorrection(decision, hasActiveRegion))
			{
				controller.Release();
				return decision;
			}
			result = decision;
			if (decision == NavigationCorrectionDecision.Allow)
			{
				IPlayerCharacter localPlayer = Service.LocalPlayer;
				if (localPlayer != null)
				{
					((GameObject*)localPlayer.Address)->SetPosition(valueOrDefault.X, position.Y, valueOrDefault.Y);
				}
			}
		}
		if (command.Kind != NavigationCommandKind.Move)
		{
			controller.Release();
			return result;
		}
		controller.Enabled = true;
		controller.DesiredPosition = new Vector3(command.Target.X, position.Y, command.Target.Y);
		controller.InputScale = 1f;
		controller.ClampFinalStep = false;
		return result;
	}
}
