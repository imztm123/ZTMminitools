using System;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using DeepDungeon.Fsd.Runtime;
using DeepDungeon.SmartDiveTp;
using FFXIVClientStructs.FFXIV.Application.Network;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.System.Framework;
using FFXIVClientStructs.FFXIV.Common.Component.BGCollision;

namespace DeepDungeon.Fsd.Dalamud;

/// <summary>
/// DDH host adapter for the extracted XTP smart dive teleport.
/// API15 (CN/Global) and API13 (TW, via ZoneSendPacketCompat) implementation.
/// </summary>
internal sealed unsafe class DdhSmartDiveTpEnvironment : ISmartDiveTpEnvironment
{
    private const int ZoneClientOffsetInNetworkModule = 2672;
    private readonly FsdSettings _settings;
    private bool _flyDiveResolved;
    private IntPtr _flyDivePointer;

    internal DdhSmartDiveTpEnvironment(FsdSettings settings)
    {
        _settings = settings;
    }

    internal SmartDiveUserMessage? LastUserMessage { get; private set; }
    internal string? LastDetail { get; private set; }

    public bool IsOnFrameworkThread => Service.Framework.IsInFrameworkUpdateThread;

    public bool TryGetLocalPlayer(out SmartDivePlayerState player)
    {
        var localPlayer = Service.LocalPlayer;
        if (localPlayer == null)
        {
            player = default;
            return false;
        }

        player = new SmartDivePlayerState(
            localPlayer.Position,
            localPlayer.Rotation,
            Service.Condition[ConditionFlag.Mounted],
            Service.Condition[ConditionFlag.InFlight],
            Service.Condition[ConditionFlag.Diving]);
        return true;
    }

    public bool AllowTeleport(in SmartDivePlayerState player, Vector3 target, out string? denialReason)
    {
        if (!IsOverworldAllowed(out denialReason))
        {
            return false;
        }

        if (_settings.SmartDiveTpBlockInCombat && Service.Condition[ConditionFlag.InCombat])
        {
            denialReason = L10n.Text(
                "战斗中已禁用智能潜水TP；可在「移动辅助」中关闭战斗保护。",
                "Smart Dive TP is disabled in combat; turn off combat protection under Movement.");
            return false;
        }

        denialReason = null;
        return true;
    }

    internal bool IsOverworldAllowed(out string? denialReason)
    {
        if (!Service.ClientState.IsLoggedIn)
        {
            denialReason = L10n.Text("当前未登录。", "Not logged in.");
            return false;
        }

        if (Service.ClientState.TerritoryType == 0)
        {
            denialReason = L10n.Text("尚未进入有效地图。", "No active territory.");
            return false;
        }

        if (Service.DutyState.IsDutyStarted
            || Service.Condition[ConditionFlag.BoundByDuty]
            || Service.Condition[ConditionFlag.BoundByDuty56])
        {
            denialReason = L10n.Text(
                "智能潜水TP仅野外可用：当前在副本、任务或深层迷宫内。",
                "Smart Dive TP is overworld-only: currently in a duty, quest duty, or deep dungeon.");
            return false;
        }

        if (DeepDungeonHelper.IsInDeepDungeon())
        {
            denialReason = L10n.Text(
                "智能潜水TP仅野外可用：当前在深层迷宫内。",
                "Smart Dive TP is overworld-only: currently inside a deep dungeon.");
            return false;
        }

        if (Service.Condition[ConditionFlag.BetweenAreas]
            || Service.Condition[ConditionFlag.BetweenAreas51])
        {
            denialReason = L10n.Text("正在切换地图，稍后再试。", "Changing zones; try again shortly.");
            return false;
        }

        if (Service.Condition[ConditionFlag.OccupiedInCutSceneEvent]
            || Service.Condition[ConditionFlag.WatchingCutscene]
            || Service.Condition[ConditionFlag.WatchingCutscene78])
        {
            denialReason = L10n.Text("剧情或过场中不可使用。", "Unavailable during cutscenes.");
            return false;
        }

        denialReason = null;
        return true;
    }

    public bool TryFindFloorBelow(Vector3 origin, float maxDistance, out Vector3 floor)
    {
        floor = default;
        try
        {
            return IsFinite(origin)
                && CastDown(origin, 0.35f, maxDistance, out RaycastHit hit)
                && TryStandOn(origin, hit, out floor);
        }
        catch (Exception ex)
        {
            Log(SmartDiveLogLevel.Warning, "[SmartDiveTP] Ground probe failed: " + ex.Message);
            return false;
        }
    }

