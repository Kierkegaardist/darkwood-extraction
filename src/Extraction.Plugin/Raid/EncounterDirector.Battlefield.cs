using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Hideout;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Core = global::Core;
    using PosType = global::PosType;

    /// <summary>What the war between the last raid and this one has left at the areas: the men who fell there, and blood.</summary>
    public sealed partial class EncounterDirector
    {
        private const int BattleSeedSalt = 0x42544C46;
        private const float BattleNear = 150f;
        private const float BattleFar = 650f;
        private const float BattleSpread = 220f;
        private const float BodySpacing = 70f;
        private const int BattleTries = 80;
        private const int LoneStains = 3;
        private const string BodyModels = "Prefabs/Characters/";

        private GameObject _battleRoot;

        internal void SpawnBattlefields(long sessionGenerationId, Vector3 spawn, int worldSeed)
        {
            if (sessionGenerationId != _sessionId || _raid == null || _areas.Count == 0)
                return;
            CleanupBattlefields();
            _rng = new System.Random(worldSeed ^ BattleSeedSalt);
            List<string> placed = new List<string>();
            foreach (PlacedArea one in _areas.Where(one => one.Area.Fought))
            {
                Vector3 middle;
                RaidCamp ruin;
                // They fell where they had their outpost.
                if (_ruins.TryGetValue(one.Area.LandmarkId, out ruin))
                    middle = ruin.Fire;
                else if (!TryFindBattlefield(one.Center, spawn, out middle))
                {
                    placed.Add(one.Area.LandmarkId + "=no room");
                    continue;
                }

                if (_battleRoot == null)
                    _battleRoot = new GameObject("DWX_Battlefields");
                List<FallenMan> dead = new List<FallenMan>(one.Area.Fallen);
                if (one.Area.Holder == WarPolicy.Mutants || one.Area.TakenFrom == WarPolicy.Mutants || one.Area.Rival == WarPolicy.Mutants)
                    AddBeasts(dead);
                List<Vector3> spots = new List<Vector3>();
                int bodies = 0;
                int searchable = 0;
                bool looted = true;
                foreach (FallenMan man in dead)
                {
                    Vector3 spot;
                    if (!TryFindBodySpot(middle, spots, out spot))
                        continue;
                    spots.Add(spot);
                    Stain(spot);
                    if (!LayDown(man, spot))
                        continue;
                    bodies++;
                    // At most one of them still has something on him.
                    if (RaidEncounterIdentity.IsHumanPrefab(man.Model) && LeaveBody(one.Area, spot, searchable, ref looted))
                        searchable++;
                }

                for (int i = 0; i < LoneStains; i++)
                {
                    Vector3 spot;
                    if (TryFindBodySpot(middle, spots, out spot))
                        Stain(spot);
                }

                placed.Add(one.Area.LandmarkId + "=" + bodies + "/" + dead.Count + " bodies" + ", " + searchable + " to search" + (looted ? string.Empty : " + loot")
                    + " at " + Mathf.RoundToInt(middle.x) + "," + Mathf.RoundToInt(middle.z));
            }

            _diagnostics?.RecordCheck("encounters", "battlefields", true, placed.Count + "; " + string.Join(", ", placed.ToArray()));
        }

        private void CleanupBattlefields()
        {
            if (_battleRoot != null)
                UnityEngine.Object.Destroy(_battleRoot);
            _battleRoot = null;
        }

        private void AddBeasts(List<FallenMan> dead)
        {
            List<string> models = (_raid.DaytimePatrols ?? new List<DaytimePatrolGroupConfig>())
                .Where(p => p != null && !LandmarkEncounterPolicy.IsHumanRole(p.Role) && p.Prefabs != null).SelectMany(p => p.Prefabs).ToList();
            for (int n = models.Count == 0 ? 0 : _rng.Next(1, 3); n > 0; n--)
                dead.Add(new FallenMan { Model = models[_rng.Next(models.Count)] });
        }

        private bool TryFindBattlefield(Vector3 center, Vector3 spawn, out Vector3 middle)
        {
            for (int i = 0; i < BattleTries; i++)
            {
                middle = Around(center, BattleNear, BattleFar);
                if (IsUsable(middle, spawn) && IsClearOfExtracts(middle, BattleSpread))
                    return true;
            }

            middle = Vector3.zero;
            return false;
        }

        private bool TryFindBodySpot(Vector3 middle, List<Vector3> taken, out Vector3 spot)
        {
            for (int i = 0; i < 24; i++)
            {
                spot = Around(middle, 0f, BattleSpread);
                Vector3 here = spot;
                if (IsUsable(spot, middle) && taken.TrueForAll(other => RaidWorldUtil.FlatDistance(other, here) >= BodySpacing))
                    return true;
            }

            spot = Vector3.zero;
            return false;
        }

        private Vector3 Around(Vector3 center, float near, float far)
        {
            float angle = RaidWorldUtil.Range(_rng, 0f, Mathf.PI * 2f);
            float radius = RaidWorldUtil.Range(_rng, near, far);
            Vector3 spot = center + new Vector3(Mathf.Cos(angle) * radius, 0f, Mathf.Sin(angle) * radius);
            spot.y = Core.getYpos(PosType.character, false);
            return spot;
        }

        /// <summary>Only the last picture of his death: nobody to fight or count.</summary>
        private bool LayDown(FallenMan man, Vector3 spot)
        {
            GameObject prefab = Resources.Load(BodyModels + man.Model) as GameObject;
            tk2dSpriteAnimator animator = prefab != null ? prefab.GetComponent<tk2dSpriteAnimator>() : null;
            tk2dSprite source = prefab != null ? prefab.GetComponent<tk2dSprite>() : null;
            if (animator == null || animator.Library == null || source == null)
                return false;
            List<tk2dSpriteAnimationClip> deaths = new[] { "Death1", "Death2", "Death3" }.Select(name => animator.Library.GetClipByName(name))
                .Where(clip => clip != null && !clip.Empty).ToList();
            if (deaths.Count == 0)
                return false;
            tk2dSpriteAnimationClip death = deaths[_rng.Next(deaths.Count)];
            tk2dSpriteAnimationFrame last = death.frames[death.frames.Length - 1];
            GameObject body = new GameObject("DWX_Fallen_" + man.Model);
            body.layer = prefab.layer;
            body.transform.SetParent(_battleRoot.transform, true);
            body.transform.position = Core.getYPos(spot, PosType.lowItems2, false);
            body.transform.rotation = Quaternion.Euler(90f, _rng.Next(360), 0f);
            body.transform.localScale = prefab.transform.localScale;
            tk2dSprite sprite = body.AddComponent<tk2dSprite>();
            sprite.SetSprite(last.spriteCollection, last.spriteId);
            sprite.scale = source.scale;
            sprite.color = source.color;
            sprite.SortingOrder = source.SortingOrder;
            FactionCombatAdapter.DressAs(sprite, man.FactionId);
            return true;
        }

        /// <summary>Above the ground pictures of every place, below everything that stands on them.</summary>
        private void Stain(Vector3 spot)
        {
            MessLook look = FactionCompound.BloodOutside[_rng.Next(FactionCompound.BloodOutside.Count)];
            GameObject picture = (PluginServices.HideoutProjection as HideoutProjectionService)?.SpawnPicture(new List<GameObject>(), look.Prefab, "Battle",
                new Vector2(spot.x, spot.z), FactionCompound.ScarY + _battleRoot.transform.childCount * 0.02f, _rng.Next(360), look.Size);
            if (picture == null)
                return;
            FactionCompound.Lower(picture);
            picture.transform.SetParent(_battleRoot.transform, true);
        }

        /// <summary>The first body may still have something, as likely and as little as one man who dies in the raid.</summary>
        private bool LeaveBody(RaidAreaConfig area, Vector3 spot, int number, ref bool looted)
        {
            EncounterDropService drops = _drops as EncounterDropService;
            if (drops == null)
                return false;
            string tier = (_raid.PoiDefenders ?? new List<PoiDefenderGroupConfig>()).Find(d => d != null && LandmarkEncounterPolicy.IsHumanRole(d.Role))?.DropTierId;
            string id = "battle/" + area.LandmarkId + "/" + _sessionId;
            List<SerializedItem> items = null;
            bool inBody;
            if (number == 0 && !string.IsNullOrEmpty(tier) && PluginServices.LootService != null
                && PluginServices.LootService.RollEnemyDrop(tier, EncounterDropService.StableHash(id), out inBody) && !inBody)
            {
                items = PluginServices.LootService.RollRewardManifest(tier, null, EncounterDropService.StableHash(id));
                looted = items.Count == 0;
            }

            return drops.SpawnFallen(_sessionId, id + "/" + number, items, spot);
        }
    }
}
