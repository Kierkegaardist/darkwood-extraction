using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Runtime;
using HarmonyLib;
using UnityEngine;
using UObject = UnityEngine.Object;

namespace DarkwoodExtraction.Plugin.Hideout
{
    /// <summary>
    /// The built barricades that stand in the scene. To the native characters they are destructible items on ground they
    /// could walk on, so those that break barricaded windows also walk into these and break them. Damage only counts
    /// during a siege, and the player does none.
    /// </summary>
    internal sealed class HideoutBarricades
    {
        private const string LogTag = "[Barricades] ";
        // How the native path grid marks a barricaded window: open to those who attack barricades, closed to the others.
        private const uint BarricadedTag = 5;
        private const float PathMargin = 6f;
        private const float ThornReach = 190f;
        private const float DamageAlertCooldownSeconds = 9f;

        private sealed class Barricade
        {
            public Item Item;
            public string Id;
            public string Label;
            public FurnitureDefinition Definition;
            public float Yaw;
            public int Health;
            public GameObject Wreck;
            public Bounds Area;
            public float HitAt = -1000f;
            public int AlertHealth;
            public float NextDamageAlertAt;
        }

        private struct TaggedNode
        {
            public Pathfinding.GraphNode Node;
            public uint Tag;
        }

        /// <summary>What the game puts on the ground below furniture: paths lead around it as long as there is another way.</summary>
        private const uint PushedPenalty = 100000;
        /// <summary>So close to furniture nobody can stand.</summary>
        internal const float PushedMargin = 14f;

        private readonly IDiagnosticsService _diagnostics;
        private readonly Dictionary<Pathfinding.GraphNode, uint> _pushedNodes = new Dictionary<Pathfinding.GraphNode, uint>();
        private readonly List<Barricade> _all = new List<Barricade>();
        private readonly List<TaggedNode> _tagged = new List<TaggedNode>();
        // Ground that a piece has left since the last path update.
        private readonly List<Bounds> _left = new List<Bounds>();

        internal HideoutBarricades(IDiagnosticsService diagnostics)
        {
            _diagnostics = diagnostics;
        }

        /// <summary>The bodies of furniture that gives way to whoever runs into it.</summary>
        internal Func<IEnumerable<Collider>> Pushed;

        internal int Standing
        {
            get { return _all.Count(b => b.Item != null && b.Health > 0); }
        }

        /// <summary>Shows the barricade as the campaign has it. Again after every change.</summary>
        internal void Show(Item item, FurnitureDefinition definition, HideoutBuiltFurnitureRecord record, string label)
        {
            var barricade = _all.Find(b => b.Item == item);
            if (barricade == null)
                _all.Add(barricade = new Barricade { Item = item, Id = record.FurnitureId, Definition = definition });
            else
                _left.Add(barricade.Area);
            barricade.Label = label;
            barricade.Yaw = record.RotationY;
            barricade.Health = barricade.AlertHealth = Mathf.Max(0, record.Health);
            Physics.SyncTransforms();
            var body = item.GetComponent<BoxCollider>();
            body.enabled = true;
            barricade.Area = body.bounds;
            Dress(barricade);
        }

        internal void Moved(Item item, float yaw)
        {
            var barricade = _all.Find(b => b.Item == item);
            if (barricade == null)
                return;
            _left.Add(barricade.Area);
            barricade.Yaw = yaw;
            Physics.SyncTransforms();
            var body = item.GetComponent<BoxCollider>();
            if (body != null && body.enabled)
                barricade.Area = body.bounds;
        }

        internal void Remove(Item item)
        {
            foreach (var gone in _all.Where(b => b.Item == item).ToList())
            {
                _left.Add(gone.Area);
                _all.Remove(gone);
            }
        }

        internal void Clear()
        {
            RestoreTags();
            RestorePushed();
            _all.Clear();
            _left.Clear();
        }

        internal bool Owns(Item item)
        {
            return item != null && _all.Any(b => b.Item == item);
        }

        /// <summary>Health by furniture id.</summary>
        internal Dictionary<string, int> Snapshot()
        {
            return _all.ToDictionary(b => b.Id, b => b.Health);
        }

        // ---- look ------------------------------------------------------------------------

