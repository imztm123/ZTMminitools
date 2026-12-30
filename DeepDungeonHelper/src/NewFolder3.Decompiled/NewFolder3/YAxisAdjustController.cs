// Theme preview modification, 2026-12-26. Original license applies.
// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-22.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
#nullable enable annotations
using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Runtime;
using FFXIVClientStructs.FFXIV.Application.Network;
using OmenTools;
using OmenTools.Extensions;
using OmenTools.Info.Game.Packets.Upstream;

namespace NewFolder3;

internal sealed class YAxisAdjustController : IDisposable
{
	private readonly Configuration _configuration;

	private readonly IObjectTable _objects;

	private readonly IPartyList _party;

	private readonly IPluginLog _log;

	private Hook<ZoneSendPacketDelegate>? _hook;

	private const double TemporaryZeroOffsetTimeoutSeconds = 7.0;

	private readonly TemporaryOffsetLeaseSet _temporaryZeroLeases = new TemporaryOffsetLeaseSet();

	private long _lastPolicyRevision = -1L;

	private bool _unavailable;

	private bool _disposed;

	private DateTime _lastPacketErrorAtUtc;

	private float _overlayOffset = float.NaN;

	private string _overlayLabel = string.Empty;

	private bool _groundTeamJob;
	private bool _rangedTeamJob;
	private volatile bool _inDeepDungeon;
	private readonly Func<bool>? _authorized;
	internal bool MayApplyOffset => !_disposed && _inDeepDungeon && _authorized?.Invoke() == true;

	private volatile float _appliedOffset;

	internal bool TemporaryZeroOffsetActive => _temporaryZeroOffsetActive;

	private bool _temporaryZeroOffsetActive => _temporaryZeroLeases.AnyActive;

	internal float ActualYOffset
	{
		get
		{
		Hook<ZoneSendPacketDelegate> hook = _hook;
			return MayApplyOffset && !_groundTeamJob && hook != null && hook.IsEnabled
				? TemporaryOffsetLeaseSet.ComputeAppliedOffset(_configuration.MovementYSubtract, _temporaryZeroLeases, true)
				: 0f;
		}
	}

	public YAxisAdjustController(Configuration configuration, IObjectTable objects, IPartyList party, IPluginLog log, Func<bool>? authorized = null)
	{
		_configuration = configuration;
		_objects = objects;
		_party = party;
		_log = log;
		_authorized = authorized;
	}

	internal bool GroundedByRole => _groundTeamJob;
	internal bool PartyOffsetDisabled => _configuration.MovementYDisableInParty && _party.Length > 1 &&
		!(_configuration.Fsd.Farming.Mode == FarmingMode.SpeedLeveling && _configuration.Fsd.Farming.SpeedLevelingFixedPartyEnabled)
		&& !_rangedTeamJob;

