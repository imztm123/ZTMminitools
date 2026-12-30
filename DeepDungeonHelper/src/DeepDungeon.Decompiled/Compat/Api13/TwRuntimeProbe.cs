#nullable enable
using System;
using Dalamud.Game.ClientState.Objects.Enums;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using FFXIVClientStructs.FFXIV.Client.Game.Network;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;

namespace DeepDungeon.Fsd.Dalamud;

// Lightweight, one-shot samples for the first TW real-client test. Only API13
// compiles the active implementation; API15 gets a no-op so shared call sites
// stay region-neutral.
internal static unsafe class TwRuntimeProbe
{
    private const string Prefix = "[DDH startup][TW-Diag] sample.";
    private static bool _frameLogged, _actorCastLogged, _mapEffectLogged, _nativeLogLogged;
    private static long _nextPassageProbeAt, _nextErrorAt;
    private static int _passageSamples;
    private static (ulong Id, int State, int Flags)? _lastPassage;

    public static void ObserveFrame(bool inDeepDungeon, ushort territory)
    {
        if (!inDeepDungeon)
            return;
        try
        {
            if (!_frameLogged)
            {
                _frameLogged = true;
                EventFramework* framework = EventFramework.Instance();
                InstanceContentDeepDungeon* dd = framework != null ? framework->GetInstanceContentDeepDungeon() : null;
                var player = Service.LocalPlayer;
                Service.Log?.Info($"{Prefix} first-dungeon-frame territory={territory} dd=0x{(nint)dd:X} dungeonId={(dd != null ? dd->DeepDungeonId : 0)} floor={(dd != null ? dd->Floor : 0)} player=0x{(player != null ? (nint)player.Address : nint.Zero):X} objects={Service.GameObjects.Length}");
            }
            if (_passageSamples < 12)
            {
                long now = Environment.TickCount64;
                if (now < _nextPassageProbeAt)
                    return;
                _nextPassageProbeAt = now + 2000;
                foreach (var gameObject in Service.GameObjects)
                {
                    if (gameObject == null || gameObject.ObjectKind != global::Dalamud.Game.ClientState.Objects.Enums.ObjectKind.EventObj || gameObject.BaseId != 2009507 || gameObject.Address == IntPtr.Zero)
                        continue;
                    EventObject* obj = (EventObject*)gameObject.Address;
                    GameObject* go = (GameObject*)gameObject.Address;
                    var sample = ((ulong)gameObject.GameObjectId, (int)go->EventState, (int)ObjectLayoutCompat.Flags(obj));
                    if (_lastPassage == sample) break;
                    _lastPassage = sample;
                    ++_passageSamples;
                    Service.Log?.Info($"{Prefix} passage-2009507 ptr=0x{(nint)obj:X} gameObjectId={gameObject.GameObjectId} eventState={go->EventState} visibility={ObjectLayoutCompat.Visibility(go)} sharedTimelineState={ObjectLayoutCompat.SharedTimelineState(obj)} arg={ObjectLayoutCompat.Arg(obj)} flags={ObjectLayoutCompat.Flags(obj)} pos=({gameObject.Position.X:F2},{gameObject.Position.Y:F2},{gameObject.Position.Z:F2})");
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            if (Environment.TickCount64 < _nextErrorAt) return;
            _nextErrorAt = Environment.TickCount64 + 30000;
            try { Service.Log?.Warning($"{Prefix} frame probe failed: {ex.Message}"); } catch { }
        }
    }

    public static void ObserveActorCast(uint entityId, ActorCastPacket* packet)
    {
        if (_actorCastLogged || packet == null)
            return;
        _actorCastLogged = true;
        try
        {
            Span<ushort> p = packet->PositionInt;
            Service.Log?.Info($"{Prefix} first-actor-cast entity={entityId} action={packet->ActionId} spell={packet->SpellId} actionType={packet->ActionType} castTime={packet->CastTime:F3} target={packet->TargetEntityId} pos=({p[0]},{p[1]},{p[2]}) rotation={packet->RotationInt}");
        }
        catch (Exception ex)
        {
            try { Service.Log?.Warning($"{Prefix} actor-cast probe failed: {ex.Message}"); } catch { }
        }
    }

    public static void ObserveMapEffect(MapEffectPacket* packet)
    {
        if (_mapEffectLogged || packet == null)
            return;
        _mapEffectLogged = true;
        try
        {
            Service.Log?.Info($"{Prefix} first-map-effect ptr=0x{(nint)packet:X} index={packet->Index} state={packet->State} timelineIndex={packet->TimelineIndex} eventId={packet->EventId}");
        }
        catch (Exception ex)
        {
            try { Service.Log?.Warning($"{Prefix} map-effect probe failed: {ex.Message}"); } catch { }
        }
    }

    public static void ObserveLogMessage(NativeDeepDungeonLogMessage message)
    {
        if (_nativeLogLogged)
            return;
        _nativeLogLogged = true;
        try
        {
            Service.Log?.Info($"{Prefix} first-native-log id={message.Id} value1={message.Value1} value2={message.Value2} value3={message.Value3} stringBytes={message.StringBytes.Length} sequence={message.Sequence} count={message.ParameterCount}");
        }
        catch { }
    }
}