        private void Dress(Barricade barricade)
        {
            var item = barricade.Item;
            var down = barricade.Health <= 0;
            // The native characters read these: only what is destructible gets attacked, and what is destroyed is let go.
            item.destructible = !down;
            item.destroyed = down;
            item.GetComponent<BoxCollider>().enabled = !down;
            if (barricade.Wreck != null)
            {
                barricade.Wreck.SetActive(false);
                UObject.Destroy(barricade.Wreck);
                barricade.Wreck = null;
            }
            foreach (var renderer in item.GetComponentsInChildren<Renderer>())
                renderer.enabled = !down;
            if (!down)
                return;

            var prefab = Resources.Load<GameObject>("Prefabs/" + barricade.Definition.WreckPrefab);
            if (prefab == null)
            {
                _diagnostics?.LogWarning(LogTag + "Prefab not found: " + barricade.Definition.WreckPrefab);
                return;
            }
            var wreck = HideoutProjectionService.CreateGhost(prefab, "Wreck");
            if (barricade.Definition.WreckImage.Length > 0)
                FurnitureDisplay.Repaint(wreck, barricade.Definition.WreckImage);
            var scale = barricade.Definition.WreckScale;
            wreck.transform.localScale = Vector3.Scale(wreck.transform.localScale, new Vector3(scale, scale, 1f));
            wreck.transform.rotation = Quaternion.Euler(0f, barricade.Yaw, 0f) * prefab.transform.rotation;
            var center = barricade.Area.center;
            // On the ground: characters walk over it.
            wreck.transform.position = new Vector3(center.x, Core.getYpos(PosType.lowItems1), center.z);
            HideoutProjectionService.CenterOn(wreck, new Vector2(center.x, center.z));
            wreck.transform.SetParent(item.transform, true);
            barricade.Wreck = wreck;
        }

        // ---- paths -----------------------------------------------------------------------

        /// <summary>
        /// Runs a rescan of the path grid as if barricades and furniture were not there. Otherwise the ground below them would be
        /// closed to everyone, and a house behind barricades could not be attacked at all.
        /// </summary>
        internal void Rescan(Action<AstarPath> scan)
        {
            var astar = AstarPath.active;
            if (astar == null)
                return;
            RestoreTags();
            RestorePushed();
            var bodies = _all.Where(b => b.Item != null).Select(b => (Collider)b.Item.GetComponent<BoxCollider>()).Where(b => b != null && b.enabled)
                .Concat(PushedNow()).Distinct().ToList();
            try
            {
                foreach (var body in bodies)
                    body.enabled = false;
                Physics.SyncTransforms();
                scan?.Invoke(astar);
                foreach (var area in _left.Concat(_all.Select(b => b.Area)).ToList())
                {
                    area.Expand(20f);
                    astar.UpdateGraphs(area);
                }
                astar.FlushGraphUpdates();
                _left.Clear();
            }
            finally
            {
                foreach (var body in bodies)
                    body.enabled = true;
                Physics.SyncTransforms();
                TagPaths();
                MarkPushed();
            }
        }

        private List<Collider> PushedNow()
        {
            return (Pushed?.Invoke() ?? Enumerable.Empty<Collider>()).ToList();
        }

        /// <summary>Again whenever furniture has moved.</summary>
        internal void MarkPushed()
        {
            RestorePushed();
            var grid = AstarPath.active != null && AstarPath.active.astarData != null ? AstarPath.active.astarData.gridGraph : null;
            if (grid == null)
                return;
            foreach (var body in PushedNow())
            {
                var area = body.bounds;
                area.Expand(new Vector3(PushedMargin * 2f, 2000f, PushedMargin * 2f));
                foreach (var node in grid.GetNodesInArea(area) ?? new List<Pathfinding.GraphNode>())
                {
                    var at = (Vector3)node.position;
                    at.y = body.bounds.center.y;
                    if (_pushedNodes.ContainsKey(node) || (body.ClosestPoint(at) - at).sqrMagnitude > PushedMargin * PushedMargin)
                        continue;
                    _pushedNodes[node] = node.Penalty;
                    node.Penalty = PushedPenalty;
                }
            }
        }

        private void RestorePushed()
        {
            foreach (var pushed in _pushedNodes.Where(p => p.Key.Penalty == PushedPenalty))
                pushed.Key.Penalty = pushed.Value;
            _pushedNodes.Clear();
        }

        private void TagPaths()
        {
            var grid = AstarPath.active != null && AstarPath.active.astarData != null ? AstarPath.active.astarData.gridGraph : null;
            if (grid == null)
                return;
            foreach (var barricade in _all.Where(b => b.Item != null && b.Health > 0))
            {
                var area = barricade.Area;
                area.Expand(new Vector3(PathMargin * 2f, 2000f, PathMargin * 2f));
                var nodes = grid.GetNodesInArea(area);
                if (nodes == null)
                    continue;
                var turn = Quaternion.Inverse(Quaternion.Euler(0f, barricade.Yaw, 0f));
                foreach (var node in nodes)
                {
                    var from = turn * ((Vector3)node.position - barricade.Area.center);
                    // Doors and windows keep their own mark.
                    if (node.Tag != 0 || Mathf.Abs(from.x) > barricade.Definition.Width * 0.5f + PathMargin
                        || Mathf.Abs(from.z) > barricade.Definition.Depth * 0.5f + PathMargin)
                        continue;
                    _tagged.Add(new TaggedNode { Node = node, Tag = node.Tag });
                    node.Tag = BarricadedTag;
                }
            }
        }

