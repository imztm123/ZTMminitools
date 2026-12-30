#nullable enable
using System;
using System.Collections.Generic;
using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud;

internal partial class FsdEngine
{
    private string? _lastTwDetection;
    private DateTime _nextTwDetection;

    partial void TraceTwDetection(string phase, bool force)
    {
        try
        {
            static string Probe(Func<object?> read)
            {
                try { return read()?.ToString() ?? "null"; }
                catch (Exception e) { return "error:" + e.GetType().Name; }
            }

            var selected = _configuration.Rotation.Provider;
            var names = new List<string>();
            string scan = Probe(() =>
            {
                foreach (var p in Service.PluginInterface.InstalledPlugins)
                {
                    string id = Probe(() => p.InternalName);
                    string name = Probe(() => p.Name);
                    bool match = MatchesRotationProvider(selected, id);
                    if (!match && !Array.Exists(RotationProviderOptions, x => MatchesRotationProvider(x, id))
                        && !System.Text.RegularExpressions.Regex.IsMatch(id + " " + name,
                            "rotation|solver|wrath|combo|prome|aeassist|insertname|inh3|rsr|palantir|循環|循环|輸出|输出",
                            System.Text.RegularExpressions.RegexOptions.IgnoreCase)) continue;
                    names.Add($"{id}/{name}@{Probe(() => p.Version)} loaded={Probe(() => p.IsLoaded)} selectedMatch={match}");
                }
                return "ok";
            });
            string FuncIpc(string id) => Probe(() => Service.PluginInterface.GetIpcSubscriber<bool>(id).HasFunction);
            string Command(string id) => Probe(() => Service.CommandManager.Commands.ContainsKey(id));
            string job = Probe(() => Service.LocalPlayer?.ClassJob.RowId);
            string details = $"loggedIn={Probe(() => Service.ClientState.IsLoggedIn)} objectJob={job} playerStateJob={Probe(() => Service.PlayerState.ClassJob.RowId)} "
                + $"ranged={job is "23" or "31" or "38"} provider={selected} scan={scan} candidates=[{string.Join("; ", names)}] "
                + $"RSR.mode={Probe(() => Service.PluginInterface.GetIpcSubscriber<string, object>("RotationSolverReborn.ChangeOperatingMode").HasAction)} RSR.state={FuncIpc("RotationSolverReborn.AutorotationActive")} "
                + $"Wrath.cmd={Command("/wrath")} Wrath.state={FuncIpc("WrathCombo.GetAutoRotationState")} AE.cmd={Command("/ae")} INH3.cmd={Command("/inh3")} "
                + $"Prome.start={FuncIpc("PromeRotation.IPC.Start")} stop={FuncIpc("PromeRotation.IPC.Stop")} state={FuncIpc("PromeRotation.IPC.IsRunning")}";
            if (phase == "refresh")
                details += $" queryFailed={_companionCheckFailed} palantirLoaded={_palantirLoaded} rotationCheck={(string.IsNullOrEmpty(_rotationPreflightError) ? "ok" : _rotationPreflightError)}";
            var now = DateTime.UtcNow;
            if (details == _lastTwDetection && (!force || now < _nextTwDetection)) return;
            _lastTwDetection = details;
            _nextTwDetection = now.AddSeconds(5);
            TwTrace.Emit("tw-startup",new { phase=phase=="refresh"?"refresh":"start", job=uint.TryParse(job,out var parsed)?parsed:0,
                playerStateJob=uint.TryParse(Probe(()=>Service.PlayerState.ClassJob.RowId),out var sj)?sj:0,
                provider=selected.ToString(), scan=scan=="ok",loaded=IsRotationProviderLoaded(selected),
                preflightChecked=phase=="refresh" && !_companionCheckFailed,
                rotationReady=phase=="refresh" && !_companionCheckFailed ? (bool?)string.IsNullOrEmpty(_rotationPreflightError) : null,
                palantir=_companionCheckFailed?"query-failed":_palantirLoaded?"loaded":"missing",
                requestedDungeon=_configuration.Farming.DungeonId, mode=_configuration.Farming.Mode.ToString() },
                "dependencies",details,true);
            Service.Log.Information($"[DDH][TW-Detect] {phase} {details}");
        }
        catch (Exception e)
        {
            try { Service.Log.Warning("[DDH][TW-Detect] probe failed: " + e.GetType().Name); } catch { }
        }
    }
}
