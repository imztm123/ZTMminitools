using System.Numerics;
using Dalamud.Game.ClientState.Objects.SubKinds;
using DeepDungeon.Fsd.Dalamud.Utilities;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Coord;

public static class NativeNavigationOutput
{
	public unsafe static void Apply(DirectMovementController controller, NavigationCommand command, Vector3 position)
	{
		Vector2? correction = command.Correction;
		if (correction.HasValue)
		{
			Vector2 valueOrDefault = correction.GetValueOrDefault();
			IPlayerCharacter localPlayer = Service.LocalPlayer;
			if (localPlayer != null)
			{
				((GameObject*)localPlayer.Address)->SetPosition(valueOrDefault.X, position.Y, valueOrDefault.Y);
			}
		}
		if (command.Kind != NavigationCommandKind.Move)
		{
			controller.Release();
			return;
		}
		controller.Enabled = true;
		controller.DesiredPosition = new Vector3(command.Target.X, position.Y, command.Target.Y);
		controller.InputScale = 1f;
		controller.ClampFinalStep = false;
	}
}