        private void RestoreTags()
        {
            foreach (var tagged in _tagged.Where(t => t.Node.Tag == BarricadedTag))
                tagged.Node.Tag = tagged.Tag;
            _tagged.Clear();
        }

        // ---- siege -----------------------------------------------------------------------

        /// <summary>A hit from the native code. The barricade keeps its own health, as the native one breaks for good.</summary>
        internal void Hit(Item item, int damage, Transform attacker, bool normalHit)
        {
            var barricade = _all.Find(b => b.Item == item);
            if (barricade == null || barricade.Health <= 0 || damage <= 0 || !PluginServices.IsInSiege
                || attacker != null && attacker.GetComponent<Player>() != null)
                return;
            barricade.Health = Mathf.Max(0, barricade.Health - damage);
            barricade.HitAt = Time.time;
            var position = barricade.Area.center;
            var bags = HideoutBuildPolicy.IsPost(barricade.Definition);
            if (normalHit && barricade.Health > 0)
            {
                AudioController.Play("woodenObject_hit", item.transform);
                Core.AddPrefab(bags ? "particles/dust" : "particles/door_hit_melee", position, Quaternion.Euler(90f, 0f, 0f), null);
            }
            if (barricade.Health <= 0)
            {
                AudioController.Play("woodenObject_destroy", item.transform);
                Core.AddPrefab(bags ? "particles/dust" : "particles/door_destroy", position, Quaternion.Euler(90f, 0f, 0f), null);
                Dress(barricade);
                RestoreTags();
                TagPaths();
                (PluginServices.SiegeDirector as HideoutSiegeDirector)?.OnBarricadeDown(item.transform);
                _diagnostics?.LogInfo(LogTag + barricade.Id + " is down, " + Standing + " standing");
            }

            var character = attacker != null ? attacker.GetComponent<Character>() : null;
            if (barricade.Definition.Thorns > 0 && character != null && character.alive
                && Vector2.Distance(new Vector2(attacker.position.x, attacker.position.z), new Vector2(position.x, position.z)) <= ThornReach)
            {
                character.getHit(barricade.Definition.Thorns, null, false, false, false);
                var shock = barricade.Health > 0 && character.alive ? (PluginServices.SiegeDirector as HideoutSiegeDirector)?.Security.ShockAt(position) ?? 0 : 0;
                if (shock > 0)
                    // It also breaks off his attack.
                    character.getHit(shock, null, false, false, true);
            }
        }

        internal bool WasHitWithin(Transform target, float seconds)
        {
            return target != null && _all.Any(b => b.Item != null && b.Item.transform == target && b.Health > 0 && Time.time - b.HitAt <= seconds);
        }

        /// <summary>The middle of every standing barricade that hurts whoever hits it.</summary>
        internal List<Vector3> Wires()
        {
            return _all.Where(b => b.Item != null && b.Health > 0 && b.Definition.Thorns > 0).Select(b => b.Area.center).ToList();
        }

        /// <summary>Every standing post with room for a man behind it.</summary>
        internal List<FiringPost> Posts()
        {
            var posts = new List<FiringPost>();
            foreach (var barricade in _all.Where(b => b.Item != null && b.Health > 0 && HideoutBuildPolicy.IsPost(b.Definition)))
            {
                var center = barricade.Area.center;
                var at = HideoutBuildPolicy.StandAt(barricade.Definition, center.x, center.z, barricade.Yaw);
                var stand = new Vector3(at[0], Core.getYpos(PosType.character, false), at[1]);
                if (Core.isPointWalkable(stand))
                    posts.Add(new FiringPost { Id = barricade.Id, Definition = barricade.Definition, Center = center, Yaw = barricade.Yaw, Stand = stand });
            }
            return posts;
        }

        /// <summary>The standing post between someone and whoever hits him, or null.</summary>
        internal FurnitureDefinition CoverBetween(Vector3 man, Vector3 from)
        {
            return _all.Find(b => b.Item != null && b.Health > 0 && HideoutBuildPolicy.IsPost(b.Definition)
                && HideoutBuildPolicy.IsBehind(b.Definition, b.Area.center.x, b.Area.center.z, b.Yaw, man.x, man.z, from.x, from.z))?.Definition;
        }

