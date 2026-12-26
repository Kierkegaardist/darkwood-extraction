using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Raids;

namespace DarkwoodExtraction.Plugin.Raid
{
    /// <summary>Spawns unmarked exploratory field stashes guarded by stationed defenders across core raid chunks.</summary>
    public sealed class FieldCacheService : IFieldCacheService
    {
        private readonly IDiagnosticsService _diagnostics;

        public FieldCacheService(IDiagnosticsService diagnostics)
        {
            _diagnostics = diagnostics;
        }

        public int ActiveCacheCount { get; private set; }

        public void InitializeForSession(
            long sessionGenerationId, RaidDefinition raid, int worldSeed, ISectorContainment sector,
            ILandmarkReservationRegistry reservations, ILootService loot)
        {
            // Implemented in M5-C.
        }

        public void OnCacheInteracted(long sessionGenerationId, string targetId)
        {
            // Implemented in M5-C.
        }

        public void Tick(long sessionGenerationId, float deltaTime)
        {
            // Implemented in M5-C.
        }

        public void Cleanup()
        {
            ActiveCacheCount = 0;
        }
    }
}
