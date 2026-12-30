using System;
using System.Numerics;

namespace DeepDungeon.SmartDiveTp
{
    /// <summary>
    /// Standalone smart dive teleport state machine.
    /// No Dalamud/DDH dependencies; callers must run public entry points on the framework thread,
    /// or use Queue* methods to defer safely.
    /// </summary>
    public sealed class SmartDiveTpService
    {
        private const float FloorProbeDistance = 1000f;
        private const float GroundDropThreshold = 1f;
        private static readonly TimeSpan DismountDelay = TimeSpan.FromMilliseconds(1200);

        private readonly ISmartDiveTpEnvironment _environment;
        private readonly Func<SmartDiveTpOptions?> _optionsProvider;
        private readonly object _opcodeGate = new object();
        private bool _startOpcodeResolved;
        private bool _endOpcodeResolved;
        private int _startOpcode;
        private int _endOpcode;

        public SmartDiveTpService(
            ISmartDiveTpEnvironment environment,
            Func<SmartDiveTpOptions?> optionsProvider)
        {
            _environment = environment ?? throw new ArgumentNullException(nameof(environment));
            _optionsProvider = optionsProvider ?? throw new ArgumentNullException(nameof(optionsProvider));
        }

        /// <summary>
        /// Queue the smart teleport decision onto the framework thread if needed.
        /// </summary>
        public SmartDiveTeleportResult QueueSmartTeleport(Vector3 target)
        {
            if (_environment.IsOnFrameworkThread)
            {
                return TeleportSmart(target);
            }

            _environment.ScheduleOnFrameworkThread(TimeSpan.Zero, () => TeleportSmart(target));
            return SmartDiveTeleportResult.Queued;
        }

        /// <summary>
        /// Queue a forced packet teleport onto the framework thread if needed.
        /// </summary>
        public SmartDiveTeleportResult QueueDivePacketTeleport(Vector3 target)
        {
            if (_environment.IsOnFrameworkThread)
            {
                return TeleportByDivePacket(target);
            }

            _environment.ScheduleOnFrameworkThread(TimeSpan.Zero, () => TeleportByDivePacket(target));
            return SmartDiveTeleportResult.Queued;
        }

        /// <summary>
        /// XTP TeleportSmartInZone: pick packet dive teleport or normal teleport.
        /// </summary>
        public SmartDiveTeleportResult TeleportSmart(Vector3 target)
        {
            if (!_environment.IsOnFrameworkThread)
            {
                return SmartDiveTeleportResult.NotOnFrameworkThread;
            }

            if (!_environment.TryGetLocalPlayer(out SmartDivePlayerState player))
            {
                return SmartDiveTeleportResult.NoLocalPlayer;
            }

            if (!ValidateTeleport(in player, target))
            {
                return SmartDiveTeleportResult.Blocked;
            }

            SmartDiveTpOptions options = _optionsProvider() ?? new SmartDiveTpOptions();
            SmartDiveDecisionInput input = new SmartDiveDecisionInput(
                options.Enabled,
                player.Position,
                target);
            SmartDiveDecision decision = SmartDiveTpPolicy.Decide(in input);

            if (!decision.UseDivePacket)
            {
                _environment.TeleportBySetPosition(target);
                return SmartDiveTeleportResult.UsedNormalTeleport;
            }

            return TeleportByDivePacketCore(in player, target);
        }

        /// <summary>
        /// XTP TeleportMeByDivePacket: forced packet dive teleport, bypassing smart thresholds.
        /// </summary>
        public SmartDiveTeleportResult TeleportByDivePacket(Vector3 target)
        {
            if (!_environment.IsOnFrameworkThread)
            {
                return SmartDiveTeleportResult.NotOnFrameworkThread;
            }

            if (!_environment.TryGetLocalPlayer(out SmartDivePlayerState player))
            {
                return SmartDiveTeleportResult.NoLocalPlayer;
            }

            if (!ValidateTeleport(in player, target))
            {
                return SmartDiveTeleportResult.Blocked;
            }

            return TeleportByDivePacketCore(in player, target);
        }

        /// <summary>Clear cached opcode scans, e.g. after a client/game update.</summary>
        public void ResetOpcodeCache()
        {
            lock (_opcodeGate)
            {
                _startOpcodeResolved = false;
                _endOpcodeResolved = false;
                _startOpcode = 0;
                _endOpcode = 0;
            }
        }

