#nullable enable
using System;
using System.Numerics;
using BossMod;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using DeepDungeon.Fsd.Dalamud.Coord;
using DeepDungeon.Fsd.Dalamud.Encounter;
using DeepDungeon.Fsd.Dalamud.Movement;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using DeepDungeon.Fsd.Runtime;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud;

// Manual play owns no run, targets, combat controller, inventory or duty actions.
// Only the active, in-combat boss module may supply a positioning request.
internal sealed partial class FsdEngine
{
    private readonly ManualBossMovement _manualBoss = new();
    internal bool ManualEncounterActive => _manualBoss.Active;

    internal void UpdateManualBoss(IFramework framework, EncounterMechanicHost host, bool spinning)
    {
        if (IsRunActive || (!_configuration.ManualBossMovement && !_manualBoss.Active)) return;
        bool busy = spinning || _bridgeDeleteSaveFlow != null || _bridgeLeaveDutyFlow != null ||
            _dutyState == null || _dutyState.PassageOpen;
        _manualBoss.Update(framework, host, _executionLease, _currentDeepDungeonState,
            _configuration.ManualBossMovement, busy);
    }
}

internal sealed class ManualBossMovement
{
    private NavigationSurface? _navigation;
    private EncounterMechanicHost? _host;
    private FsdExecutionLease? _lease;
    private EncounterPlanningSnapshot? _frame;
    private long _revision, _retryAfter, _yieldUntil, _warnAfter;
    private bool _moving;
    internal bool Active => _host != null;

    internal static bool Eligible(in DeepDungeonStateSnapshot state, bool enabled, bool running,
        bool busy, bool alive, bool inCombat) =>
        enabled && !running && !busy && alive && inCombat && state.IsValid && state.IsInDuty &&
        state.IsInDeepDungeonTerritory && !state.IsTransitioning &&
        state.DungeonId is >= 1 and <= 4 && state.FloorKind == DeepDungeonFloorKind.Boss &&
        DeepDungeonFloorClassifier.Classify(state.DungeonId, state.Floor) == DeepDungeonFloorKind.Boss;

    internal static bool ShouldDodge(EncounterPlanningSnapshot? snapshot, bool ready, bool blocked,
        ushort territory, DateTime now, Vector3 player, BossCastWindows.Frame? window=null)
    {
        return ready && !blocked && snapshot is { BossDead: false, EncounterId: not 0, Hints: not null } s &&
            territory != 0 && territory == s.Territory && !s.UsesDutyTerrain &&
            now >= s.CapturedAt && now - s.CapturedAt <= TimeSpan.FromMilliseconds(500) &&
            float.IsFinite(player.LengthSquared()) && s.Arena.Contains(new WPos(player.X,player.Z) - s.ArenaCenter) &&
            !s.Hints.HoldMovement(now) && (s.RequiresTimedPlanning ||
            (window is {Action:31468 or 31471} && ReferenceEquals(s,window.Snapshot) &&
                BossCastWindows.Matches(3,40,s) && (window.End-now).TotalSeconds is >= -1.2 and <= 1.2));
    }

    internal void Update(IFramework framework, EncounterMechanicHost host, FsdExecutionLease lease,
        in DeepDungeonStateSnapshot state, bool enabled, bool busy)
    {
        if (!enabled && !Active) return;
        long tick = Environment.TickCount64;
        try
        {
            var player = Service.LocalPlayer;
            var flags = Service.Condition;
            if (tick < _retryAfter || !Eligible(state,enabled,false,busy,player is { IsDead:false, CurrentHp: >0 },
                flags[ConditionFlag.InCombat]) || player == null || flags[ConditionFlag.BetweenAreas] ||
                flags[ConditionFlag.BetweenAreas51] || flags[ConditionFlag.WatchingCutscene] ||
                flags[ConditionFlag.OccupiedInCutSceneEvent])
            {
                Stop();
                return;
            }
            if (Active && _revision != state.Revision) Stop();
            if (!Active)
            {
                lease.Acquire();
                _lease = lease;
                _host = host;
                _revision = state.Revision;
                if (host.IsAvailable || host.LastError != null) host.Reset();
            }
            host.UpdateMovementOnly(framework);
            if (!host.IsAvailable) { Pause(); return; }
            var snap = host.GetEncounterSnapshot();
            var now = DateTime.UtcNow;
            if (UserMovementInput.IsActive) _yieldUntil = tick + 350;
            bool ready = snap != null &&
                host.GetReadiness(snap.EncounterId, snap.BossOID, now).Kind == EncounterReadinessKind.Ready;
            if (!ShouldDodge(snap,ready,host.ManualMovementLocked || tick < _yieldUntil,
                (ushort)Service.ClientState.TerritoryType,now,player.Position,
                state.DungeonId==3 && state.Floor==40 ? host.BossWindows.Current : null))
            {
                Pause();
                return;
            }

            // Boss floors use the encounter arena, not a regular-room map. A goal at
            // our feet gives safe players no incentive to chase or approach the boss.
            _frame = snap!;
            _navigation ??= new NavigationSurface(() => null, null, () => _frame)
            {
                YieldToManualInput = true,
                BossCasts = (state.DungeonId==3 && state.Floor==40 || state.DungeonId==4 && state.Floor is 30 or 90)
                    ? host.BossWindows : null,
                DragonHeads = state.DungeonId == 3 && state.Floor == 30 ? host.DragonHeads : null
            };
            _moving = true;
            var outcome = _navigation.PositionForEncounter(snap!.EncounterId,player.Position,player.Position,0.15f);
            if (outcome == Runtime.Navigation.NavigationState.Failed) Pause();
        }
        catch (Exception ex)
        {
            Stop();
            _retryAfter = tick + 3000;
            if (tick >= _warnAfter)
            {
                _warnAfter = tick + 30000;
                Service.Log.Warning("[DDH manual boss] movement suspended: " + ex.GetType().Name);
            }
        }
    }

    private void Pause()
    {
        if (_moving) _navigation?.Cancel();
        _moving = false;
        _frame = null;
    }

    internal void Stop()
    {
        if (!Active) return;
        try { _navigation?.Dispose(); }
        finally
        {
            _navigation = null;
            _frame = null;
            _moving = false;
            _yieldUntil = 0;
            var host = _host;
            _host = null;
            try { host?.Reset(); }
            finally { _lease?.Release(); _lease = null; }
        }
    }
}
