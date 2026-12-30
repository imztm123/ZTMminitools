using System;
using System.Collections.Generic;
using Dalamud.Plugin.Services;

namespace DeepDungeon.Fsd.Dalamud;

internal static class ClientStateEventCompat
{
    private static readonly Dictionary<Action<uint>, Action<ushort>> Wrappers = new();

    public static void SubscribeTerritoryChanged(IClientState state, Action<uint> handler)
    {
        Action<ushort> wrapper = territory => handler(territory);
        Wrappers[handler] = wrapper;
        state.TerritoryChanged += wrapper;
    }

    public static void UnsubscribeTerritoryChanged(IClientState state, Action<uint> handler)
    {
        if (Wrappers.Remove(handler, out Action<ushort>? wrapper))
            state.TerritoryChanged -= wrapper;
    }
}