    public void SetFlyDiveCoordinates(Vector3 position)
    {
        try
        {
            IntPtr pointer = GetFlyDivePointer();
            if (pointer == IntPtr.Zero)
            {
                Log(SmartDiveLogLevel.Error, "[SmartDiveTP] Fly/dive coordinate pointer scan failed; cannot drop to ground.");
                return;
            }

            byte* bytes = (byte*)pointer;
            *(float*)(bytes + 16) = position.X;
            *(float*)(bytes + 20) = position.Y;
            *(float*)(bytes + 24) = position.Z;
        }
        catch (Exception ex)
        {
            Log(SmartDiveLogLevel.Error, "[SmartDiveTP] Failed to write fly/dive coordinates: " + ex.Message);
        }
    }

    public void TeleportBySetPosition(Vector3 target)
    {
        if (Service.Condition[ConditionFlag.InFlight] || Service.Condition[ConditionFlag.Diving])
        {
            SetFlyDiveCoordinates(target);
            return;
        }

        try
        {
            var localPlayer = Service.LocalPlayer;
            if (localPlayer != null && localPlayer.Address != 0)
            {
                ((GameObject*)localPlayer.Address)->SetPosition(target.X, target.Y, target.Z);
            }
        }
        catch (Exception ex)
        {
            Log(SmartDiveLogLevel.Error, "[SmartDiveTP] Normal teleport fallback failed: " + ex.Message);
        }
    }

    public void RequestDismount()
    {
        if (Service.Condition[ConditionFlag.Mounted])
        {
            try
            {
                Service.CommandManager.ProcessCommand("/mount");
            }
            catch (Exception ex)
            {
                Log(SmartDiveLogLevel.Warning, "[SmartDiveTP] Dismount command failed: " + ex.Message);
            }
        }
    }

    public void ScheduleOnFrameworkThread(TimeSpan delay, Action action)
    {
        if (delay <= TimeSpan.Zero)
        {
            _ = Service.Framework.RunOnFrameworkThread(action);
        }
        else
        {
            _ = Service.Framework.RunOnTick(action, delay);
        }
    }

    public int ScanOpcode(string signature)
    {
        try
        {
            nint address = Service.Scanner.ScanText(signature);
            return SmartDiveTpSignatures.ReadOpcode((IntPtr)address);
        }
        catch (Exception ex)
        {
            Log(SmartDiveLogLevel.Warning, "[SmartDiveTP] Opcode signature scan failed: " + ex.Message);
            return 0;
        }
    }

    public bool TrySendPacket(byte[] packet, out string? error)
    {
        if (packet.Length == 0)
        {
            error = "empty packet";
            return false;
        }

        try
        {
            Framework* framework = Framework.Instance();
            if (framework == null
                || framework->NetworkModuleProxy == null
                || framework->NetworkModuleProxy->NetworkModule == null)
            {
                error = "network module unavailable";
                return false;
            }

            // XTP 7.0.0.29 reads the ZoneClient pointer at NetworkModule + 2672.
            byte* networkModule = (byte*)framework->NetworkModuleProxy->NetworkModule;
#if DDH_TW
            nint zoneClient = (nint)(*(byte**)(networkModule + ZoneClientOffsetInNetworkModule));
            if (zoneClient == nint.Zero)
            {
                error = "ZoneClient unavailable";
                return false;
            }
            return ZoneSendPacketCompat.TrySend(zoneClient, packet, out error);
#else
            ZoneClient* zoneClient = *(ZoneClient**)(networkModule + ZoneClientOffsetInNetworkModule);
            if (zoneClient == null)
            {
                error = "ZoneClient unavailable";
                return false;
            }

            bool sent;
            fixed (byte* payload = packet)
            {
                sent = zoneClient->SendPacket((nint)payload, 0u, 0u, false);
            }

            if (!sent)
            {
                error = "ZoneClient.SendPacket returned false";
            }
            else
            {
                error = null;
            }

            return sent;
#endif
        }
        catch (Exception ex)
        {
            error = ex.GetType().Name + ": " + ex.Message;
            return false;
        }
    }

