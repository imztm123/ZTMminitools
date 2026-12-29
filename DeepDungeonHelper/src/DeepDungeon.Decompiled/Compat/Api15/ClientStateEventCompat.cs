using System;
using Dalamud.Plugin.Services;

namespace DeepDungeon.Fsd.Dalamud;

internal static class ClientStateEventCompat
{
    public static void SubscribeTerritoryChanged(IClientState state, Action<uint> handler)
        => state.TerritoryChanged += handler;

    public static void UnsubscribeTerritoryChanged(IClientState state, Action<uint> handler)
        => state.TerritoryChanged -= handler;
}
