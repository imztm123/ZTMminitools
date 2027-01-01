using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using DeepDungeon.Fsd.Runtime;
using DeepDungeon.SmartDiveTp;

namespace DeepDungeon.Fsd.Dalamud;

/// <summary>
/// DDH-side wiring for the extracted overworld Smart Dive TP feature:
/// settings view, coordinate input, and /ddh smart-tp command handling.
/// </summary>
internal sealed class DdhSmartDiveTpFeature
{
    private readonly FsdSettings _settings;
    private readonly DdhSmartDiveTpEnvironment _environment;
    private readonly SmartDiveTpService _service;
    private float _x;
    private float _y;
    private float _z;
    private bool _coordinatesInitialized;
    private string _lastMessage = string.Empty;

    internal DdhSmartDiveTpFeature(FsdSettings settings)
    {
        _settings = settings;
        _environment = new DdhSmartDiveTpEnvironment(settings);
        _service = new SmartDiveTpService(_environment, () => new SmartDiveTpOptions
        {
            Enabled = _settings.SmartDiveTpEnabled
        });
    }

    internal void DrawOptions()
    {
        ImGui.Separator();
        ImGui.TextUnformatted(L10n.Text("野外跑图 · 智能潜水TP", "Overworld travel · Smart Dive TP"));
        ImGui.TextWrapped(L10n.Text(
            "需先启用，仅限野外。副本、深宫、转场、过场和战斗中停用。",
            "Overworld only. Blocked in duties, deep dungeons, zone transitions, cutscenes, and combat."));

        bool enabled = _settings.SmartDiveTpEnabled;
        if (ImGui.Checkbox(L10n.Text("启用野外智能潜水TP", "Enable overworld Smart Dive TP"), ref enabled))
        {
            _settings.SmartDiveTpEnabled = enabled;
            _settings.EntranceTravelMode = enabled
                ? DeepDungeonTravelMode.SmartDiveTp
                : DeepDungeonTravelMode.Normal;
            _settings.Save();
        }

        bool blockInCombat = _settings.SmartDiveTpBlockInCombat;
        if (ImGui.Checkbox(L10n.Text("战斗中禁用", "Disable in combat"), ref blockInCombat))
        {
            _settings.SmartDiveTpBlockInCombat = blockInCombat;
            _settings.Save();
        }

        if (!_coordinatesInitialized)
        {
            TryFillTargetFromPlayer();
        }

        if (ImGui.Button(L10n.Text("读取当前坐标", "Use current position")))
        {
            TryFillTargetFromPlayer();
        }

        string overworldStatus = _environment.IsOverworldAllowed(out string? denial)
            ? L10n.Text("当前可野外使用", "Overworld use available")
            : (denial ?? L10n.Text("当前不可使用", "Unavailable"));
        string status=$"Territory {Service.ClientState.TerritoryType} · {overworldStatus}";
        if(GuideTheme.NextItemFits(ImGui.CalcTextSize(status).X)) ImGui.SameLine();
        ImGui.PushTextWrapPos(0);
        try { ImGui.TextDisabled(status); }
        finally { ImGui.PopTextWrapPos(); }

        var style=ImGui.GetStyle();
        float width=ImGui.GetContentRegionAvail().X, gap=style.ItemSpacing.X;
        float suffix=Math.Max(ImGui.CalcTextSize("X").X,Math.Max(ImGui.CalcTextSize("Y").X,ImGui.CalcTextSize("Z").X))+style.ItemInnerSpacing.X;
        float minimum=ImGui.CalcTextSize("-0000.00").X+2*ImGui.GetFrameHeight()+2*style.ItemInnerSpacing.X+2*style.FramePadding.X;
        int columns=GuideTheme.FitThreeColumns(width,minimum+suffix,gap);
        float field=MathF.Max(1,MathF.Floor(Math.Min(ImGui.GetFontSize()*10.5f,(width+gap)/columns-gap-suffix-2)));
        ImGui.SetNextItemWidth(field);
        ImGui.InputFloat("X##smartdive_x", ref _x, 0.5f, 5f, "%.2f");
        if(columns>=2) ImGui.SameLine();
        ImGui.SetNextItemWidth(field);
        ImGui.InputFloat("Y##smartdive_y", ref _y, 0.5f, 5f, "%.2f");
        if(columns==3) ImGui.SameLine();
        ImGui.SetNextItemWidth(field);
        ImGui.InputFloat("Z##smartdive_z", ref _z, 0.5f, 5f, "%.2f");

        ImGui.BeginDisabled(!_settings.SmartDiveTpEnabled);
        if (ImGui.Button(L10n.Text("智能传送", "Smart teleport")))
        {
            RunFromUi(force: false);
        }
        ImGui.SameLine();
        if (ImGui.Button(L10n.Text("强制潜水发包", "Force dive packet")))
        {
            RunFromUi(force: true);
        }
        ImGui.EndDisabled();

        if (_lastMessage.Length != 0)
        {
            ImGui.TextWrapped(_lastMessage);
        }
    }

