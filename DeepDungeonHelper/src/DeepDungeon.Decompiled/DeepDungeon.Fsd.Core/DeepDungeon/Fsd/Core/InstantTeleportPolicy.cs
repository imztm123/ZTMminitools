using System;
using System.Buffers.Binary;
using System.Numerics;

namespace DeepDungeon.Fsd.Core;

public enum InstantTeleportCommandDisposition
{
	PassThrough,
	Intercept,
	SuppressDuplicate
}

// Pure state and packet rules for the optional "Instant teleport" assist. The
// runtime controller owns the native hooks; this class makes the lifecycle and
// packet layout testable without a running game client.
public sealed class InstantTeleportSession
{
	public const long RequestTimeoutMs = 8000;

	public bool Active { get; private set; }

	public long StartedAt { get; private set; }

	// Kept stable across Clear so the already-scheduled continuation remains
	// valid after a normal completion. A new teleport or a full reload bumps it.
	public int Epoch { get; private set; }

	public InstantTeleportCommandDisposition ObserveCommand(uint command, bool enabled, bool playerAvailable, bool transitioning, long now)
	{
		if (Active && now - StartedAt >= RequestTimeoutMs)
		{
			Active = false;
		}
		if (command is InstantTeleportPolicy.StartTerritoryTransportCommand or InstantTeleportPolicy.CancelTeleportCommand)
		{
			Active = false;
			return InstantTeleportCommandDisposition.PassThrough;
		}
		if (!InstantTeleportPolicy.IsTeleportCommand(command))
		{
			return InstantTeleportCommandDisposition.PassThrough;
		}
		if (Active)
		{
			return InstantTeleportCommandDisposition.SuppressDuplicate;
		}
		if (!enabled || !playerAvailable || transitioning)
		{
			return InstantTeleportCommandDisposition.PassThrough;
		}
		Active = true;
		StartedAt = now;
		Epoch++;
		return InstantTeleportCommandDisposition.Intercept;
	}

	public bool ObserveState(long now, bool transitioning, bool territoryChanged)
	{
		if (!Active)
		{
			return false;
		}
		if (!transitioning && !territoryChanged && now - StartedAt < RequestTimeoutMs)
		{
			return false;
		}
		Active = false;
		return true;
	}

	public bool ObserveLogMessage(uint id)
	{
		if (!Active || !InstantTeleportPolicy.IsTeleportFailureLog(id))
		{
			return false;
		}
		Active = false;
		return true;
	}

	public bool ObserveCommandResult(bool accepted)
	{
		if (!Active || accepted)
		{
			return false;
		}
		Active = false;
		return true;
	}

	public bool IsCurrent(int epoch) => Active && Epoch == epoch;

	// A normal clear leaves Epoch untouched: no new attempt has started and
	// the old scheduled callback is already invalid because Active is false.
	public void Clear() => Active = false;

	// Called when the owning controller is unloaded. A callback from the old
	// plugin generation must not affect a newly loaded controller.
	public void Reset()
	{
		Active = false;
		Epoch++;
	}
}

public static class InstantTeleportPolicy
{
	// ExecuteCommandFlag values used by the aetheryte teleport command family.
	public const uint StartTerritoryTransportCommand = 201u;
	public const uint TeleportCommand = 202u;
	public const uint CancelTeleportCommand = 204u;
	public const uint TeleportToFriendHouseCommand = 211u;

	// ActionType.Action / action 5 is the transient action emitted around a
	// teleport request. Suppress it only while our instant-teleport sequence is
	// active; it is not a normal player action that this feature should alter.
	public const int SuppressedActionType = 1;
	public const uint SuppressedActionId = 5u;

	// OmenTools' PositionUpdatePacket uses a 40-byte payload field and a
	// 48+ byte packet containing a Vector3 at offset 40.
	public const int PositionUpdatePayloadLength = 40;
	public const int PositionUpdatePacketSize = 52;

	public static bool IsTeleportCommand(uint command) =>
		command is TeleportCommand or TeleportToFriendHouseCommand;

	public static bool IsTeleportFailureLog(uint id) =>
		id == 4000u || id is >= 1661u and <= 1672u;

	public static bool ShouldSuppressPositionUpdate(bool active, bool injecting, int opcode, int positionUpdateOpcode) =>
		active && !injecting && positionUpdateOpcode > 0 && opcode == positionUpdateOpcode;

	public static bool ShouldSuppressTransientAction(bool active, int actionType, uint actionId) =>
		active && actionType == SuppressedActionType && actionId == SuppressedActionId;

	// Mirrors OmenTools.Info.Game.Packets.Upstream.PositionUpdatePacket's
	// explicit layout (rotation at 32, move at 36, position at 40).
	// moveTypeState is the high 16-bit zone movement state used by DR's
	// MovementManager.GetMoveType: base NormalMove0 (0) plus state << 16.
	public static byte[] BuildPositionUpdatePacket(int opcode, float rotation, Vector3 position, uint moveTypeState = 0)
	{
		if (opcode <= 0 || !float.IsFinite(rotation) ||
			!float.IsFinite(position.X) || !float.IsFinite(position.Y) || !float.IsFinite(position.Z))
		{
			return Array.Empty<byte>();
		}
		var packet = new byte[PositionUpdatePacketSize];
		BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(0, 4), opcode);
		BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(8, 4), PositionUpdatePayloadLength);
		BinaryPrimitives.WriteSingleLittleEndian(packet.AsSpan(32, 4), rotation);
		BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(36, 4), moveTypeState & 0xFFFF0000u);
		BinaryPrimitives.WriteSingleLittleEndian(packet.AsSpan(40, 4), position.X);
		BinaryPrimitives.WriteSingleLittleEndian(packet.AsSpan(44, 4), position.Y);
		BinaryPrimitives.WriteSingleLittleEndian(packet.AsSpan(48, 4), position.Z);
		return packet;
	}
}