	public void Update(in DeepDungeonStateSnapshot state)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		_inDeepDungeon = state.IsValid && state.IsInDeepDungeonTerritory && state.IsInDuty &&
			!state.IsTransitioning && state.FloorKind is (DeepDungeonFloorKind.Mob or DeepDungeonFloorKind.Boss) &&
			_authorized?.Invoke() == true;
		if (!_inDeepDungeon)
		{
			_appliedOffset = 0f;
			_lastPolicyRevision = -1L;
			_groundTeamJob = _rangedTeamJob = false;
			ExpireTemporaryZeroOffsetIfNeeded(DateTime.UtcNow);
			UpdateHookState();
			return;
		}
		bool team = _inDeepDungeon && FixedPartyOffsetBridge.TeamActive;
		bool rangedTeam = team && FixedPartyOffsetBridge.TeamRanged;
		bool roleChanged = rangedTeam != _rangedTeamJob || (team && !rangedTeam) != _groundTeamJob;
		_groundTeamJob = team && !rangedTeam;
		_rangedTeamJob = rangedTeam;
		ExpireTemporaryZeroOffsetIfNeeded(DateTime.UtcNow);
		if (_temporaryZeroOffsetActive)
		{
			_lastPolicyRevision = state.Revision;
			RefreshAppliedOffset();
			return;
		}
		if (state.IsValid && !state.IsTransitioning && (roleChanged || state.Revision != _lastPolicyRevision))
		{
			_lastPolicyRevision = state.Revision;
			if (_configuration.AutoYAxisAdjustment && !_groundTeamJob)
			{
				float? num = DeepDungeonFloorClassifier.AutomaticYOffset(in state);
				if (num.HasValue)
				{
					float num2 = num.GetValueOrDefault();
					if (num2 != 0f && PartyOffsetDisabled)
					{
						num2 = 0f;
					}
					if (_configuration.MovementYSubtract != num2)
					{
						SetOffset(num2, true);
					}
				}
			}
		}
		UpdateHookState();
	}

	internal void BeginTemporaryZeroOffset()
	{
		AcquireTemporaryZeroOffsetLease("chest-r5");
	}

	internal void EndTemporaryZeroOffset()
	{
		ReleaseTemporaryZeroOffsetLease("chest-r5");
	}

	internal void AcquireTemporaryZeroOffsetLease(string lease)
	{
		AcquireTemporaryOffsetLease(lease, 0f);
	}

	internal void AcquireTemporaryOffsetLease(string lease, float targetOffset)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		float previousEffective = _temporaryZeroLeases.EffectiveOffset(_configuration.MovementYSubtract);
		_temporaryZeroLeases.Acquire(lease, targetOffset, DateTime.UtcNow);
		float newEffective = _temporaryZeroLeases.EffectiveOffset(_configuration.MovementYSubtract);
		UpdateHookState();
		if (MayApplyOffset && !_groundTeamJob && Math.Abs(newEffective - previousEffective) > 0.0001f)
			DeepDungeon.Fsd.Dalamud.Utilities.DirectMovementController.RequestOffsetSyncPulse(previousEffective, newEffective);
	}

	internal void ReleaseTemporaryZeroOffsetLease(string lease)
	{
		float previousEffective = _temporaryZeroLeases.EffectiveOffset(_configuration.MovementYSubtract);
		_temporaryZeroLeases.Release(lease);
		float newEffective = _temporaryZeroLeases.EffectiveOffset(_configuration.MovementYSubtract);
		UpdateHookState();
		if (MayApplyOffset && !_groundTeamJob && Math.Abs(newEffective - previousEffective) > 0.0001f)
			DeepDungeon.Fsd.Dalamud.Utilities.DirectMovementController.RequestOffsetSyncPulse(previousEffective, newEffective);
	}

	internal void UpdateTemporaryZeroOffsetSafety(in DeepDungeonStateSnapshot state)
	{
		if (!_temporaryZeroOffsetActive)
		{
			return;
		}

		bool inCombat = false;
		try
		{
			inCombat = DService.Instance().Condition[ConditionFlag.InCombat];
		}
		catch
		{
		}

		bool playerUnavailableOrDead = _objects?.LocalPlayer == null || _objects.LocalPlayer.IsDead;
		if (inCombat
			|| playerUnavailableOrDead
			|| !state.IsValid
			|| !state.IsInDeepDungeonTerritory
			|| !state.IsInDuty
			|| state.IsTransitioning)
		{
			// Only the r5 chest lease has the old combat/death/transition safety
			// release. Death and party-raise leases are owned and released explicitly
			// by their controllers.
			ReleaseTemporaryZeroOffsetLease("chest-r5");
		}
	}

	private void ExpireTemporaryZeroOffsetIfNeeded(DateTime utcNow)
	{
		if (_temporaryZeroLeases.TryGetStarted("chest-r5", out DateTime startedAt)
			&& (utcNow - startedAt).TotalSeconds >= TemporaryZeroOffsetTimeoutSeconds)
		{
			ReleaseTemporaryZeroOffsetLease("chest-r5");
		}
	}

	private unsafe void UpdateHookState()
	{
		float effective = !MayApplyOffset || _groundTeamJob ? 0f : TemporaryOffsetLeaseSet.ComputeEffectiveOffset(_configuration.MovementYSubtract, _temporaryZeroLeases);
		if (Math.Abs(effective) <= 0.0001f)
		{
			_hook?.Dispose();
			_hook = null;
			_unavailable = false;
		}
		else if (_hook == null && !_unavailable)
		{
			try
			{
				if (UpstreamOpcode.PositionUpdateOpcode <= 0 || UpstreamOpcode.PositionUpdateInstanceOpcode <= 0 || UpstreamOpcode.PositionUpdateOpcode == UpstreamOpcode.PositionUpdateInstanceOpcode)
				{
					throw new InvalidOperationException("Movement packet opcodes are unavailable.");
				}
				_hook = ZoneSendPacketCompat.TryHook(OnSendPacket);
				_hook.Enable();
				if (!_hook.IsEnabled)
				{
					throw new InvalidOperationException("Y-axis packet hook did not enable.");
				}
			}
			catch (Exception ex)
			{
				_hook?.Dispose();
				_hook = null;
				_unavailable = true;
				_log?.Warning("[YAxis] Could not enable movement packet adjustment: " + ex.Message);
			}
		}
		RefreshAppliedOffset();
	}

	private void RefreshAppliedOffset()
	{
			Hook<ZoneSendPacketDelegate>? hook = _hook;
		_appliedOffset = !MayApplyOffset || _groundTeamJob ? 0f : TemporaryOffsetLeaseSet.ComputeAppliedOffset(_configuration.MovementYSubtract, _temporaryZeroLeases, hook != null && hook.IsEnabled);
	}

	private unsafe bool OnSendPacket(ZoneClient* client, nint packet, uint a3, uint a4, bool prioritize)
	{
		try
		{
			if (packet != 0 && MayApplyOffset)
			{
				int num = *(ushort*)packet;
				if (num == UpstreamOpcode.PositionUpdateOpcode || num == UpstreamOpcode.PositionUpdateInstanceOpcode)
				{
					IPlayerCharacter localPlayer = _objects.LocalPlayer;
					float effective = _appliedOffset;
					if (localPlayer != null && MayApplyOffset && float.IsFinite(effective) && Math.Abs(effective) > 0.0001f)
					{
						YAxisPacketAdjustment.TryAdjust(packet, num == UpstreamOpcode.PositionUpdateInstanceOpcode, effective, localPlayer.Position);
					}
				}
			}
		}
		catch (Exception ex)
		{
			DateTime utcNow = DateTime.UtcNow;
			if (utcNow - _lastPacketErrorAtUtc >= TimeSpan.FromSeconds(2L))
			{
				_lastPacketErrorAtUtc = utcNow;
				_log.Warning("[YAxis] Movement packet adjustment failed: " + ex.Message);
			}
		}
		return _hook.Original(client, packet, a3, a4, prioritize);
	}

	private void SetOffset(float offset, bool persist = false)
	{
		if (!MayApplyOffset || !float.IsFinite(offset)) return;
		float previousEffective = _temporaryZeroLeases.EffectiveOffset(_configuration.MovementYSubtract);
		_configuration.MovementYSubtract = Math.Clamp(offset, -15f, 15f);
		UpdateHookState();
		float newEffective = _temporaryZeroLeases.EffectiveOffset(_configuration.MovementYSubtract);
		if (MayApplyOffset && !_groundTeamJob && !_temporaryZeroOffsetActive && Math.Abs(newEffective - previousEffective) > 0.0001f)
			DeepDungeon.Fsd.Dalamud.Utilities.DirectMovementController.RequestOffsetSyncPulse(previousEffective, newEffective);
		if (persist) _configuration.Save(_configuration.Fsd);
	}

	private int _captureFrame = -10;

	private static int Modifiers()
	{
		var io = ImGui.GetIO();
		return (io.KeyCtrl ? 1 : 0) | (io.KeyShift ? 2 : 0) | (io.KeyAlt ? 4 : 0);
	}

	private static bool Bindable(ImGuiKey key) =>
		key is >= ImGuiKey.LeftArrow and <= ImGuiKey.Delete or >= ImGuiKey.Key0 and <= ImGuiKey.GraveAccent
			or >= ImGuiKey.Keypad0 and <= ImGuiKey.KeypadEqual;

	private static string KeyLabel(ImGuiKey key, int mods)
	{
		if (!Bindable(key)) return L10n.Text("点击绑定", "Bind");
		string name = key.ToString();
		if (key is >= ImGuiKey.Key0 and <= ImGuiKey.Key9) name = name[3..];
		return ((mods & 1) != 0 ? "Ctrl+" : "") + ((mods & 2) != 0 ? "Shift+" : "") +
			((mods & 4) != 0 ? "Alt+" : "") + name;
	}

	private void DrawHeightBinding(float width, float em)
	{
		if (width >= 36 * em) ImGui.SameLine();
		ImGui.TextUnformatted(L10n.Text("快捷偏移", "Quick offset"));
		ImGui.SameLine();
		float height = _configuration.PresetHeight;
		ImGui.SetNextItemWidth(em * 4.8f);
		if (ImGui.InputFloat(L10n.Text("米##presetY", "m##presetY"), ref height, 0, 0, "%.1f") && float.IsFinite(height))
		{
			_configuration.PresetHeight = Math.Clamp(height, -15f, 15f);
			_configuration.Save(_configuration.Fsd);
		}
		ImGui.SameLine();
		int frame = ImGui.GetFrameCount();
		bool capture = frame - _captureFrame <= 1;
		string label = capture ? L10n.Text("请按键…", "Press a key…") : KeyLabel((ImGuiKey)_configuration.HeightKey, _configuration.HeightModifiers);
		if (ImGui.Button(label + "###heightBind")) capture = !capture;
		if (ImGui.IsItemHovered()) ImGui.SetTooltip(L10n.Text("支持组合键，Esc 取消，右键解除绑定", "Key combos supported. Esc cancels. Right-click to clear."));
		if (ImGui.IsItemClicked(ImGuiMouseButton.Right))
		{
			_configuration.HeightKey = _configuration.HeightModifiers = 0;
			_configuration.Save(_configuration.Fsd);
			capture = false;
		}
		if (capture && ImGui.IsKeyPressed(ImGuiKey.Escape, false)) capture = false;
		if (capture)
		{
			for (var key = ImGuiKey.LeftArrow; key <= ImGuiKey.KeypadEqual; key++)
			{
				if (!Bindable(key) || !ImGui.IsKeyPressed(key, false)) continue;
				_configuration.HeightKey = (int)key;
				_configuration.HeightModifiers = Modifiers();
				_configuration.Save(_configuration.Fsd);
				capture = false;
				break;
			}
		}
		_captureFrame = capture ? frame : -10;
	}

	private void CheckHeightBinding()
	{
		var key = (ImGuiKey)_configuration.HeightKey;
		if (!Bindable(key) || ImGui.GetFrameCount() - _captureFrame <= 1 ||
			ImGui.GetIO().WantTextInput || ImGui.IsAnyItemActive() || !ImGui.IsKeyPressed(key, false)
			|| Modifiers() != _configuration.HeightModifiers || _objects.LocalPlayer == null
			|| !float.IsFinite(_configuration.PresetHeight)) return;
		SetOffset(_configuration.PresetHeight, persist: true);
	}

	public void DrawOverlay()
	{
		if (MayApplyOffset) CheckHeightBinding();
		float movementYSubtract = ActualYOffset;
		if (_disposed || !YAxisOverlayPolicy.ShouldDraw(movementYSubtract, MayApplyOffset, _temporaryZeroOffsetActive))
		{
			return;
		}
		IPlayerCharacter localPlayer = _objects.LocalPlayer;
		if (localPlayer != null)
		{
			movementYSubtract = Math.Clamp(movementYSubtract, -15f, 15f);
			if (_overlayOffset != movementYSubtract)
			{
				_overlayOffset = movementYSubtract;
				_overlayLabel = (L10n.English ? $"{movementYSubtract:+0.0;-0.0} m" : $"{movementYSubtract:+0.0;-0.0} 米");
			}
			GuideTheme.DrawHeightBadge(localPlayer.Position + new Vector3(0f, 2.2f, 0f), _overlayLabel);
		}
	}

	public void DrawSettings(Action<uint> drawIcon)
	{
		GuideTheme.Section(L10n.Text("高度偏移", "Height offset"));
		bool allowed = MayApplyOffset;
		if (!allowed)
			ImGui.TextDisabled(L10n.Text("高度偏移仅在深层迷宫内生效，当前已暂停。", "Height offset is paused outside active Deep Dungeon floors."));
		ImGui.BeginDisabled(!allowed);
		float v = allowed ? _configuration.MovementYSubtract : 0f;
		float em = ImGui.GetFontSize();
		float width = ImGui.GetContentRegionAvail().X - em;
		drawIcon(GuideIcons.Offset);
		ImGui.AlignTextToFramePadding();
		ImGui.TextUnformatted(L10n.Text("当前偏移", "Current offset"));
		ImGui.SameLine(ImGui.GetCursorPosX() + width - em * 7);
		ImGui.TextColored(GuideTheme.Gold, (L10n.English ? $"{v:+0.0;-0.0;0.0} m" : $"{v:+0.0;-0.0;0.0} 米"));
		ImGui.SetNextItemWidth(width - 2 * em);
		float track = ImGui.CalcItemWidth();
		if (ImGui.SliderFloat(L10n.Text("米##YAxis", "m##YAxis"), ref v, -15f, 15f, "%.1f"))
		{
			SetOffset(v);
		}
		if (ImGui.IsItemDeactivatedAfterEdit())
		{
			_configuration.Save(_configuration.Fsd);
		}
		GuideTheme.DrawFill(v, -15, 15, track);
		float start = ImGui.GetCursorPosX();
		ImGui.TextDisabled("-15");
		ImGui.SameLine(start + track / 2);
		ImGui.TextDisabled("0");
		ImGui.SameLine(start + track - 2 * em);
		ImGui.TextDisabled("+15");
		float buttonWidth = (width - ImGui.GetStyle().ItemSpacing.X * 2) / 3;
		if (GuideTheme.Bevel("##zero", L10n.Text("归零", "Reset"), buttonWidth, v == 0))
		{
			SetOffset(0f, persist: true);
		}
		ImGui.SameLine();
		if (GuideTheme.Bevel("##height-7", "-7", buttonWidth, v == -7))
		{
			SetOffset(-7f, persist: true);
		}
		ImGui.SameLine();
		if (GuideTheme.Bevel("##height+11", "+11", buttonWidth, v == +11))
		{
			SetOffset(11f, persist: true);
		}
		ImGui.EndDisabled();
		ImGui.Spacing();
		ImGui.Separator();
		ImGui.Spacing();
		bool v2 = _configuration.AutoYAxisAdjustment;
		if (ImGui.Checkbox(L10n.Text("进入深宫时自动设置偏移", "Auto offset on entry"), ref v2))
		{
			_configuration.AutoYAxisAdjustment = v2;
			_lastPolicyRevision = -1L;
			_configuration.Save(_configuration.Fsd);
		}
		DrawHeightBinding(width, em);
		ImGui.BeginDisabled(!v2);
		ImGui.Indent();
		drawIcon(GuideIcons.GroundParty);
		bool v3 = _configuration.MovementYDisableInParty;
		if (ImGui.Checkbox(L10n.Text("组队时不自动偏移", "Skip auto offset in parties"), ref v3))
		{
			_configuration.MovementYDisableInParty = v3;
			_lastPolicyRevision = -1L;
			_configuration.Save(_configuration.Fsd);
		}
		ImGui.Unindent();
		ImGui.EndDisabled();
		ImGui.Spacing();
		ImGui.Separator();
		ImGui.Spacing();
		bool flexibleEnabled = _configuration.Fsd.FlexibleDynamicOffsetEnabled;
		if (ImGui.Checkbox(L10n.Text("灵活动态偏移", "Dynamic offset"), ref flexibleEnabled))
		{
			_configuration.Fsd.FlexibleDynamicOffsetEnabled = flexibleEnabled;
			_configuration.Save(_configuration.Fsd);
			FlexibleOffsetHotkeyBridge.NotifyFlexibleOffsetStateChanged(flexibleEnabled);
		}
		ImGui.Indent();
		ImGui.PushStyleColor(ImGuiCol.Text, GuideTheme.Light ? GuideTheme.Rgb(0x665638) : new Vector4(.75f, .76f, .86f, 1f));
		ImGui.TextWrapped(L10n.Text("请先开启「进入深宫时自动设置偏移」，「灵活动态偏移」才会生效。", "Enable auto offset on entry first to use dynamic offset."));
		ImGui.TextWrapped(L10n.Text("挑战正统优雷卡（U 宫）时务必同时开启这两项，否则探索可能无法正常运行。", "Eureka Orthos requires both options. Runs may stall otherwise."));
		ImGui.TextWrapped(L10n.Text("关闭（默认）：严格锁定当前偏移（如 -7），仅找当前偏移可打的怪与可开的箱子，战斗与开箱均不上浮。", "Off (default) locks the current offset. Only attack enemies and open coffers within reach at this height."));
		ImGui.TextWrapped(L10n.Text("开启：先确认全图已无当前偏移可打的怪再上浮拉仇恨；开箱前确认当前房间及 9.5m 内无怪再上浮开箱。", "On allows rising to pull if no enemy can be hit on this floor, or to open a coffer if the room and a 9.5 m radius are clear."));
		ImGui.PopStyleColor();
		ImGui.Unindent();
		ImGui.Spacing();
	}

	public void Dispose()
	{
		if (!_disposed)
		{
			DeepDungeon.Fsd.Dalamud.Utilities.DirectMovementController.StopOffsetSyncPulse();
			_appliedOffset = 0f;
			_temporaryZeroLeases.Clear();
			_hook?.Dispose();
			_hook = null;
			_disposed = true;
		}
	}
}