    internal object HandleCommand(string[] args)
    {
        Dictionary<string, string> options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < args.Length; i++)
        {
            string text = args[i];
            int equals = text.IndexOf('=');
            if (equals <= 0 || equals == text.Length - 1)
            {
                return SmartDiveError(L10n.Text(
                    "smart-tp 参数格式应为 name=value。示例：/ddh smart-tp x=10 y=0 z=20 force=true",
                    "smart-tp expects name=value. Example: /ddh smart-tp x=10 y=0 z=20 force=true"));
            }

            string name = text.Substring(0, equals);
            string value = text.Substring(equals + 1);
            if (!options.TryAdd(name, value))
            {
                return SmartDiveError(L10n.Text("重复参数：", "Duplicate argument: ") + name);
            }
        }

        if (options.TryGetValue("action", out string? action))
        {
            string normalized = action.Trim().ToLowerInvariant();
            if (normalized is "status" or "状态")
            {
                return SmartDiveOk(BuildStatus());
            }

            if (normalized is "on" or "off" or "启用" or "停用")
            {
                return SetEnabled(normalized is "on" or "启用");
            }

            return SmartDiveError(L10n.Text(
                "smart-tp action 只支持 status / on / off，或使用 enabled=true|false。",
                "smart-tp action supports status/on/off, or use enabled=true|false."));
        }

        if (options.TryGetValue("enabled", out string? enabledText))
        {
            if (!TryParseBool(enabledText, out bool newEnabled))
            {
                return SmartDiveError(L10n.Text("enabled 应为 true 或 false。", "enabled must be true or false."));
            }

            return SetEnabled(newEnabled);
        }

        if (!options.TryGetValue("x", out string? xText)
            || !options.TryGetValue("y", out string? yText)
            || !options.TryGetValue("z", out string? zText))
        {
            return SmartDiveError(L10n.Text(
                "需要同时提供 x=、y=、z=。例如：/ddh smart-tp x=10 y=0 z=20",
                "x=, y=, and z= are required. Example: /ddh smart-tp x=10 y=0 z=20"));
        }

        if (!TryParseFloat(xText, out float x) || !TryParseFloat(yText, out float y) || !TryParseFloat(zText, out float z))
        {
            return SmartDiveError(L10n.Text("坐标必须是有限数字。", "Coordinates must be finite numbers."));
        }

        if (!_settings.SmartDiveTpEnabled)
        {
            return SmartDiveError(L10n.Text(
                "请先启用：/ddh smart-tp enabled=true",
                "Enable first: /ddh smart-tp enabled=true"));
        }

        bool force = false;
        if (options.TryGetValue("force", out string? forceText) && !TryParseBool(forceText, out force))
        {
            return SmartDiveError(L10n.Text("force 应为 true 或 false。", "force must be true or false."));
        }

