using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace DeepDungeon.Fsd.Dalamud;

internal sealed class Service
{
	internal const uint ActionStatus_Ready = 0u;

	internal static readonly uint[] Available_GetActinoInRangeOrLoSStatus = new uint[2] { 0u, 565u };

	internal const uint Item_OrthosPotion = 38944u;

	internal const uint Item_PilgrimsPotion = 47102u;

	internal const uint Item_SustainingPotion = 20309u;

	internal const uint Item_EmpyreanPotion = 23163u;

	[PluginService]
	internal static ISigScanner Scanner { get; private set; } = null;

	[PluginService]
	internal static IClientState ClientState { get; private set; } = null;

	[PluginService]
	internal static IPlayerState PlayerState { get; private set; } = null;

	[PluginService]
	internal static IObjectTable GameObjects { get; private set; } = null;

	[PluginService]
	internal static IPluginLog Log { get; private set; } = null;

	[PluginService]
	internal static IChatGui Chat { get; private set; } = null;

	[PluginService]
	internal static IGameGui GameGui { get; private set; } = null;

	[PluginService]
	internal static IGameInteropProvider GameInteropProvider { get; private set; } = null;

	[PluginService]
	internal static ICondition Condition { get; private set; } = null;

	[PluginService]
	internal static IPartyList PartyList { get; private set; } = null;

    [PluginService]
    internal static IAetheryteList Aetherytes { get; private set; } = null;

	[PluginService]
	internal static ITargetManager TargetManager { get; private set; } = null;

	[PluginService]
	internal static IDataManager DataManager { get; private set; } = null;

	[PluginService]
	internal static ITextureProvider TextureProvider { get; private set; } = null;

	[PluginService]
	internal static IDutyState DutyState { get; private set; } = null;

	[PluginService]
	internal static IFramework Framework { get; private set; } = null;

	[PluginService]
	internal static IDalamudPluginInterface PluginInterface { get; private set; } = null;

	[PluginService]
	internal static ICommandManager CommandManager { get; private set; } = null;

	[PluginService]
	internal static IGameConfig GameConfig { get; private set; } = null;

	[PluginService]
	internal static IKeyState KeyState { get; private set; } = null;

	internal static IPlayerCharacter? LocalPlayer => GameObjects.LocalPlayer;
}
