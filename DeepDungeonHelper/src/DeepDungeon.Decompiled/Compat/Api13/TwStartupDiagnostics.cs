#nullable enable
using System;
using System.Linq;
using System.Reflection;
using Dalamud.Game;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using DeepDungeon.Fsd.Dalamud.Encounter;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using FFXIVClientStructs.Expansion.FFXIV.Client.Game.Control;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using OmenTools.Info.Game.Packets.Upstream;
using OmenTools.Interop.Game.Models;

namespace DeepDungeon.Fsd.Dalamud;

internal static class TwStartupDiagnostics
{
    private const string P = "[DDH startup][TW-Diag] ";

    public static void Write(FsdEngine engine, IPluginLog? log, IDataManager? data)
    {
        if (log == null)
            return;
        void Probe(string category, System.Action read)
        {
            try { read(); }
            catch (Exception ex)
            {
                try { log.Warning(P + category + " probe failed: " + ex.GetType().Name + ": " + ex.Message); } catch { }
            }
        }
        Probe("environment", () => WriteEnvironment(log, data));
        Probe("plugins", () => WriteExternalPlugins(log));
        Probe("signatures", () => WriteSignatures(log));
        Probe("mechanics", () => WriteMechanicRuntime(log, engine));
        Probe("sheets", () => WriteLumina(log, data));
    }

    private static void WriteExternalPlugins(IPluginLog log)
    {
        try
        {
            string[] names = { "Palantir", "PalacePal", "Navex", "vnavmesh" };
            var installed = Service.PluginInterface.InstalledPlugins
                .Where(p => names.Any(n => string.Equals(n, p.InternalName, StringComparison.OrdinalIgnoreCase)))
                .Select(p => $"{p.InternalName}:v{p.Version}:{(p.IsLoaded ? "loaded" : "not-loaded")}")
                .ToArray();
            bool navex = HasIpc("Navex.Nav.IsGroundReady") || HasIpc("Navex.Nav.IsReady");
            bool vnav = HasIpc("vnavmesh.Nav.IsReady") || HasIpc("vnav.Nav.IsReady");
            log.Information(P + $"external.plugins=[{string.Join(", ", installed)}] ready-channel-present (not runtime readiness): Navex={navex} vnavmesh={vnav}; Palantir required by shared start preflight");
            var db = System.IO.Path.GetFullPath(System.IO.Path.Combine(Service.PluginInterface.GetPluginConfigDirectory(), "..", "Palantir", "palantir.db"));
            log.Information(P + $"Palantir dbFilePresent={System.IO.File.Exists(db)} relative=../Palantir/palantir.db; schema not probed");
        }
        catch (Exception ex)
        {
            log.Information(P + $"external.plugins=FAIL ({ex.GetType().Name}: {ex.Message})");
        }
    }

    private static bool HasIpc(string name)
    {
        try { return Service.PluginInterface.GetIpcSubscriber<bool>(name).HasFunction; }
        catch { return false; }
    }

    private static void WriteEnvironment(IPluginLog log, IDataManager? data)
    {
        var dalamud = typeof(IDalamudPluginInterface).Assembly.GetName().Version;
        var host = typeof(FsdApplication).Assembly.GetName();
        string mechanic = FindLoadedVersion("DeepDungeon.MechanicRuntime", out var mechanicLoaded);
        string terra = FindLoadedVersion("TerraFX.Interop.Windows", out var terraLoaded);
        string language = "unknown";
        string game = "unknown";
        try { language = data != null ? data.Language.ToString() : "unknown"; } catch { }
        try { if (data != null && data.GameData.Repositories.TryGetValue("ffxiv", out var repo)) game = repo.Version; } catch { }
        log.Information(P + $"environment region=TW api={dalamud?.Major} Dalamud={dalamud} plugin={host.Name}/{host.Version} mechanicRuntime={mechanic} (loaded={mechanicLoaded}) TerraFX={terra} (loaded={terraLoaded}) gameLanguage={language} gameRepo={game}");
        log.Information(P + $"environment processArchitecture={System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture} runtime={Environment.Version} os={Environment.OSVersion.Version}");
    }

