using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Character = global::Character;
    using CharBase = global::CharBase;
    using Player = global::Player;

    /// <summary>A spot of ground over which pale veins creep for a moment, as far as the harm will reach. Then it bursts.</summary>
    internal sealed class BossGround : MonoBehaviour
    {
        private const string VeinsPrefab = "FX/Splats/splat_mushroom_medium_01";
        private const string BurstPrefab = "FX/Splats/explosion_mushroom_top_01";
        private const float VeinsRadius = 48f;
        private const float BurstRadius = 150f;
        private const float StartShare = 0.25f;
        private const float RemainsSeconds = 5f;
        private static readonly Color Warning = new Color(1f, 0.95f, 0.8f, 1f);
        private static readonly Color Spent = new Color(0.45f, 0.42f, 0.36f, 0.6f);

        private float _radius;
        private float _damage;
        private float _startedAt;
        private float _burstAt;
        private Transform _veins;
        private Character _owner;

        internal static void Eruption(Vector3 at, float radius, float damage, float delay, Character owner)
        {
            var spot = new GameObject("ExtractionBossGround");
            spot.transform.position = Core.getYPos(at, PosType.low1, false);
            BossGround ground = spot.AddComponent<BossGround>();
            ground._radius = radius;
            ground._damage = damage;
            ground._startedAt = Time.time;
            ground._burstAt = Time.time + delay;
            ground._veins = Veins(at, Warning);
            ground._owner = owner;
            RaidWorldUtil.PlayFirstValid(at, 0.7f, "infection_idle", "swamper_add_01");
        }

        private void Update()
        {
            if (_veins != null)
                _veins.localScale = Vector3.one * (_radius / VeinsRadius * Mathf.Lerp(StartShare, 1f, Mathf.InverseLerp(_startedAt, _burstAt, Time.time)));
            if (Time.time < _burstAt)
                return;
            Burst(transform.position, _radius);
            if (_veins != null)
            {
                Tint(_veins, Spent);
                Destroy(_veins.gameObject, RemainsSeconds);
                _veins = null;
            }

            RaidWorldUtil.PlayFirstValid(transform.position, 1f, "splat_big_01", "mushroom_explode_01");
            if (_damage <= 0f)
            {
                Destroy(gameObject);
                return;
            }

            foreach (CharBase victim in BossBody.Within(transform.position, _radius))
            {
                if (!(victim is Player) && TeamMate.Of(victim) == null)
                    continue;
                victim.getHit(Mathf.Round(_damage), _owner != null ? _owner.transform : null, false, false, true);
            }

            Destroy(gameObject);
        }

        private void OnDestroy()
        {
            if (_veins != null)
                Destroy(_veins.gameObject);
        }

        /// <summary>The trail of something that moves under the ground.</summary>
        internal static void Trail(Vector3 at)
        {
            Transform veins = Veins(at, Warning);
            if (veins == null)
                return;
            veins.localScale = Vector3.one * 0.55f;
            Destroy(veins.gameObject, 1.1f);
        }

        private static void Burst(Vector3 at, float radius)
        {
            GameObject burst = Core.AddPrefab(BurstPrefab, Core.getYPos(at, PosType.abovePlayer, false), Quaternion.Euler(90f, Random.Range(0f, 360f), 0f), null, true);
            if (burst == null)
                return;
            burst.transform.localScale = Vector3.one * (radius / BurstRadius);
            Destroy(burst, 3f);
        }

        /// <summary>Pale veins over the ground, to be scaled and thrown away by whoever asked for them.</summary>
        private static Transform Veins(Vector3 at, Color color)
        {
            GameObject veins = Core.AddPrefab(VeinsPrefab, Core.getYPos(at, PosType.items2, false), Quaternion.Euler(90f, Random.Range(0f, 360f), 0f), null, true);
            if (veins == null)
                return null;
            Tint(veins.transform, color);
            return veins.transform;
        }

        private static void Tint(Transform veins, Color color)
        {
            tk2dBaseSprite sprite = veins.GetComponentInChildren<tk2dBaseSprite>();
            if (sprite != null)
                sprite.color = color;
        }
    }

    /// <summary>An egg of the spider. Two blows or a shot break it; left alone, it hatches.</summary>
    internal sealed class BossEgg : MonoBehaviour
    {
        private const string EggPrefab = "Objects/larva_egg_big";
        private const string SplatPrefab = "FX/Splats/splat_egg_medium_01_play";
        private const float HatchSeconds = 7f;
        private const int Toughness = 20;
        private const float Size = 0.55f;

        private EncounterDirector _director;
        private global::Item _item;
        private float _hatchesAt;

        internal static BossEgg Lay(Vector3 at, EncounterDirector director)
        {
            GameObject thing = Core.AddPrefab(EggPrefab, Core.getYPos(at, PosType.objects, false), Quaternion.Euler(90f, Random.Range(0f, 360f), 0f), null, true);
            if (thing == null)
                return null;
            thing.transform.localScale *= Size;
            BossEgg egg = thing.AddComponent<BossEgg>();
            egg._director = director;
            egg._hatchesAt = Time.time + HatchSeconds;
            egg._item = thing.GetComponent<global::Item>();
            if (egg._item != null)
            {
                egg._item.destructible = true;
                egg._item.health = Toughness;
            }

            RaidWorldUtil.PlayFirstValid(at, 1f, "spider_splats");
            return egg;
        }

        private void Update()
        {
            if (_item == null || _item.destroyed)
            {
                Burst();
                return;
            }

            float left = _hatchesAt - Time.time;
            if (left < 1.5f)
                transform.rotation = Quaternion.Euler(90f, transform.eulerAngles.y + Mathf.Sin(Time.time * 45f) * 1.6f, 0f);
            if (left > 0f)
                return;
            RaidWorldUtil.PlayFirstValid(transform.position, 1f, "humanspider_minion_spawn");
            _director.HatchAt("HumanSpiderMinion", transform.position);
            Burst();
        }

        private void Burst()
        {
            Core.AddPrefab(SplatPrefab, Core.getYPos(transform.position, PosType.low1, false), Quaternion.Euler(90f, 0f, 0f), null, true);
            RaidWorldUtil.PlayFirstValid(transform.position, 1f, "spider_splats");
            Destroy(gameObject);
        }
    }
}
