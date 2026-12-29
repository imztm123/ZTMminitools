using System;
using Dalamud.Game.DutyState;
using Dalamud.Plugin.Services;

namespace DeepDungeon.Fsd.Dalamud;

internal static class DutyEvents
{
    private static Action<IDutyStateEventArgs>? _completed;
    private static Action<IDutyStateEventArgs>? _wiped;
    private static bool _attached;

    public static event Action<IDutyStateEventArgs>? Completed
    {
        add { Attach(); _completed += value; }
        remove => _completed -= value;
    }

    public static event Action<IDutyStateEventArgs>? Wiped
    {
        add { Attach(); _wiped += value; }
        remove => _wiped -= value;
    }

    private static void Attach()
    {
        if (_attached)
            return;
        _attached = true;
        Service.DutyState.DutyCompleted += args => _completed?.Invoke(args);
        Service.DutyState.DutyWiped += args => _wiped?.Invoke(args);
    }
}