    private static string FindLoadedVersion(string name, out bool loaded)
    {
        try
        {
            Assembly? assembly = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => string.Equals(a.GetName().Name, name, StringComparison.OrdinalIgnoreCase));
            if (assembly == null)
            {
                try { assembly = Assembly.Load(name); } catch { }
            }
            loaded = assembly != null;
            return assembly?.GetName().Version?.ToString() ?? "not-loaded";
        }
        catch (Exception ex)
        {
            loaded = false;
            return "error:" + ex.GetType().Name;
        }
    }

    private static unsafe void WriteSignatures(IPluginLog log)
    {
        int pu = UpstreamOpcode.PositionUpdateOpcode;
        int pi = UpstreamOpcode.PositionUpdateInstanceOpcode;
        bool opcodeOk = pu > 0 && pi > 0 && pu != pi;
        log.Information(P + $"UpstreamOpcode={(opcodeOk ? "candidate" : "FAIL")} PositionUpdate={pu} PositionUpdateInstance={pi} source={UpstreamOpcode.ResolutionSource} detail={UpstreamOpcode.ResolutionDetail}");

        log.Information(P + "DirectMovement.enabled1=" + Scan("E8 ?? ?? ?? ?? 84 C0 75 10 38 43 3C"));
        log.Information(P + "DirectMovement.enabled2=" + Scan("E8 ?? ?? ?? ?? 84 C0 75 03 88 47 3F"));
        log.Information(P + "DirectMovement.walk=" + Scan("E8 ?? ?? ?? ?? 80 7B 3E 00 48 8D 3D"));
        log.Information(P + "DirectMovement.fly=" + Scan("E8 ?? ?? ?? ?? 0F B6 0D ?? ?? ?? ?? B8"));
        log.Information(P + "DirectMovement.gate=" + Scan("E8 ?? ?? ?? ?? 84 C0 74 09 84 DB 74 1A"));
        log.Information(P + "DirectMovement.forcedDirection=" + ScanStatic("F3 0F 11 0D ?? ?? ?? ?? 48 85 DB"));
        log.Information(P + $"DirectMovement.runtime hooksReady={Utilities.DirectMovementController.InputHooksReady} initializationFailure={Utilities.DirectMovementController.InitializationFailure ?? "none"}");

        nint instance = (nint)PlayerMoveControllerWalk.Instance();
        log.Information(P + "PlayerMoveControllerWalk.Instance=" + PlayerMoveControllerWalk.MotionState + " " + (instance != nint.Zero ? $"located/unverified (0x{instance:X})" : "unavailable (see motion state)"));
        nint targetSpeed = PlayerMoveControllerWalk.GetTargetSpeedAddressForDiagnostics();
        log.Information(P + "PlayerMoveControllerWalk.GetTargetSpeed=" + PlayerMoveControllerWalk.SpeedState + " " + (targetSpeed != nint.Zero ? $"located/unverified (0x{targetSpeed:X})" : "FAIL (using CurrentSpeed fallback)"));

        nint zone = ZoneSendPacketCompat.ResolveAddressForDiagnostics(out var zoneError);
        log.Information(P + "ZoneClient.SendPacket=" + (zone != nint.Zero ? $"located/unverified (0x{zone:X})" : $"FAIL ({zoneError ?? "not found"})"));

        nint actorCast = ActorCastPacketCompat.TryGetAddress();
        log.Information(P + "ActorCast.HandleActorCastPacket=" + (actorCast != nint.Zero ? $"located/unverified (0x{actorCast:X})" : $"FAIL ({ActorCastPacketCompat.LastError ?? "not found"})"));

        nint mapEffect = MechanicMapEffectCapture.TryResolveHookAddress(out var mapError);
        log.Information(P + "MapEffect.hook=" + (mapEffect != nint.Zero ? $"located/unverified (0x{mapEffect:X})" : $"FAIL ({mapError ?? "not found"})"));

        nint camera = CameraInputCompat.ResolveAddress();
        log.Information(P + (camera != 0 ? "Camera input candidate located, not called" : "Camera control yielded: " + CameraInputCompat.LastError));
    }

    private static string Scan(string pattern)
    {
        try
        {
            nint address = Service.Scanner.ScanText(pattern);
            return address != nint.Zero ? $"located/unverified (0x{address:X})" : "FAIL (not found)";
        }
        catch (Exception ex)
        {
            return "FAIL (" + ex.Message + ")";
        }
    }

    private static string ScanStatic(string pattern)
    {
        try
        {
            return Service.Scanner.TryGetStaticAddressFromSig(pattern, out nint address) && address != nint.Zero
                ? $"located/unverified (0x{address:X})"
                : "FAIL (not found)";
        }
        catch (Exception ex)
        {
            return "FAIL (" + ex.Message + ")";
        }
    }

    private static void WriteMechanicRuntime(IPluginLog log, FsdEngine engine)
    {
        try
        {
            var host = engine.EncounterSource as EncounterMechanicHost;
            if (host == null)
            {
                log.Information(P + "MechanicRuntime.init=FAIL (EncounterMechanicHost unavailable)");
            }
            else log.Information(P + "MechanicRuntime " + host.InputStatus);
        }
        catch (Exception ex)
        {
            log.Information(P + $"MechanicRuntime.init=FAIL ({ex.GetType().Name}: {ex.Message})");
        }

        try
        {
            log.Information(P + "LogMessageSource=" + engine.LogMessageSource.DescribeHookStatus());
        }
        catch (Exception ex)
        {
            log.Information(P + "LogMessageSource=FAIL (" + ex.Message + ")");
        }
    }

    private static void WriteLumina(IPluginLog log, IDataManager? data)
    {
        if (data == null)
        {
            log.Information(P + "Lumina=FAIL (IDataManager unavailable)");
            return;
        }
        try
        {
            ExcelSheet<TerritoryType>? territories = data.GetExcelSheet<TerritoryType>();
            ExcelSheet<Item>? items = data.GetExcelSheet<Item>();
            log.Information(P + "Lumina.territory[561]=" + Name(territories?.GetRowOrDefault(561)?.Name.ToString()));
            log.Information(P + "Lumina.territory[770]=" + Name(territories?.GetRowOrDefault(770)?.Name.ToString()));
            log.Information(P + "Lumina.territory[1099]=" + Name(territories?.GetRowOrDefault(1099)?.Name.ToString()));
            log.Information(P + "Lumina.territory[1283]=" + Name(territories?.GetRowOrDefault(1283)?.Name.ToString()));
            log.Information(P + "Lumina.item[38944]=" + Name(items?.GetRowOrDefault(38944)?.Name.ToString()));
            log.Information(P + "Lumina.item[47102]=" + Name(items?.GetRowOrDefault(47102)?.Name.ToString()));
            log.Information(P + "Lumina.item[47098]=" + Name(items?.GetRowOrDefault(47098)?.Name.ToString()));
            bool t1281 = territories?.GetRowOrDefault(1281) != null;
            bool t1284 = territories?.GetRowOrDefault(1284) != null;
            bool item47098 = items?.GetRowOrDefault(47098) != null;
            log.Information(P + $"Lumina.7_35.state={PilgrimsTraverseAvailability.State} rowsPresent: territory1281={t1281} territory1284={t1284} item47098={item47098}");
        }
        catch (Exception ex)
        {
            log.Information(P + "Lumina=FAIL (" + ex.GetType().Name + ": " + ex.Message + ")");
        }
    }

    private static string Name(string? value)
        => string.IsNullOrWhiteSpace(value) ? "(missing)" : value;
}