        Vector3 target = new Vector3(x, y, z);
        SmartDiveTeleportResult result = force
            ? _service.TeleportByDivePacket(target)
            : _service.TeleportSmart(target);
        string message = DescribeResult(result, force);
        return IsSuccess(result)
            ? SmartDiveOk(message, result)
            : SmartDiveError(message, result);
    }

    private object SetEnabled(bool enabled)
    {
        _settings.SmartDiveTpEnabled = enabled;
        _settings.EntranceTravelMode = enabled
            ? DeepDungeonTravelMode.SmartDiveTp
            : DeepDungeonTravelMode.Normal;
        _settings.Save();
        return SmartDiveOk(L10n.Text(
            enabled ? "野外智能潜水TP已启用。" : "野外智能潜水TP已停用。",
            enabled ? "Overworld Smart Dive TP enabled." : "Overworld Smart Dive TP disabled."));
    }

    private void RunFromUi(bool force)
    {
        Vector3 target = new Vector3(_x, _y, _z);
        SmartDiveTeleportResult result = force
            ? _service.TeleportByDivePacket(target)
            : _service.TeleportSmart(target);
        _lastMessage = DescribeResult(result, force);
    }

    private void TryFillTargetFromPlayer()
    {
        var localPlayer = Service.LocalPlayer;
        if (localPlayer == null)
        {
            return;
        }

        Vector3 position = localPlayer.Position;
        _x = position.X;
        _y = position.Y;
        _z = position.Z;
        _coordinatesInitialized = true;
    }

    private string BuildStatus()
    {
        string overworld = _environment.IsOverworldAllowed(out string? denial)
            ? L10n.Text("当前可野外使用", "Overworld available")
            : (denial ?? L10n.Text("当前不可用", "Unavailable"));
        string combat = Service.Condition[ConditionFlag.InCombat]
            ? L10n.Text("战斗中", "In combat")
            : L10n.Text("脱战", "Out of combat");
        return L10n.Text(
            $"智能潜水TP：{(_settings.SmartDiveTpEnabled ? "开" : "关")}；地图 {Service.ClientState.TerritoryType}；{overworld}；{combat}；战斗中禁用={_settings.SmartDiveTpBlockInCombat}；目标 ({_x:F1}, {_y:F1}, {_z:F1})",
            $"Smart Dive TP: {(_settings.SmartDiveTpEnabled ? "on" : "off")}; territory {Service.ClientState.TerritoryType}; {overworld}; {combat}; blockInCombat={_settings.SmartDiveTpBlockInCombat}; target ({_x:F1}, {_y:F1}, {_z:F1})");
    }

    private string DescribeResult(SmartDiveTeleportResult result, bool force)
    {
        return result switch
        {
            SmartDiveTeleportResult.Sent => force
                ? L10n.Text("已发送强制潜水TP数据包。", "Forced dive packet sent.")
                : L10n.Text("已发送智能潜水TP数据包。", "Smart dive packet sent."),
            SmartDiveTeleportResult.ScheduledAfterGrounding => L10n.Text(
                "先落回地面并下坐骑，约 1.2 秒后发送数据包。",
                "Grounding / dismounting first; packet will be sent after about 1.2s."),
            SmartDiveTeleportResult.UsedNormalTeleport => L10n.Text(
                "不符合智能潜水条件，已回退普通传送。",
                "Smart dive conditions not met; used normal teleport."),
            SmartDiveTeleportResult.Blocked => _environment.LastDetail ?? L10n.Text(
                "当前状态禁止传送。",
                "Teleport blocked in current state."),
            SmartDiveTeleportResult.OpcodeUnavailable => L10n.Text(
                "未找到当前客户端的数据包特征码，可能版本不匹配。",
                "Packet opcode signature not found for this client build."),
            SmartDiveTeleportResult.SendFailed => L10n.Text("发包失败：", "Packet send failed: ")
                + (_environment.LastDetail ?? "unknown"),
            SmartDiveTeleportResult.NoLocalPlayer => L10n.Text("未找到当前角色。", "Local player not found."),
            SmartDiveTeleportResult.NotOnFrameworkThread => L10n.Text(
                "不在框架线程，未执行；命令和按钮应在主线程调用。",
                "Not on framework thread; call from the main thread."),
            SmartDiveTeleportResult.Queued => L10n.Text("已排队到主线程执行。", "Queued on framework thread."),
            _ => result.ToString()
        };
    }

    private static bool IsSuccess(SmartDiveTeleportResult result)
    {
        return result is SmartDiveTeleportResult.Sent
            or SmartDiveTeleportResult.ScheduledAfterGrounding
            or SmartDiveTeleportResult.UsedNormalTeleport
            or SmartDiveTeleportResult.Queued;
    }

    private static bool TryParseBool(string text, out bool value)
    {
        switch (text.Trim().ToLowerInvariant())
        {
            case "true":
            case "1":
            case "on":
                value = true;
                return true;
            case "false":
            case "0":
            case "off":
                value = false;
                return true;
            default:
                value = false;
                return false;
        }
    }

    private static bool TryParseFloat(string text, out float value)
    {
        return float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            && float.IsFinite(value);
    }

    private static object SmartDiveOk(string message, SmartDiveTeleportResult? result = null)
    {
        return new
        {
            ok = true,
            message,
            result = result?.ToString()
        };
    }

    private static object SmartDiveError(string error, SmartDiveTeleportResult? result = null)
    {
        return new
        {
            ok = false,
            error,
            message = error,
            result = result?.ToString()
        };
    }
}
