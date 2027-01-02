// Parchment theme contrast adjustment, 2026-12-26.
#nullable enable
#nullable disable warnings
// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-24.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System.Numerics;
using Dalamud.Bindings.ImGui;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Runtime;
using static DeepDungeon.Fsd.Dalamud.GuideTheme;

namespace DeepDungeon.Fsd.Dalamud;

internal partial class FsdEngine
{
    // One cell contains the icon, its spacing, the checkbox and its label.
    // The gap between cells is additional. Measure the actual translated
    // labels and the live ImGui style, including any font or UI scaling.
    internal static int CofferColumns(float width,float frame,float gap,float inner,
        float gold,float silver,float bronze)
    {
        float label=System.Math.Max(gold,System.Math.Max(silver,bronze));
        return FitThreeColumns(width,frame*2+gap+inner+label,gap);
    }

    private void DrawFarmingOptions() => DrawFarmingOptions(Pane.None);

    private void DrawFarmingOptions(Pane pane)
    {
        bool all = pane == Pane.None;
        if (all || pane == Pane.Hoard)
        {
            Section(L10n.Text("埋藏的宝藏", "Accursed Hoard"));
        }
		bool num = _ddHost?.FsdActive ?? false;
		FarmingMode farmingMode = _configuration.Farming.Mode;
		FarmingPreferences preferences = _configuration.Farming.GetPreferences(_configuration, farmingMode);
		RunOptions obj = ((!num) ? null : _ddHost?.RunOptionsProvider?.Current);
		bool v = obj?.BandedEnabled ?? (preferences.BandedEnabled == true);
		bool v2 = obj?.OpenGold ?? preferences.OpenGold;
		bool v3 = obj?.OpenSilver ?? preferences.OpenSilver;
		bool v4 = obj?.OpenBronze ?? preferences.OpenBronze;
		bool targeted = farmingMode==FarmingMode.Hoard && _configuration.Farming.DirectedHoard;
        if(targeted && !num) v=true;
        bool assigned = _configuration.Farming.TeamEnabled;
		if (assigned)
		{
			var role = _configuration.Farming.PartyFor(farmingMode).Role;
			if (!targeted || !num) (v, v2, v3, v4) = TeamPolicy.Targets(farmingMode, role);
			if (farmingMode == FarmingMode.DeepProgression && role == FixedPartyRole.Member)
				v2 = v3 = false;
			ImGui.TextDisabled(L10n.Text("组队模式按职责自动分配目标", "Party roles assign targets automatically"));
		}
		bool intuitionOnly = farmingMode==FarmingMode.Hoard && _configuration.SearchHoardWithIntuitionOnly;
        if ((all || pane==Pane.Hoard) && farmingMode==FarmingMode.Hoard)
        {
            ImGui.BeginDisabled(ProgressionPauseLocked || num ||
                assigned && _configuration.Farming.PartyFor(farmingMode).Role==FixedPartyRole.Member);
            if (ImGui.Checkbox(L10n.Text("仅在感知宝藏生效时探索","Search only with Intuition"),ref intuitionOnly))
            {
                _configuration.SearchHoardWithIntuitionOnly=intuitionOnly;
                _configuration.Save();
            }
            ImGui.EndDisabled();
            if (intuitionOnly)
                WrapColor(MutedText,L10n.Text("已替代常规探索。没有感知效果时不盲踩，发现宝藏仍会拾取。建议同时开启下方「感知宝藏到手即用」。定向挖宝的速刷段不生效。",
                    "Overrides regular search. No blind probing without Intuition. Visible hoards are still collected. Pair with Use Intuition on pickup. Rush sets are unaffected."));
        }
		ImGui.BeginDisabled(ProgressionPauseLocked || num || assigned);
        bool flag = false;
        if (all || pane == Pane.Hoard)
        {
		ImGui.BeginDisabled(intuitionOnly || targeted || FarmingTargetPolicy.LocksHoard(farmingMode));
		DrawIcon(GuideIcons.Hoard);
		bool normal = !intuitionOnly && v;
        flag = ImGui.Checkbox(L10n.Text("探索埋藏的宝藏", "Search for the Accursed Hoard"), ref normal);
        if(flag) v=normal;
		ImGui.EndDisabled();
		DrawIntuition();
        if(farmingMode==FarmingMode.Hoard && !v && !intuitionOnly && _configuration.PreferSightOverIntuition)
            WrapColor(WarningText,L10n.Text("当前未开启宝藏探索，到手即用不会触发。可开启「仅在感知宝藏生效时探索」。",
                "Intuition on pickup requires a hoard search mode. Enable Search only with Intuition to skip blind probing."));
        }
        bool num4 = flag;
        if (all || pane == Pane.Chests)
        {
		Section(L10n.Text("宝箱选择", "Coffers"));
        string gold=L10n.Text("开启金宝箱", "Open gold");
        string silver=L10n.Text("开启银宝箱", "Open silver");
        string bronze=L10n.Text("开启铜宝箱", "Open bronze");
        float start=ImGui.GetCursorPosX(), width=ImGui.GetContentRegionAvail().X;
        var style=ImGui.GetStyle();
        float gap=style.ItemSpacing.X;
        int columns=CofferColumns(width,ImGui.GetFrameHeight(),gap,style.ItemInnerSpacing.X,
            TextW(gold),TextW(silver),TextW(bronze));
        float stride=(width+gap)/columns;
		ImGui.BeginDisabled(FarmingTargetPolicy.LocksGold(farmingMode));
		DrawCoffer(Metal.Gold);
		ImGui.PushStyleColor(ImGuiCol.Text, Gold);
		bool num2 = flag | ImGui.Checkbox(gold, ref v2);
		ImGui.PopStyleColor();
		ImGui.EndDisabled();
		ImGui.BeginDisabled((FarmingTargetPolicy.LocksSilverBronze(farmingMode) && !_configuration.Farming.AllowPalaceSilver(farmingMode)) || (((farmingMode == FarmingMode.Aetherpool) & v3) && !v4));
		if (columns>=2) SameLineAt(start+stride);
		DrawCoffer(Metal.Silver);
		ImGui.PushStyleColor(ImGuiCol.Text, GuideTheme.Light ? GuideTheme.Rgb(0x374327) : new Vector4(.8f, .9f, 1, 1));
		bool num3 = num2 | ImGui.Checkbox(silver, ref v3);
		ImGui.PopStyleColor();
		ImGui.EndDisabled();
		ImGui.BeginDisabled(FarmingTargetPolicy.LocksSilverBronze(farmingMode) || (((farmingMode == FarmingMode.Aetherpool) & v4) && !v3));
		if (columns==3) SameLineAt(start+2*stride);
		DrawCoffer(Metal.Bronze);
		ImGui.PushStyleColor(ImGuiCol.Text, GuideTheme.Light ? GuideTheme.Rgb(0x814311) : new Vector4(1, .69f, .47f, 1));
		num4 = num3 | ImGui.Checkbox(bronze, ref v4);
		ImGui.PopStyleColor();
		ImGui.EndDisabled();
        }
		if (num4)
		{
			if (!targeted) preferences.BandedEnabled = v;
			preferences.OpenGold = v2;
			preferences.OpenSilver = v3;
			preferences.OpenBronze = v4;
			_ddHost?.SetFarmingTargets(v, v2, v3, v4);
			_configuration.Save();
			_farmingError = null;
		}
        if (all || pane == Pane.Chests)
        {
		if (farmingMode == FarmingMode.Hoard)
		{
			bool sweep = assigned || _configuration.Farming.FinishSelectedHoardCoffers;
			if (ImGui.Checkbox(L10n.Text("开完本层所选宝箱再传送", "Open selected coffers before moving on"), ref sweep))
			{
				_configuration.Farming.FinishSelectedHoardCoffers = sweep;
				_configuration.Save();
			}
			WrapColor(MutedText, assigned
				? L10n.Text("组队挖宝按原有分工巡房开箱。", "In a party, coffer duties follow assigned roles.")
				: L10n.Text("单人挖宝会巡查可达房间，只开勾选的箱型。满仓无法处理、不可达或重试耗尽的箱子会跳过。",
					"Solo hoard runs check reachable rooms for selected coffers. Full, unreachable or repeatedly failed coffers are skipped."));
		}
        }
        ImGui.EndDisabled();
        if (all || pane==Pane.Chests)
        {
		Section(L10n.Text("开箱交互", "Interaction"));
        // Team assignment controls the targets, never this client's interaction preference.
		ImGui.BeginDisabled(ProgressionPauseLocked || num || farmingMode == FarmingMode.HoardDiscovery);
		bool v5 = _configuration.AggressiveChestInteraction;
		if (ImGui.Checkbox(L10n.Text("加强开箱交互##aggressiveChestInteraction", "Enhanced coffer interaction##aggressiveChestInteraction"), ref v5))
		{
			_configuration.AggressiveChestInteraction = v5;
			_configuration.Save();
		}
		ImGui.SameLine();
		ImGui.TextDisabled("(?)");
		if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
		{
			ImGui.BeginTooltip();
			ImGui.PushTextWrapPos(ImGui.GetFontSize() * 32f);
			ImGui.TextUnformatted(L10n.Text("如果帧率较低或战斗中经常开箱失败，启用后会加强开箱交互，提高与自动输出或其他插件争用时的成功率。没有遇到此问题时，请勿开启。", "Use only if coffer interactions often fail during combat or at low frame rates. Helps with competing plugin actions."));
			ImGui.PopTextWrapPos();
			ImGui.EndTooltip();
		}
		ImGui.EndDisabled();
		ImGui.TextWrapped(L10n.Text("仅在开箱经常失败时开启。组队时各自设置，开始探索前可改。", "Set this per player before starting. Leave it off unless coffer interactions often fail."));
        }
        if (!all) return;
        DrawSummarySettings();
        DrawTeamSetup();
        DrawGripExchange();
    }