    public void NotifyUser(SmartDiveUserMessage message, string? detail = null)
    {
        LastUserMessage = message;
        LastDetail = detail;
        switch (message)
        {
            case SmartDiveUserMessage.GroundingFirst:
                Service.Chat.Print(L10n.Text("[智能潜水TP] 先落回地面并下坐骑…", "[SmartDiveTP] Returning to ground / dismounting first..."));
                break;
            case SmartDiveUserMessage.StillMountedAfterDelay:
                Service.Chat.PrintError(L10n.Text("[智能潜水TP] 还没下坐骑，请手动下坐骑后再试。", "[SmartDiveTP] Still mounted; dismount manually and retry."));
                break;
            case SmartDiveUserMessage.PacketSendFailed:
                Service.Chat.PrintError(L10n.Text("[智能潜水TP] 发送失败：", "[SmartDiveTP] Send failed: ") + (detail ?? "unknown"));
                break;
            case SmartDiveUserMessage.OpcodeUnavailable:
                Service.Chat.PrintError(L10n.Text("[智能潜水TP] 未找到数据包特征码，当前客户端版本可能不匹配。", "[SmartDiveTP] Packet opcode signature not found for this client build."));
                break;
            case SmartDiveUserMessage.TeleportBlocked:
                Service.Chat.PrintError(L10n.Text("[智能潜水TP] ", "[SmartDiveTP] ") + (detail ?? L10n.Text("当前状态禁止传送。", "Teleport blocked in current state.")));
                break;
        }
    }

    public void Log(SmartDiveLogLevel level, string message)
    {
        switch (level)
        {
            case SmartDiveLogLevel.Debug:
                Service.Log.Debug(message);
                break;
            case SmartDiveLogLevel.Warning:
                Service.Log.Warning(message);
                break;
            default:
                Service.Log.Error(message);
                break;
        }
    }

    private IntPtr GetFlyDivePointer()
    {
        if (_flyDiveResolved)
        {
            return _flyDivePointer;
        }

        _flyDiveResolved = true;
        try
        {
            nint address = Service.Scanner.ScanText(SmartDiveTpSignatures.FlyDive);
            _flyDivePointer = SmartDiveTpSignatures.ResolveFlyDivePointer((IntPtr)address);
        }
        catch (Exception ex)
        {
            _flyDivePointer = IntPtr.Zero;
            Log(SmartDiveLogLevel.Warning, "[SmartDiveTP] Fly/dive signature scan failed: " + ex.Message);
        }

        return _flyDivePointer;
    }

    private static bool CastDown(Vector3 reference, float rise, float drop, out RaycastHit hit)
    {
        return BGCollisionModule.RaycastMaterialFilter(
            reference + rise * Vector3.UnitY,
            -Vector3.UnitY,
            out hit,
            rise + drop);
    }

    private static bool TryStandOn(Vector3 reference, RaycastHit hit, out Vector3 position)
    {
        position = default;
        Vector3 candidate = reference;
        candidate.Y = hit.Point.Y;
        if (!IsFinite(hit.Point) || !IsFloorNormal(hit.Normal) || !HasHeadroom(candidate))
        {
            return false;
        }

        Vector3[] directions =
        {
            Vector3.UnitX,
            -Vector3.UnitX,
            Vector3.UnitZ,
            -Vector3.UnitZ
        };
        int supported = 0;
        foreach (Vector3 direction in directions)
        {
            if (CastDown(candidate + direction * 0.3f, 0.35f, 0.35f, out RaycastHit sideHit)
                && IsFinite(sideHit.Point)
                && MathF.Abs(sideHit.Point.Y - candidate.Y) <= 0.35f
                && IsFloorNormal(sideHit.Normal))
            {
                supported++;
            }
        }

        if (supported < 3)
        {
            return false;
        }

        position = candidate;
        return true;
    }

    private static bool IsFloorNormal(Vector3 normal)
    {
        return normal == Vector3.Zero
            || (IsFinite(normal) && normal.Y >= 0.7f * normal.Length());
    }

    private static bool HasHeadroom(Vector3 center)
    {
        return !BGCollisionModule.RaycastMaterialFilter(
            center + 0.1f * Vector3.UnitY,
            Vector3.UnitY,
            out RaycastHit _,
            1.6999999f);
    }

    private static bool IsFinite(Vector3 point)
    {
        return float.IsFinite(point.X) && float.IsFinite(point.Y) && float.IsFinite(point.Z);
    }
}
