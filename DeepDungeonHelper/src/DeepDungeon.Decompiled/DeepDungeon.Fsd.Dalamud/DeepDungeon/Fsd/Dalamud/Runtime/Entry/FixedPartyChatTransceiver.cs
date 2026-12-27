#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.Chat;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Party;
using Dalamud.Game.Text;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using OmenTools.OmenService;
using OmenTools.OmenService.Abstractions;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Entry;

/// <summary>
/// Party-chat transport for the fixed-party handshake. Sender identity is
/// checked against the live PartyList names, never trusted from the payload.
/// </summary>
internal sealed class FixedPartyChatTransceiver : IDisposable
{
	private readonly Action<string, FixedPartyChatKind> _onMessage;
	private readonly Action<string, FixedPartyChatKind, ulong>? _onContentMessage;
	private DateTime _lastDiagnosticAtUtc = DateTime.MinValue;
	private DateTime _lastReadySentAtUtc = DateTime.MinValue;
	private DateTime _lastPingSentAtUtc = DateTime.MinValue;
	private bool _disposed;

	public FixedPartyChatTransceiver(Action<string, FixedPartyChatKind> onMessage) : this((sender, kind, _) => onMessage(sender, kind))
	{
	}

	public FixedPartyChatTransceiver(Action<string, FixedPartyChatKind, ulong> onMessage)
	{
		_onContentMessage = onMessage;
		_onMessage = (sender, kind) => onMessage(sender, kind, 0uL);
		Service.Chat.ChatMessage += OnChatMessage;
	}

	public bool SendReady(DateTime now, ulong contentId = 0uL)
	{
		if (now - _lastReadySentAtUtc < TimeSpan.FromSeconds(3.0))
		{
			return false;
		}
		if (Send(FixedPartyChatProtocol.FormatReady(contentId)))
		{
			_lastReadySentAtUtc = now;
			return true;
		}
		return false;
	}

	public bool SendPing(DateTime now)
	{
		if (now - _lastPingSentAtUtc < TimeSpan.FromSeconds(8.0))
		{
			return false;
		}
		if (Send(FixedPartyChatProtocol.PingMarker))
		{
			_lastPingSentAtUtc = now;
			return true;
		}
		return false;
	}

	internal static bool Send(string marker)
	{
		try
		{
			// Use the repository's already-verified native chat-box wrapper
			// (FsdEngine already falls back to this exact OmenTools helper). Unlike
			// CommandManager.ProcessCommand, this enters the game chat box and works
			// for native /p (party) commands.
			OmenServiceBase<ChatManager>.Instance().SendMessage("/p " + marker);
			return true;
		}
		catch (Exception ex)
		{
			Service.Log.Warning("[FixedParty] party chat send failed: " + ex.Message);
			return false;
		}
	}

	private void OnChatMessage(IChatMessage message)
	{
		if (_disposed)
		{
			return;
		}
		try
		{
			string rawMessage = message.Message?.TextValue ?? string.Empty;
			bool marker = rawMessage.Contains("[DDH:", StringComparison.Ordinal);
			bool isParty = message.LogKind == XivChatType.Party || message.LogKind == XivChatType.CrossParty;
			bool parsed = FixedPartyChatProtocol.TryParse(rawMessage, out FixedPartyChatKind kind, out ulong readyContentId);
			if (marker && DateTime.UtcNow - _lastDiagnosticAtUtc >= TimeSpan.FromSeconds(1.0))
			{
				_lastDiagnosticAtUtc = DateTime.UtcNow;
				Service.Log.Info($"[FixedParty] chat rx logKind={message.LogKind}({(int)message.LogKind}) rawSender={message.Sender?.TextValue} rawMessage={rawMessage} party={isParty} parsed={parsed}");
			}
			if (!isParty || !parsed)
			{
				return;
			}
			if (kind == FixedPartyChatKind.Ping)
			{
				_onContentMessage?.Invoke(string.Empty, kind, 0uL);
				return;
			}
			if (readyContentId != 0uL)
			{
				// New protocol: the body carries the authoritative ContentId.
				// Do not depend on Sender icons/server suffixes at all.
				_onContentMessage?.Invoke(string.Empty, kind, readyContentId);
				return;
			}
			string sender = message.Sender?.TextValue ?? string.Empty;
			string cleanedSender = FixedPartyChatIdentity.Normalize(sender);
			bool member = false;
			string canonicalName = string.Empty;
			List<string> partyMembers = new List<string>();
			for (int i = 0; i < Service.PartyList.Length; i++)
			{
				IPartyMember? partyMember = Service.PartyList[i];
				if (partyMember == null) continue;
				partyMembers.Add(partyMember.Name.TextValue);
				if (!member && FixedPartyChatIdentity.MatchesMember(sender, partyMember.Name.TextValue, partyMember.World.Value.Name.ToString()))
				{
					member = true;
					canonicalName = partyMember.Name.TextValue;
				}
			}
			if (!member)
			{
				if (message.Message?.TextValue?.Contains("[DDH:", StringComparison.Ordinal) == true)
				{
					Service.Log.Info($"[FixedParty] chat sender rejected logKind={message.LogKind} rawSender={sender} cleanedSender={cleanedSender} partyMembers={string.Join(",", partyMembers)}");
				}
				return;
			}
			// Hand the canonical PartyList name to the handshake state. The raw
			// SeString may contain squad icons/server suffixes and must not become
			// a different ready key.
			_onContentMessage?.Invoke(canonicalName, kind, 0uL);
		}
		catch (Exception ex)
		{
			Service.Log.Warning("[FixedParty] party chat receive failed: " + ex.Message);
		}
	}

	public void Dispose()
	{
		if (!_disposed)
		{
			_disposed = true;
			Service.Chat.ChatMessage -= OnChatMessage;
		}
	}
}