    private void DrawTeamSetup()
    {
        Section(L10n.Text("固定队协作", "Fixed party"));
        bool party = _configuration.PartyMonitor;
        if (ImGui.Checkbox(L10n.Text("固定队实时状态面板", "Live fixed party panel"),ref party))
        {
            _configuration.PartyMonitor = party;
            _configuration.Save();
        }
        if (party) ImGui.TextWrapped(L10n.Text("固定队探索时独立显示。集合人数按传送点附近可见、存活且已脱战的成员估算。","Appears during party runs. Gathering counts visible, living members out of combat near the passage."));
	}

	private void DrawGripExchange()
	{
		Section(L10n.Text("聚魔装备兑换", "Aetherpool exchange"));
		bool enabled = _configuration.AutoExchangeGrips;
		if (ImGui.Checkbox(L10n.Text("自动兑换聚魔柄##gripExchange", "Auto-exchange grips##gripExchange"), ref enabled))
		{
			_configuration.AutoExchangeGrips = enabled;
			_configuration.Save();
		}
		if (!enabled) return;
		ImGui.TextWrapped(L10n.Traditional
			? "請關閉 YesAlready 外掛，以免自動確認兌換指令，導致聚魔柄到帳偵測異常。"
			: L10n.Text("请关闭 YesAlready 插件，以免自动确认兑换指令，导致聚魔柄到账检测异常。",
				"Disable YesAlready. Automatic confirmation can interfere with grip exchange verification."));
		int reserve = _configuration.GripReserve;
		ImGui.SetNextItemWidth(Em * 10);
		if (ImGui.InputInt(L10n.Text("保留强化等级##gripReserve", "Keep at least##gripReserve"), ref reserve))
		{
			_configuration.GripReserve = reserve;
			_configuration.Save();
			reserve = _configuration.GripReserve;
		}
		ImGui.TextWrapped(L10n.Text("四宫通用。退本后每次消耗武器和防具各 10 级，扣除后两项均不低于保留等级时才兑换。", "After leaving any dungeon, trade 10 levels each of arm and armor only if both stay at or above this minimum."));
		var flow = _ddHost?.Context?.Grips;
		if (flow?.Levels is { } levels)
		{
			int count = flow.Available(reserve);
			var after = levels.After(count, flow.Cost);
			ImGui.TextUnformatted((L10n.English ? $"Arm +{levels.Weapon}   Armor +{levels.Armor}   Estimated grips {count}" : L10n.Chinese($"武器 +{levels.Weapon}　防具 +{levels.Armor}　预计可兑换 {count} 个")));
			ImGui.TextDisabled((L10n.English ? $"After exchange   Arm +{after.Weapon}   Armor +{after.Armor}" : L10n.Chinese($"预计兑换后　武器 +{after.Weapon}　防具 +{after.Armor}")));
			if (flow.Active) ImGui.TextColored(Gold, (L10n.English ? $"Confirmed this run: {flow.Received}" : L10n.Chinese($"本轮已确认到账 {flow.Received} 个")));
		}
		else ImGui.TextDisabled(L10n.Text("等待本轮副本内的强化数据", "Waiting for aetherpool levels from this duty"));
	}

	private void DrawIntuition()
	{
		DrawIcon(GuideIcons.Intuition);
		bool v5 = _configuration.PreferSightOverIntuition;
		if (ImGui.Checkbox(L10n.Text("感知宝藏到手即用", "Use Intuition on pickup"), ref v5))
		{
			_configuration.PreferSightOverIntuition = v5;
			_configuration.Save();
		}
		ImGui.TextWrapped(L10n.Text("单人挖宝开启后，本层仍有宝藏机会时会立即使用「感知宝藏」。关闭后仅保留进层、房间收尾和金箱溢满时的常规触发。组队挖宝由队长到手即用，不受此开关影响。", "In solo hoard runs, use Intuition immediately if a hoard may remain. Otherwise use it on floor entry, room cleanup or gold coffer overflow. Party leaders use it on pickup regardless."));
	}
}