        /// <summary>What is left of a hit on the player or one of his men.</summary>
        internal static float Reduce(float damage, Transform victim, Transform attacker)
        {
            if (!PluginServices.IsInSiege || attacker == null || victim == null)
                return damage;
            var cover = PluginServices.Furniture?.Barricades.CoverBetween(victim.position, attacker.position);
            return cover == null ? damage : damage * (100 - Mathf.Clamp(cover.Cover, 0, 100)) / 100f;
        }

        /// <summary>The standing barricade closest to the spot, or null.</summary>
        internal Item FindNearest(Vector3 from, float reach)
        {
            Item best = null;
            foreach (var barricade in _all.Where(b => b.Item != null && b.Health > 0))
            {
                var offset = barricade.Area.center - from;
                offset.y = 0f;
                if (offset.magnitude >= reach)
                    continue;
                reach = offset.magnitude;
                best = barricade.Item;
            }
            return best;
        }

        internal void ResetAlerts()
        {
            foreach (var barricade in _all)
            {
                barricade.AlertHealth = barricade.Health;
                barricade.NextDamageAlertAt = 0f;
            }
        }

        /// <summary>The most serious thing that happened since the last poll. No event is reported twice.</summary>
        internal bool PollAlerts(out string text, out int severity)
        {
            text = string.Empty;
            severity = 0;
            Barricade hit = null;
            foreach (var barricade in _all)
            {
                var before = barricade.AlertHealth;
                barricade.AlertHealth = barricade.Health;
                if (barricade.Health >= before)
                    continue;
                if (barricade.Health <= 0)
                {
                    severity = SiegeAlertSeverity.BarricadeDown;
                    text = barricade.Label + " DOWN";
                }
                else if (severity == 0 && Time.unscaledTime >= barricade.NextDamageAlertAt)
                {
                    severity = SiegeAlertSeverity.UnderAttack;
                    text = barricade.Label + " UNDER ATTACK";
                    hit = barricade;
                }
            }
            // Only the alert that is reported uses up its cooldown.
            if (severity == SiegeAlertSeverity.UnderAttack)
                hit.NextDamageAlertAt = Time.unscaledTime + DamageAlertCooldownSeconds;
            return severity > 0;
        }
    }

    /// <summary>A barricade that gunmen fire from.</summary>
    internal sealed class FiringPost
    {
        internal string Id;
        internal FurnitureDefinition Definition;
        internal Vector3 Center;
        internal float Yaw;
        internal Vector3 Stand;

        internal Vector3 Front
        {
            get { return Quaternion.Euler(0f, Yaw + 180f, 0f) * Vector3.forward; }
        }

        internal bool Faces(Vector3 point)
        {
            return HideoutBuildPolicy.IsInView(Definition, Center.x, Center.z, Yaw, point.x, point.z);
        }
    }

    [HarmonyPatch(typeof(Item), "getHit", new[] { typeof(int), typeof(Transform), typeof(bool) })]
    internal static class BarricadeHitPatch
    {
        private static bool Prefix(Item __instance, int damage, Transform attackerTransform, bool normalHit)
        {
            var barricades = PluginServices.Furniture?.Barricades;
            if (barricades == null || !barricades.Owns(__instance))
                return true;
            try { barricades.Hit(__instance, damage, attackerTransform, normalHit); }
            catch (Exception ex) { InteractionSupport.Report("barricade hit", ex); }
            return false;
        }
    }

    /// <summary>Its health is counted here, so nothing else may break it.</summary>
    [HarmonyPatch(typeof(Item), "die", new Type[0])]
    internal static class BarricadeDiePatch
    {
        private static bool Prefix(Item __instance)
        {
            var barricades = PluginServices.Furniture?.Barricades;
            return barricades == null || !barricades.Owns(__instance);
        }
    }

    /// <summary>
    /// The native method sends attackers to a door they want to break, but not to an item. They would stop at the end of
    /// a wide barricade, too far from its center to strike.
    /// </summary>
    [HarmonyPatch(typeof(Character), "attack", new[] { typeof(GameObject) })]
    internal static class BarricadeAttackPatch
    {
        private static void Postfix(Character __instance, GameObject GO)
        {
            var barricades = PluginServices.Furniture?.Barricades;
            if (barricades == null || GO == null || __instance.AIpath == null || !barricades.Owns(GO.GetComponent<Item>()))
                return;
            __instance.AIpath.setTarget(GO.transform);
        }
    }
}
