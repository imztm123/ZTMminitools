// API13 DutyState uses EventHandler<ushort>; API15 uses IDutyStateEventArgs/delegates.
// This bridge keeps DDH's duty-completion/wipe safety logic on the same event model.
#nullable enable
using System;
using Dalamud.Plugin.Services;

namespace Dalamud.Plugin.Services
{
    // API13 has no IDutyStateEventArgs. Only the fields read by DDH are provided.
    // API13's ushort event argument is the territory type id.
    public sealed class IDutyStateEventArgs
    {
        public DutyTerritoryType TerritoryType { get; }
        public DutyContentsFinderCondition ContentFinderCondition { get; }
        public uint EventHandlerId { get; }

        public IDutyStateEventArgs(ushort territoryType)
        {
            TerritoryType = new DutyTerritoryType(territoryType);
            ContentFinderCondition = default;
            EventHandlerId = 0;
        }
    }

    public readonly record struct DutyTerritoryType(uint RowId);
    public readonly record struct DutyContentsFinderCondition(uint RowId);
}

namespace DeepDungeon.Fsd.Dalamud
{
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
            Service.DutyState.DutyCompleted += (_, territory) => _completed?.Invoke(new IDutyStateEventArgs(territory));
            Service.DutyState.DutyWiped += (_, territory) => _wiped?.Invoke(new IDutyStateEventArgs(territory));
        }
    }
}
