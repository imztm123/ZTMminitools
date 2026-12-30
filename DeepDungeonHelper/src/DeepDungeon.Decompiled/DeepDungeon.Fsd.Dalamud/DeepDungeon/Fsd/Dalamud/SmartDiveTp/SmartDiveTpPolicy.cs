using System;
using System.Numerics;

namespace DeepDungeon.SmartDiveTp
{
    public enum SmartDiveDecisionReason
    {
        UseDivePacket,
        Disabled,
        VerticalOnly,
        TooClose
    }

    public readonly struct SmartDiveDecision
    {
        public bool UseDivePacket { get; }
        public SmartDiveDecisionReason Reason { get; }

        public SmartDiveDecision(bool useDivePacket, SmartDiveDecisionReason reason)
        {
            UseDivePacket = useDivePacket;
            Reason = reason;
        }
    }

    public readonly struct SmartDiveDecisionInput
    {
        public bool Enabled { get; }
        public Vector3 Origin { get; }
        public Vector3 Target { get; }

        public SmartDiveDecisionInput(bool enabled, Vector3 origin, Vector3 target)
        {
            Enabled = enabled;
            Origin = origin;
            Target = target;
        }
    }

    /// <summary>
    /// Overworld smart-dive geometry policy.
    /// Adaptation notes vs XTP 7.0.0.29:
    /// - XTP's deep-dungeon TerritoryIntendedUse whitelist and its RowId==61/96m special
    ///   case are intentionally removed: this feature is for overworld travel only.
    /// - The instance/deep-dungeon veto lives in ISmartDiveTpEnvironment.AllowTeleport,
    ///   so it is enforced even for forced packet teleports.
    /// - XTP's vertical-only and 2.83m minimum-distance checks are preserved.
    /// </summary>
    public static class SmartDiveTpPolicy
    {
        public const float MinimumDistanceSquared = 8f;
        public const float OnlyYHorizontalTolerance = 2f;
        public const float OnlyYVerticalTolerance = 0.0001f;

        public static SmartDiveDecision Decide(in SmartDiveDecisionInput input)
        {
            if (!input.Enabled)
            {
                return new SmartDiveDecision(false, SmartDiveDecisionReason.Disabled);
            }

            if (IsOnlyYAxisChanged(
                    input.Origin,
                    input.Target,
                    OnlyYHorizontalTolerance,
                    OnlyYVerticalTolerance))
            {
                return new SmartDiveDecision(false, SmartDiveDecisionReason.VerticalOnly);
            }

            if (Vector3.DistanceSquared(input.Origin, input.Target) < MinimumDistanceSquared)
            {
                return new SmartDiveDecision(false, SmartDiveDecisionReason.TooClose);
            }

            return new SmartDiveDecision(true, SmartDiveDecisionReason.UseDivePacket);
        }

        public static bool IsOnlyYAxisChanged(
            Vector3 origin,
            Vector3 target,
            float xzTolerance = OnlyYHorizontalTolerance,
            float yTolerance = OnlyYVerticalTolerance)
        {
            return Math.Abs(origin.X - target.X) < xzTolerance
                && Math.Abs(origin.Z - target.Z) < xzTolerance
                && Math.Abs(origin.Y - target.Y) >= yTolerance;
        }
    }
}
