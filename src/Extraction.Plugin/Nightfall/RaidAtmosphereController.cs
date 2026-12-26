using System;
using System.Collections.Generic;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Raid;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Nightfall
{
    using AmbientColor = global::AmbientColor;
    using CamMain = global::CamMain;
    using Core = global::Core;
    using Rain = global::Rain;
    using WorldChunk = global::WorldChunk;
    using WorldGenerator = global::WorldGenerator;
    using WorldGrid = global::WorldGrid;

    /// <summary>
    /// The look and sound of a raid's condition: ambient light, rain, lightning, fog and colour grading. Also owns the
    /// permanent swamp colours, because the camera has only one blend slot for both.
    /// </summary>
    internal sealed class RaidAtmosphereController
    {
        private const float SwampLutBlend = 0.65f;
        private const float FogLutBlend = 0.35f;

        /// <summary>Longer than any raid, in native minutes.</summary>
        private const float EndlessRain = 99999f;
        private const float RainRetrySeconds = 1f;
        private const string RainLoopId = "rain_heavy_outside";
        private const float MinLightningSeconds = 18f;
        private const float MaxLightningSeconds = 35f;

        private const string FogPrefabPath = "Prefabs/FX/Fog/fog_medium_randomWorld_act1biome1_01";
        private const string MutatedFogPrefabPath = "Prefabs/FX/Fog/fog_medium_randomWorld_mutated_01";
        private const int MaxFogPatches = 10;
        private const int FogSpotAttempts = 6;
        private const float FogScatter = 1000f;
        private const float FogInset = -200f;
        private const int FogSeedSalt = 0x464F4721;

        private const float DuskNightFromMinute = 1070f;
        private static readonly Color BloodMoon = new Color(0.16f, 0.03f, 0.03f);
        private static readonly Color FogTint = new Color(0.66f, 0.70f, 0.74f);
        private static readonly Color StormTint = new Color(0.74f, 0.78f, 0.84f);

        /// <summary>Read by the ambient patch, which has no instance to ask. Empty outside a raid.</summary>
        private static string _ambientConditionId = string.Empty;

        private readonly IDiagnosticsService _diagnostics;
        private readonly List<GameObject> _fogPatches = new List<GameObject>();
        private string _conditionId = string.Empty;
        private bool _rainStarted;
        private float _rainRetryTimer;
        private float _lightningTimer;

        /// <summary>The camera effect and texture in use; both null while nothing is applied.</summary>
        private AmplifyColorEffect _colorEffect;
        private Texture _lut;

        internal RaidAtmosphereController(IDiagnosticsService diagnostics)
        {
            _diagnostics = diagnostics;
        }

        /// <summary>Tints the daylight curve. Call before the raid clock starts, so its first refresh already uses it.</summary>
        internal void ApplyAmbientCondition(string conditionId)
        {
            _ambientConditionId = conditionId ?? string.Empty;
            RefreshAmbientColors();
        }

        /// <summary>
        /// Starts weather and colours. Call once the player is active: WorldGenerator.activatePlayer resets the blend.
        /// </summary>
        internal void StartAtmosphere(string conditionId, RaidDefinition raid, ISectorContainment sector, int worldSeed)
        {
            _conditionId = conditionId ?? string.Empty;
            Attempt("colours", () => ApplyLut(raid));
            if (Is(_conditionId, RaidConditionService.StormId))
            {
                _lightningTimer = NextLightningDelay();
                Attempt("rain", TryStartRain);
            }
            else if (Is(_conditionId, RaidConditionService.DenseFogId))
            {
                Attempt("fog", () => SpawnFog(raid, sector, worldSeed));
            }
        }

        internal void Tick(LightPhase lightPhase, float deltaTime)
        {
            if (deltaTime <= 0f || !Is(_conditionId, RaidConditionService.StormId))
                return;

            if (!_rainStarted)
            {
                _rainRetryTimer += deltaTime;
                if (_rainRetryTimer >= RainRetrySeconds)
                {
                    _rainRetryTimer = 0f;
                    TryStartRain();
                }
            }

            // By day the rain strikes by itself. After nightfall the raid clock only refreshes the light, which it never hears of.
            if (lightPhase != LightPhase.Night)
                return;
            _lightningTimer -= deltaTime;
            if (_lightningTimer > 0f)
                return;
            _lightningTimer = NextLightningDelay();
            CamMain cam = Singleton<CamMain>.Instance;
            if (cam != null && cam.lightning != null)
                cam.lightning.strike();
        }

        /// <summary>Safe to call repeatedly, and after the scene is gone. Every step runs even if another one fails.</summary>
        internal void Cleanup()
        {
            bool rained = _rainStarted;
            bool tinted = _ambientConditionId.Length > 0;
            _conditionId = string.Empty;
            _ambientConditionId = string.Empty;
            _rainStarted = false;
            _rainRetryTimer = 0f;
            _lightningTimer = 0f;

            if (rained)
            {
                Rain rain = Singleton<Rain>.Instance;
                if (rain != null)
                {
                    // hide() does nothing once the rain has stopped, so it goes first.
                    Attempt("hiding the rain", rain.hide);
                    Attempt("stopping the rain", rain.stopRain);
                }

                Attempt("stopping the rain sound", () => AudioController.Stop(RainLoopId, 1f));
            }

            foreach (GameObject patch in _fogPatches)
            {
                if (patch != null)
                    UnityEngine.Object.Destroy(patch);
            }

            _fogPatches.Clear();
            ResetLut();
            if (tinted)
                Attempt("restoring the light", RefreshAmbientColors);
        }

        /// <summary>
        /// Replaces the camera's fresh copy of the ambient curve with a tinted one. The entries are shared with the native
        /// prefab, so they are never changed themselves.
        /// </summary>
        internal static void TintAmbientColors(CamMain cam)
        {
            string condition = _ambientConditionId;
            bool fog = Is(condition, RaidConditionService.DenseFogId);
            bool storm = Is(condition, RaidConditionService.StormId);
            bool dusk = Is(condition, RaidConditionService.EarlyDuskId);
            if (cam == null || cam.ambientColors == null || (!fog && !storm && !dusk))
                return;

            List<AmbientColor> tinted = new List<AmbientColor>(cam.ambientColors.Count);
            foreach (AmbientColor source in cam.ambientColors)
            {
                Color color = source.color;
                if (fog)
                    color = Multiply(color, FogTint);
                else if (storm)
                    color = Multiply(color, StormTint);
                else if (source.time >= DuskNightFromMinute)
                    color = new Color(BloodMoon.r, BloodMoon.g, BloodMoon.b, color.a);
                tinted.Add(new AmbientColor { color = color, time = source.time });
            }

            cam.ambientColors = tinted;
        }

        private static Color Multiply(Color color, Color tint)
        {
            return new Color(color.r * tint.r, color.g * tint.g, color.b * tint.b, color.a);
        }

        /// <summary>Darkwood rebuilds the curve from its prefab here, and the patch then tints it.</summary>
        private static void RefreshAmbientColors()
        {
            CamMain cam = Singleton<CamMain>.Instance;
            if (cam != null)
                cam.setAmbientColors();
        }

        private void TryStartRain()
        {
            Rain rain = Singleton<Rain>.Instance;
            if (_rainStarted || rain == null)
                return;
            // Refuses underground, and does nothing when it already rains.
            rain.startRain(false, true);
            if (!rain.Raining)
                return;
            rain.duration = EndlessRain;
            _rainStarted = true;
            _diagnostics?.LogInfo("Atmosphere: the storm has started.");
        }

        private static float NextLightningDelay()
        {
            return UnityEngine.Random.Range(MinLightningSeconds, MaxLightningSeconds);
        }

        /// <summary>Blends the chapter 2 colours over the chapter 1 world. The swamp keeps its stronger blend in fog.</summary>
        private void ApplyLut(RaidDefinition raid)
        {
            bool swamp = raid != null && Is(raid.SectorId, EncounterDirector.SwampSectorId);
            if (!swamp && !Is(_conditionId, RaidConditionService.DenseFogId))
                return;

            CamMain cam = Singleton<CamMain>.Instance;
            AmplifyColorEffect effect = cam != null && cam.PostFXCam != null ? cam.PostFXCam.GetComponent<AmplifyColorEffect>() : null;
            if (effect == null || cam.chapter2AmplifyColorLutTexture == null)
            {
                _diagnostics?.LogWarning("Atmosphere: the chapter 2 colours are unavailable; keeping the native ones.");
                return;
            }

            _colorEffect = effect;
            _lut = cam.chapter2AmplifyColorLutTexture;
            effect.LutBlendTexture = _lut;
            effect.BlendAmount = swamp ? SwampLutBlend : FogLutBlend;
        }

        private void ResetLut()
        {
            AmplifyColorEffect effect = _colorEffect;
            Texture lut = _lut;
            _colorEffect = null;
            _lut = null;
            // Also null when the scene, and the camera with it, is already gone.
            if (effect == null)
                return;
            effect.BlendAmount = 0f;
            if (effect.LutBlendTexture == lut)
                effect.LutBlendTexture = null;
        }

        /// <summary>One patch per core chunk, up to the cap. Only scenery: a raid without them is still foggy.</summary>
        private void SpawnFog(RaidDefinition raid, ISectorContainment sector, int worldSeed)
        {
            WorldGenerator generator = WorldGenerator.Instance;
            if (raid == null || sector == null || generator == null)
                return;

            string path = Is(raid.SectorId, EncounterDirector.OldWoodsSector) ? MutatedFogPrefabPath : FogPrefabPath;
            GameObject prefab = Resources.Load<GameObject>(path);
            if (prefab == null)
            {
                _diagnostics?.LogWarning("Atmosphere: fog prefab '" + path + "' is missing; no fog patches.");
                return;
            }

            global::Biome.Type biome;
            SectorLayout.TryParseBiome(raid.BiomeTypeName, out biome);
            System.Random rng = new System.Random(worldSeed ^ FogSeedSalt);
            List<WorldChunk> chunks = new List<WorldChunk>(generator.getChunksOfBiome(biome));
            RaidWorldUtil.Shuffle(chunks, rng);
            foreach (WorldChunk chunk in chunks)
            {
                if (_fogPatches.Count >= MaxFogPatches)
                    break;
                if (chunk == null)
                    continue;

                BoxCollider box = chunk.GetComponent<BoxCollider>();
                Vector3 center = box != null && box.bounds.size.x > 1000f ? box.bounds.center : chunk.transform.position;
                for (int attempt = 0; attempt < FogSpotAttempts; attempt++)
                {
                    float x = center.x + RaidWorldUtil.Range(rng, -FogScatter, FogScatter);
                    float z = center.z + RaidWorldUtil.Range(rng, -FogScatter, FogScatter);
                    if (!sector.IsPointInCoreSector(x, z, FogInset))
                        continue;
                    SpawnFogPatch(prefab, new Vector3(x, Core.getYpos(PosType.fog, false), z));
                    break;
                }
            }

            _diagnostics?.LogInfo("Atmosphere: " + _fogPatches.Count + " fog patches.");
        }

        private void SpawnFogPatch(GameObject prefab, Vector3 position)
        {
            GameObject patch = UnityEngine.Object.Instantiate(prefab, position, prefab.transform.rotation);
            patch.name = "ExtractionFogPatch";
            _fogPatches.Add(patch);
            // Fog must never stop the player or a bullet.
            foreach (Collider collider in patch.GetComponentsInChildren<Collider>(true))
            {
                if (!collider.isTrigger)
                    collider.enabled = false;
            }

            if (Singleton<WorldGrid>.Instance != null)
                Singleton<WorldGrid>.Instance.registerToNode(patch, WorldGrid.Cullable.Type.normal);
        }

        private void Attempt(string what, Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                // Weather is decoration; the raid goes on without it.
                _diagnostics?.LogWarning("Atmosphere: " + what + " failed: " + ex.Message);
            }
        }

        private static bool Is(string id, string expected)
        {
            return string.Equals(id, expected, StringComparison.OrdinalIgnoreCase);
        }
    }
}
