using System.Numerics;

namespace DeepDungeon.SmartDiveTp
{
    public readonly struct SmartDivePlayerState
    {
        public Vector3 Position { get; }
        public float Rotation { get; }
        public bool Mounted { get; }
        public bool InFlight { get; }
        public bool Diving { get; }

        public SmartDivePlayerState(
            Vector3 position,
            float rotation,
            bool mounted,
            bool inFlight,
            bool diving)
        {
            Position = position;
            Rotation = rotation;
            Mounted = mounted;
            InFlight = inFlight;
            Diving = diving;
        }
    }

    public enum SmartDiveTeleportResult
    {
        Sent,
        ScheduledAfterGrounding,
        Queued,
        UsedNormalTeleport,
        NotOnFrameworkThread,
        NoLocalPlayer,
        Blocked,
        OpcodeUnavailable,
        SendFailed,
        StillMounted
    }

    public enum SmartDiveLogLevel
    {
        Debug,
        Warning,
        Error
    }

    public enum SmartDiveUserMessage
    {
        GroundingFirst,
        StillMountedAfterDelay,
        PacketSendFailed,
        OpcodeUnavailable,
        TeleportBlocked
    }
}
