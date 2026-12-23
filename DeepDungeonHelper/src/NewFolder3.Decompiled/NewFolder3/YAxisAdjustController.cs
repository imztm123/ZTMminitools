// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-22.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using DeepDungeon.Fsd.Dalamud;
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

	private Hook<ZoneClient.Delegates.SendPacket>? _hook;

	private const double TemporaryZeroOffsetTimeoutSeconds = 7.0;

	private bool _temporaryZeroOffsetActive;

	private DateTime _temporaryZeroOffsetStartedAtUtc;

	private long _lastPolicyRevision = -1L;

	private bool _unavailable;

	private bool _disposed;

	private DateTime _lastPacketErrorAtUtc;

	private float _overlayOffset = float.NaN;

	private string _overlayLabel = string.Empty;

	internal bool TemporaryZeroOffsetActive => _temporaryZeroOffsetActive;

	internal float ActualYOffset
	{
		get
		{
			if (_temporaryZeroOffsetActive)
			{
				return 0f;
			}
			float movementYSubtract = _configuration.MovementYSubtract;
			Hook<ZoneClient.Delegates.SendPacket> hook = _hook;
			if (hook == null || !hook.IsEnabled || !float.IsFinite(movementYSubtract))
			{
				return 0f;
			}
			return Math.Clamp(movementYSubtract, -15f, 15f);
		}
	}

	public YAxisAdjustController(Configuration configuration, IObjectTable objects, IPartyList party, IPluginLog log)
	{
		_configuration = configuration;
		_objects = objects;
		_party = party;
		_log = log;
	}

	public void Update(in DeepDungeonStateSnapshot state)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		ExpireTemporaryZeroOffsetIfNeeded(DateTime.UtcNow);
		if (_temporaryZeroOffsetActive)
		{
			return;
		}
		if (state.IsValid && !state.IsTransitioning && state.Revision != _lastPolicyRevision)
		{
			_lastPolicyRevision = state.Revision;
			if (_configuration.AutoYAxisAdjustment)
			{
				float? num = DeepDungeonFloorClassifier.AutomaticYOffset(in state);
				if (num.HasValue)
				{
					float num2 = num.GetValueOrDefault();
					if (num2 != 0f && _configuration.MovementYDisableInParty && _party.Length > 1)
					{
						num2 = 0f;
					}
					if (_configuration.MovementYSubtract != num2)
					{
						SetOffset(num2);
					}
				}
			}
		}
		UpdateHookState();
	}

	internal void BeginTemporaryZeroOffset()
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		if (!_temporaryZeroOffsetActive)
		{
			_temporaryZeroOffsetActive = true;
			_temporaryZeroOffsetStartedAtUtc = DateTime.UtcNow;
		}
	}

	internal void EndTemporaryZeroOffset()
	{
		if (_temporaryZeroOffsetActive)
		{
			_temporaryZeroOffsetActive = false;
			_temporaryZeroOffsetStartedAtUtc = default(DateTime);
		}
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
			EndTemporaryZeroOffset();
		}
	}

	private void ExpireTemporaryZeroOffsetIfNeeded(DateTime utcNow)
	{
		if (_temporaryZeroOffsetActive
			&& (utcNow - _temporaryZeroOffsetStartedAtUtc).TotalSeconds >= TemporaryZeroOffsetTimeoutSeconds)
		{
			EndTemporaryZeroOffset();
		}
	}

	private unsafe void UpdateHookState()
	{
		float movementYSubtract = _configuration.MovementYSubtract;
		if (!float.IsFinite(movementYSubtract) || Math.Abs(movementYSubtract) <= 0.0001f)
		{
			_hook?.Dispose();
			_hook = null;
			_unavailable = false;
		}
		else
		{
			if (_hook != null || _unavailable)
			{
				return;
			}
			try
			{
				if (UpstreamOpcode.PositionUpdateOpcode <= 0 || UpstreamOpcode.PositionUpdateInstanceOpcode <= 0 || UpstreamOpcode.PositionUpdateOpcode == UpstreamOpcode.PositionUpdateInstanceOpcode)
				{
					throw new InvalidOperationException("Movement packet opcodes are unavailable.");
				}
				_hook = DService.Instance().Hook.HookFromMemberFunction<ZoneClient.Delegates.SendPacket>(typeof(ZoneClient.MemberFunctionPointers), "SendPacket", OnSendPacket);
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
				_log.Warning("[YAxis] Could not enable movement packet adjustment: " + ex.Message);
			}
		}
	}

	private unsafe bool OnSendPacket(ZoneClient* client, nint packet, uint a3, uint a4, bool prioritize)
	{
		try
		{
			if (!_temporaryZeroOffsetActive && packet != 0)
			{
				int num = *(ushort*)packet;
				if (num == UpstreamOpcode.PositionUpdateOpcode || num == UpstreamOpcode.PositionUpdateInstanceOpcode)
				{
					IPlayerCharacter localPlayer = _objects.LocalPlayer;
					if (localPlayer != null)
					{
						YAxisPacketAdjustment.TryAdjust(packet, num == UpstreamOpcode.PositionUpdateInstanceOpcode, _configuration.MovementYSubtract, localPlayer.Position);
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

	private void SetOffset(float offset)
	{
		if (_temporaryZeroOffsetActive)
		{
			return;
		}
		_configuration.MovementYSubtract = Math.Clamp(offset, -15f, 15f);
		_configuration.Save(_configuration.Fsd);
	}

	public void DrawOverlay()
	{
		float movementYSubtract = _configuration.MovementYSubtract;
		if (_disposed || !float.IsFinite(movementYSubtract) || Math.Abs(movementYSubtract) <= 0.0001f)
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
				_overlayLabel = $"{movementYSubtract:+0.0;-0.0} 米";
			}
			GuideTheme.DrawHeightBadge(localPlayer.Position + new Vector3(0f, 2.2f, 0f), _overlayLabel);
		}
	}

	public void DrawSettings(Action<uint> drawIcon)
	{
		GuideTheme.Section("高度偏移");
		float v = _configuration.MovementYSubtract;
		float em = ImGui.GetFontSize();
		float width = ImGui.GetContentRegionAvail().X - em;
		drawIcon(102);
		ImGui.AlignTextToFramePadding();
		ImGui.TextUnformatted("当前偏移");
		ImGui.SameLine(ImGui.GetCursorPosX() + width - em * 7);
		ImGui.TextColored(new Vector4(1f,.85f,.44f,1), $"{v:+0.0;-0.0;0.0} 米");
		ImGui.SetNextItemWidth(width - 2 * em);
		float track = ImGui.CalcItemWidth();
		if (ImGui.SliderFloat("米##YAxis", ref v, -15f, 15f, "%.1f"))
		{
			SetOffset(v);
		}
		GuideTheme.DrawFill(v, -15, 15, track);
		float start = ImGui.GetCursorPosX();
		ImGui.TextDisabled("-15");
		ImGui.SameLine(start + track / 2);
		ImGui.TextDisabled("0");
		ImGui.SameLine(start + track - 2 * em);
		ImGui.TextDisabled("+15");
		float buttonWidth = (width - ImGui.GetStyle().ItemSpacing.X * 2) / 3;
		if (GuideTheme.Bevel("##zero", "归零", buttonWidth, v == 0))
		{
			SetOffset(0f);
		}
		ImGui.SameLine();
		if (GuideTheme.Bevel("##height-7", "-7", buttonWidth, v == -7))
		{
			SetOffset(-7f);
		}
		ImGui.SameLine();
		if (GuideTheme.Bevel("##height+11", "+11", buttonWidth, v == +11))
		{
			SetOffset(11f);
		}
		ImGui.Spacing();
		ImGui.Separator();
		ImGui.Spacing();
		bool v2 = _configuration.AutoYAxisAdjustment;
		if (ImGui.Checkbox("进入深宫时自动设置偏移", ref v2))
		{
			_configuration.AutoYAxisAdjustment = v2;
			_lastPolicyRevision = -1L;
			_configuration.Save(_configuration.Fsd);
		}
		ImGui.BeginDisabled(!v2);
		ImGui.Indent();
		drawIcon(17);
		bool v3 = _configuration.MovementYDisableInParty;
		if (ImGui.Checkbox("组队时不自动偏移", ref v3))
		{
			_configuration.MovementYDisableInParty = v3;
			_lastPolicyRevision = -1L;
			_configuration.Save(_configuration.Fsd);
		}
		ImGui.Unindent();
		ImGui.EndDisabled();
		ImGui.Spacing();
	}

	public void Dispose()
	{
		if (!_disposed)
		{
			EndTemporaryZeroOffset();
			_hook?.Dispose();
			_hook = null;
			_disposed = true;
		}
	}
}