        private SmartDiveTeleportResult TeleportByDivePacketCore(
            in SmartDivePlayerState player,
            Vector3 target)
        {
            if (player.Mounted || player.InFlight)
            {
                _environment.NotifyUser(SmartDiveUserMessage.GroundingFirst);

                if (_environment.TryFindFloorBelow(player.Position, FloorProbeDistance, out Vector3 floor) &&
                    floor.Y < player.Position.Y - GroundDropThreshold)
                {
                    _environment.SetFlyDiveCoordinates(floor);
                }

                if (player.Mounted)
                {
                    _environment.RequestDismount();
                }

                _environment.ScheduleOnFrameworkThread(
                    DismountDelay,
                    () => RetrySendAfterGrounding(target));
                return SmartDiveTeleportResult.ScheduledAfterGrounding;
            }

            return SendDivePacket(target);
        }

        private void RetrySendAfterGrounding(Vector3 target)
        {
            if (!_environment.IsOnFrameworkThread)
            {
                _environment.ScheduleOnFrameworkThread(
                    TimeSpan.Zero,
                    () => RetrySendAfterGrounding(target));
                return;
            }

            if (!_environment.TryGetLocalPlayer(out SmartDivePlayerState player))
            {
                return;
            }

            if (player.Mounted)
            {
                _environment.NotifyUser(SmartDiveUserMessage.StillMountedAfterDelay);
                _environment.Log(
                    SmartDiveLogLevel.Warning,
                    "[SmartDiveTP] Still mounted after the 1.2s delay; packet not sent.");
                return;
            }

            if (!ValidateTeleport(in player, target))
            {
                return;
            }

            SendDivePacket(target);
        }

        private bool ValidateTeleport(in SmartDivePlayerState player, Vector3 target)
        {
            if (_environment.AllowTeleport(in player, target, out string? denialReason))
            {
                return true;
            }

            _environment.NotifyUser(SmartDiveUserMessage.TeleportBlocked, denialReason);
            _environment.Log(
                SmartDiveLogLevel.Warning,
                "[SmartDiveTP] Teleport vetoed by host safety gate: " + (denialReason ?? "unspecified"));
            return false;
        }

        private SmartDiveTeleportResult SendDivePacket(Vector3 target)
        {
            if (!_environment.TryGetLocalPlayer(out SmartDivePlayerState player))
            {
                return SmartDiveTeleportResult.NoLocalPlayer;
            }

            int opcode = player.Diving
                ? ResolveStartOpcode()
                : ResolveEndOpcode();
            if (opcode == 0)
            {
                _environment.NotifyUser(SmartDiveUserMessage.OpcodeUnavailable);
                _environment.Log(
                    SmartDiveLogLevel.Error,
                    "[SmartDiveTP] Dive packet opcode signature was not found for this client build.");
                return SmartDiveTeleportResult.OpcodeUnavailable;
            }

            byte[] packet = player.Diving
                ? SmartDiveTpPackets.BuildDiveStartPacket(opcode, target, player.Rotation)
                : SmartDiveTpPackets.BuildDiveTpPacket(opcode, target, player.Rotation, player.Mounted);
            if (packet.Length == 0)
            {
                _environment.NotifyUser(SmartDiveUserMessage.OpcodeUnavailable);
                return SmartDiveTeleportResult.OpcodeUnavailable;
            }

            if (!_environment.TrySendPacket(packet, out string? error))
            {
                _environment.NotifyUser(SmartDiveUserMessage.PacketSendFailed, error);
                _environment.Log(
                    SmartDiveLogLevel.Error,
                    "[SmartDiveTP] Packet send failed: " + (error ?? "unknown error"));
                return SmartDiveTeleportResult.SendFailed;
            }

            _environment.Log(
                SmartDiveLogLevel.Debug,
                $"[SmartDiveTP] Sent {packet.Length}-byte packet (diving={player.Diving}, mounted={player.Mounted}).");
            return SmartDiveTeleportResult.Sent;
        }

        private int ResolveStartOpcode()
        {
            lock (_opcodeGate)
            {
                if (!_startOpcodeResolved)
                {
                    _startOpcode = _environment.ScanOpcode(SmartDiveTpSignatures.DiveStart);
                    _startOpcodeResolved = true;
                }

                return _startOpcode;
            }
        }

        private int ResolveEndOpcode()
        {
            lock (_opcodeGate)
            {
                if (!_endOpcodeResolved)
                {
                    _endOpcode = _environment.ScanOpcode(SmartDiveTpSignatures.DiveEnd);
                    _endOpcodeResolved = true;
                }

                return _endOpcode;
            }
        }
    }
}
