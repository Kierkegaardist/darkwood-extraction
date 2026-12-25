using UnityEngine;

namespace DarkwoodExtraction.Plugin.Runtime
{
    /// <summary>Persistent host for the coordinator's update loop and for scene-loading coroutines.</summary>
    public sealed class ExtractionRunner : MonoBehaviour
    {
        public RaidCoordinator Coordinator { get; set; }

        private void Update()
        {
            Coordinator?.Tick();
        }

        /// <summary>Runs after this frame's combat and physics, so a fatal hit is already visible.</summary>
        private void LateUpdate()
        {
            Coordinator?.LateTick();
        }

        private void OnApplicationQuit()
        {
            Coordinator?.HandleApplicationQuit();
        }
    }
}
