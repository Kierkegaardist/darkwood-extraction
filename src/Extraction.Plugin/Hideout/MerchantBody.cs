using System;
using UnityEngine;
using UObject = UnityEngine.Object;

namespace DarkwoodExtraction.Plugin.Hideout
{
    /// <summary>One of the game's traders as a mere body: he stands there, cannot be hurt, and his story stays silent.</summary>
    internal static class MerchantBody
    {
        /// <summary>Throws without leaving anything behind.</summary>
        /// <param name="guard">Runs a step whose failure must not cost the merchant.</param>
        internal static GameObject Spawn(string prefabPath, string objectName, Vector3 position, float rotY, Transform parent, Action<string, Action> guard)
        {
            var prefab = Resources.Load<GameObject>(prefabPath);
            if (prefab == null)
                throw new InvalidOperationException("missing prefab " + prefabPath);

            // Core.AddPrefab would wake him before he is configured, and NPC.OnEnable removes him
            // when the campaign flags call that NPC dead. Below an inactive parent he sleeps.
            GameObject go = null;
            var nursery = new GameObject("DWX_Nursery");
            nursery.SetActive(false);
            try
            {
                // 90 degrees on X lays the sprite flat, exactly as Location.spawnWolf does.
                go = UObject.Instantiate(prefab, position, Quaternion.Euler(90f, rotY, 0f), nursery.transform);
                go.name = objectName;
                if (go.GetComponent<NPC>() == null || go.GetComponent<Character>() == null)
                    throw new InvalidOperationException(prefabPath + " carries no NPC or Character");

                guard("merchant story events", () => SilenceStory(go));
                Pacify(go, guard);
                go.transform.SetParent(parent, true);
                go.transform.position = position;
                go.SetActive(true);
            }
            catch
            {
                if (go != null)
                    UObject.Destroy(go);
                throw;
            }
            finally
            {
                UObject.Destroy(nursery);
            }

            // Character.init runs a frame later and reads these flags again.
            Pacify(go, guard);
            guard("merchant dialogue state", () => go.GetComponent<NPC>().setWantToTalk());
            return go;
        }

        private static void SilenceStory(GameObject go)
        {
            foreach (var random in go.GetComponentsInChildren<InventoryRandom>(true))
            {
                random.disabled = true;
                random.spawnedItems = true;
                random.enabled = false;
            }
            foreach (var triggers in go.GetComponentsInChildren<EventTriggers>(true))
            {
                if (triggers.eventTriggers != null)
                {
                    foreach (var trigger in triggers.eventTriggers)
                    {
                        if (trigger != null)
                            trigger.disabled = true;
                    }
                }
                triggers.enabled = false;
            }
            foreach (var gameEvents in go.GetComponentsInChildren<GameEvents>(true))
            {
                gameEvents.fired = true;
                gameEvents.multipleFire = false;
                gameEvents.enabled = false;
            }
        }

        /// <summary>Alive, rooted to the spot, blind to the world and impossible to hurt.</summary>
        private static void Pacify(GameObject go, Action<string, Action> guard)
        {
            guard("merchant character", () =>
            {
                foreach (var character in go.GetComponentsInChildren<Character>(true))
                {
                    character.isActive = true;
                    // Serialized as true on NightTrader and TheThree: they skip hit effects, and their death
                    // sets a campaign flag and starts a dream transition.
                    character.isNightTrader = false;
                    character.invulnerable = true;
                    // Character.getHit skips the invulnerable check for bodies with a pre-death stage.
                    character.hasPreDeath = false;
                    character.ignoreMe = true;
                    character.blind = true;
                    character.deaf = true;
                    character.faction = Faction.villagerNeutral;
                    // NPC.standsStill only freezes the body; these stop waypoint walks and turning.
                    character.dontMove = true;
                    character.immobile = true;
                    character.dontRotate = true;
                }
            });
            guard("merchant npc", () =>
            {
                foreach (var npc in go.GetComponentsInChildren<NPC>(true))
                {
                    // Their own identity keeps them apart from the campaign NPC's dead or hostile state.
                    npc.name = go.name;
                    npc.disabled = false;
                    npc.standsStill = true;
                    npc.wantsToTrade = true;
                    npc.noHealthBar = true;
                    npc.trader = true;
                    npc.dontRandomizeInventory = true;
                    npc.onlyOneInstance = false;
                }
            });
            guard("merchant body", () =>
            {
                var body = go.GetComponent<Rigidbody>();
                if (body != null)
                    body.isKinematic = true;
            });
        }
    }
}
