using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Raids;

namespace DarkwoodExtraction.Plugin.Darkwood.World
{
    /// <summary>Builds custom single-biome 7x7 chunk grids and scene-local Biome clones before world generation.</summary>
    public sealed class RaidWorldLayoutService : IRaidWorldLayoutService
    {
        private readonly IDiagnosticsService _diagnostics;

        public RaidWorldLayoutService(IDiagnosticsService diagnostics)
        {
            _diagnostics = diagnostics;
        }

        public bool TryPrepareCustomWorldGeneration(object worldGenerator, RaidDefinition raid, int worldSeed)
        {
            // Implemented in M5-A.
            return false;
        }

        public void Cleanup()
        {
        }
    }
}
