using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Raids;

namespace DarkwoodExtraction.Plugin.Raid
{
    /// <summary>Unseals approved raid locations before sector capture, then neutralises stations, NPCs, triggers and keyed locks.</summary>
    public sealed class RaidSceneSanitizer : IRaidSceneSanitizer
    {
        private readonly IDiagnosticsService _diagnostics;

        public RaidSceneSanitizer(IDiagnosticsService diagnostics)
        {
            _diagnostics = diagnostics;
        }

        public void UnsealApprovedLocations(RaidDefinition raid)
        {
            // Implemented in M5-B.
        }

        public void SanitizeRaidWorld(long sessionGenerationId, RaidDefinition raid, ISectorContainment sector)
        {
            // Implemented in M5-B.
        }

        public void Cleanup()
        {
        }
    }
}
