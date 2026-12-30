using System.Collections.Generic;

namespace DeepDungeon.SmartDiveTp
{
    /// <summary>
    /// Configuration consumed by <see cref="SmartDiveTpService"/>.
    /// DDH can map these properties from FsdSettings.
    /// </summary>
    public sealed class SmartDiveTpOptions
    {
        public bool Enabled { get; set; }

        public SmartDiveTpOptions Clone()
        {
            return new SmartDiveTpOptions
            {
                Enabled = Enabled
            };
        }
    }
}
