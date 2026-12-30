using System.Collections.Generic;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Hideout;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Character = global::Character;
    using Inventory = global::Inventory;
    using Player = global::Player;
    using Waypoint = global::Waypoint;

    internal enum MateOrder
    {
        Follow,
        Hold,
        Go,
        Attack,
        /// <summary>Searches containers, and then goes on with what he did before.</summary>
        Loot,
        /// <summary>At home: he minds his own business, and in a siege he defends the house.</summary>
        Home
    }

    /// <summary>One of the player's men in the scene, with the weapon and the rounds he carries.</summary>
    internal sealed class TeamMate : MonoBehaviour
    {
        private const float BurstSeconds = 0.09f;

        private static readonly List<TeamMate> Everyone = new List<TeamMate>();

        public Character Character;
        public RaidEncounterIdentity Identity;
        public Person Person;
        /// <summary>His gun. Null without one, and for a recruit on his first raid, who fights with what he brought.</summary>
        public TeamWeapon Weapon;
        /// <summary>Null for bare hands.</summary>
        public TeamWeapon Melee;
        public GunTargets Targets = FirePolicy.DefaultTargets;
        public bool LastResort = true;
        /// <summary>For the attack he has been ordered to make.</summary>
        public AttackWith With;
        public float UnleashedUntil;
        public float LastFoeAt = float.NegativeInfinity;
        public int Rounds;
        public int Shots;
        public int Kills;
        /// <summary>An outsider who joins when both get out.</summary>
        public bool Recruited;
        public int RecruitPrice;
        /// <summary>For an escort who has come along for a while: Time.time when he leaves. 0 for the whole raid.</summary>
        public float LeavesAt;
        public bool LeaveWarned { get; set; }
        /// <summary>One of the faction the player belongs to, along for this raid.</summary>
        public bool Escort;

        /// <summary>He has what he came with, and nothing the player has given him.</summary>
        public bool IsGuest
        {
            get { return Recruited || Escort; }
        }


        public MateOrder Order;
        public FireRule Fire;
        /// <summary>Instead of his own rule, during a step of a plan.</summary>
        public FireRule? PlanFire;
        public int Aid;
        /// <summary>Rounds pass close by, and he keeps down.</summary>
        public float DucksSince;
        public float DucksUntil;
        public float BraveUntil;
        public float LastNearMissAt = float.NegativeInfinity;
        public Character LastNearMissBy;
        /// <summary>What he returns to after an attack.</summary>
        public MateOrder OrderBefore;
        public Vector3 Spot;
        public Character Victim;
        public Waypoint Waypoint;
        public bool Settled;
        /// <summary>Until then he runs and fights nobody.</summary>
        public float BreakOffUntil;
        /// <summary>Where he runs to meanwhile, instead of to the player.</summary>
        public Vector3? EscapeTo;
        public Vector3 EscapeView;
        /// <summary>The way around an enemy, and where that one was then.</summary>
        public readonly List<Vector3> Flank = new List<Vector3>();
        public Vector3 FlanksFrom;
        /// <summary>Until then he walks backwards, his gun on the enemy.</summary>
        public float BackUntil;
        public Vector3 BackWay;
        public float NextCoverAt;
        /// <summary>He fights this one from cover: from where he fires, and where he loads.</summary>
        public Character PeekFoe;
        public Vector3 PeekOut;
        public Vector3 PeekIn;
        public float PeekSince;
        public float NextPeekAt;
        public float NextPeekCheckAt;
        public float NextStepBackAt;
        public float LastShotAt = float.NegativeInfinity;
        public float StuckFor;
        public int Detours;
        public Vector3 Detour;
        public float DetourUntil;
        public Vector3 LastPosition;
        /// <summary>Where he last got ahead, and when.</summary>
        public Vector3 Anchor;
        public float AnchorAt;
        /// <summary>Furniture he squeezes past, and until when.</summary>
        public readonly System.Collections.Generic.List<Collider> Passed = new System.Collections.Generic.List<Collider>();
        public float PassUntil;
        public float LeftBehindFor;
        /// <summary>Sent somewhere: how close he has come, and for how long he has come no closer.</summary>
        public Vector3 GoesTo;
        public float ClosestToSpot;
        public float NoCloserFor;
        public float ClosestToPlayer = float.PositiveInfinity;
        public float NextErrandAt;
        public Vector3 View;
        /// <summary>Where he looks while he stands. Darkwood only turns those who walk.</summary>
        public Vector3 Facing;
        public float FacingUntil;
        /// <summary>At home: the spot he is on his way to or cleans.</summary>
        public HideoutMessView.Pile Mess;
        /// <summary>He is bent over what is at WorkAt.</summary>
        public bool CleansNow;
        public Vector3 WorkAt;
        public float WorkedFor;
        // Searching.
        public Inventory Container;
        public Vector3 LootCenter;
        public float ApproachFor;
        public readonly List<Inventory> PassedBy = new List<Inventory>();
        public MateOrder LootBefore;
        public Vector3 SpotBefore;
        public int FoundRounds;
        /// <summary>Handed to other men.</summary>
        public int RoundsGiven;
        // Repairing.
        public string RepairId;
        public float NextRepairAt;
        public float NextHammerAt;
        /// <summary>On guard: the next post on his round.</summary>
        public int Post = -1;
        public float LeavePostAt;
        /// <summary>The sandbags he fires from in a siege.</summary>
        public string PostId;
        /// <summary>What the player has planned for him, without the step he is at.</summary>
        public readonly List<PlannedStep> Steps = new List<PlannedStep>();
        public bool RunsPlan;
        /// <summary>What comes between the step he is at and the next one.</summary>
        public PlanWait WaitsFor;
        /// <summary>He is done with his step and stands ready.</summary>
        public bool Waits;
        /// <summary>How many stops he has left together with the others.</summary>
        public int MeetingsPassed;
        /// <summary>In a siege he is where the player posted him, or on his way there.</summary>
        public bool AtStation;
        /// <summary>He has not found a way there.</summary>
        public bool LostStation;
        public float StationSince;
        public float StationTick;
        public Vector3 StationFrom;
        /// <summary>When he set out for them, or last stood there.</summary>
        public float PostSince;
        /// <summary>Sandbags he could not get to.</summary>
        public readonly HashSet<string> LostPosts = new HashSet<string>();
        public Seeker Seeker;
        /// <summary>How much steadier he holds his gun right now, in percent.</summary>
        public int Steadied;
        private float _spread;
        /// <summary>The dummy he trains at.</summary>
        public string DummyId;
        public float NextBlowAt;
        public float NextTrainingAt;
        public float NextGlanceAt;
        public float Glance;
        public float NextChoiceAt;
        public float NextSweepAt;
        public bool Lying;
        /// <summary>At home: what he is on his way to, or does right now.</summary>
        public RestKind Rest;
        /// <summary>He sits or sleeps, and Darkwood's own AI stands still.</summary>
        public bool AtRest;
        public bool GetsUp;
        public HideoutBuiltFurnitureRecord RestPiece;
        public Vector3 RestAt;
        public float RestYaw;
        public float RestSince;
        public float RestUntil;
        /// <summary>Where he stood before, and what he looked like.</summary>
        public Vector3 StandAt;
        public tk2dSpriteAnimation StandLibrary;
        public Coroutine Resting;
        public float NextNapAt;
        /// <summary>What he is busy with in one of the special rooms, and where. Null for nothing.</summary>
        public string Errand;
        public Vector3 ErrandAt;
        public float ErrandBy;
        /// <summary>He makes the meal the others sit down for.</summary>
        public bool Cooks;
        public bool Eats;
        public float NextBreakAt;
        /// <summary>There is a dummy for him. He only takes breaks.</summary>
        public bool DummyFound;
        /// <summary>Until then he keeps the player company who has just come back.</summary>
        public float WelcomesUntil;
        public bool Besieged;
        private string _speech = string.Empty;
        private float _speechUntil;
        /// <summary>Too badly hurt to go on: he stays behind the player until he has seen to it.</summary>
        public bool Hurt;
        public float QuietFor;
        /// <summary>A bandage heals him for so long.</summary>
        public float MendFor;
        /// <summary>He has been told to bandage himself.</summary>
        public bool WantsBandage;
        /// <summary>He has been told to bandage the player.</summary>
        public bool Nurses;
        private float _healthBefore;
        /// <summary>On the ground, and dead when his time is up.</summary>
        public bool Down;
        public bool WasDown;
        /// <summary>He lies where he went missing, and nobody has found him yet.</summary>
        public bool Missing;
        public bool Rescued;
        public MapElement Pin;
        /// <summary>Darkwood takes a man apart for good when he has fallen. Kept here until he gets up.</summary>
        public System.Action<tk2dSpriteAnimator, tk2dSpriteAnimationClip> OnClipDone;
        public System.Action<tk2dSpriteAnimator, tk2dSpriteAnimationClip, int> OnClipEvent;
        public float DownFor;
        /// <summary>The one he is getting back on his feet.</summary>
        public TeamMate Patient;
        public float HelpFor;
        /// <summary>The one he brings rounds or a bandage.</summary>
        public TeamMate Receiver;
        public float ShareFor;
        public float NextShareAt;
        /// <summary>The one he always has.</summary>
        public bool OwnBandage = true;
        /// <summary>Those he was given.</summary>
        public int Bandages;
        public int BandagesUsed;
        /// <summary>What he turns to while he stands. Darkwood only turns a man in the direction he walks.</summary>
        public Transform Watches;

        private const int LowRounds = 5;
        private const float SpeechSeconds = 3f;
        private const float TurnSpeed = 420f;
        private const float CalmTurnSpeed = 200f;
        private const float PinnedAfterSeconds = 1f;
        public const float BackSpeed = 125f;
        private const float SweepAngle = 16f;
        private const float SweepsPerSecond = 0.65f;
        /// <summary>One blow staggers him, but the next ones in this time do not, or he would never get to strike back.</summary>
        private const float SteadySeconds = 2.5f;

        private const float DrawPauseSeconds = 0.7f;

        private WeaponStance _gun;
        private WeaponStance _hands;
        private bool _gunDrawn;
        private float _nextDrawAt;

        private bool _staggered;
        private float _steadyUntil;

        private int _burstLeft;
        private float _nextBurstShot;
        private int _burstInFlight;

        public static IReadOnlyList<TeamMate> All
        {
            get { return Everyone; }
        }

        public bool IsUp
        {
            get { return Character != null && Character.alive && !Character.dying; }
        }

        /// <summary>What he is doing, for the player.</summary>
        public string StateText
        {
            get
            {
                if (Missing)
                    return "MISSING";
                if (Down)
                    return "DOWN  " + Mathf.CeilToInt(Mathf.Max(0f, PluginServices.Catalog.Team.DownSeconds - DownFor)) + "s";
                if (Patient != null)
                    return "HELPING " + Patient.Person.Name;
                if (Receiver != null)
                    return "SUPPLYING " + Receiver.Person.Name;
                if (Nurses)
                    return "BANDAGE: YOU";
                if (Flank.Count > 0)
                    return "FLANKING";
                if (EscapeTo.HasValue)
                    return Settled ? "BANDAGING" : "TAKING COVER";
                if (Lying || Hurt)
                    return "WOUNDED";
                if (BreakOffUntil > 0f)
                    return "FALLING BACK";
                if (IsPinned)
                    return "PINNED";
                if (TeamDirector.Suppresses(this))
                    return "SUPPRESSING";
                if (Order == MateOrder.Attack || Character.attacking || Character.behaviour == global::Character.Behaviour.chasingTarget)
                    return "FIGHTING";
                switch (Order)
                {
                    case MateOrder.Follow: return "FOLLOWING";
                    case MateOrder.Go: return "MOVING";
                    case MateOrder.Hold when Waits: return WaitsFor == PlanWait.Signal ? "READY: SIGNAL" : "READY: WAITS FOR ALL";
                    case MateOrder.Hold when PostId != null: return "AT SANDBAGS";
                    case MateOrder.Home when PostId != null: return Settled ? "AT SANDBAGS" : "TO SANDBAGS";
                    case MateOrder.Home when AtStation: return Settled ? "AT POST" : "TO POST";
                    case MateOrder.Hold: return "HOLDING";
                    case MateOrder.Loot: return "SEARCHING";
                    case MateOrder.Home when RepairId != null: return "REPAIRING";
                    case MateOrder.Home when DummyId != null: return "TRAINING";
                    case MateOrder.Home when Post >= 0: return "ON GUARD";
                    case MateOrder.Home when Mess != null: return "CLEANING";
                    case MateOrder.Home when Cooks: return "COOKING";
                    case MateOrder.Home when AtRest && Eats: return "EATING";
                    case MateOrder.Home when AtRest: return Rest == RestKind.Nap ? "SLEEPING" : "SITTING";
                    case MateOrder.Home when !Besieged && Errand != null: return Errand;
                    case MateOrder.Home when !Besieged: return "AT HOME";
                    default: return "DEFENDING";
                }
            }
        }

        /// <summary>What he calls out right now, or nothing.</summary>
        public string Speech
        {
            get { return Time.time < _speechUntil && !Down ? _speech : string.Empty; }
        }

        public void Say(string text, float seconds)
        {
            _speech = text;
            _speechUntil = Time.time + seconds;
            PersonSpeech.Say(Character, PersonSpeech.Spoken(text));
        }

        public FireRule FireNow
        {
            get { return PlanFire ?? Fire; }
        }

        /// <summary>Behind his cover for longer than one shot is reason for.</summary>
        public bool IsPinned
        {
            get { return IsDucking && Time.time - DucksSince > PinnedAfterSeconds; }
        }

        public bool IsDucking
        {
            get { return PeekFoe != null && Time.time < DucksUntil; }
        }

        public bool HasBandage
        {
            get { return OwnBandage || Bandages > 0; }
        }

        public void UseBandage()
        {
            if (OwnBandage)
            {
                OwnBandage = false;
                return;
            }

            Bandages--;
            BandagesUsed++;
        }

        /// <summary>His gun rests on something, or no longer does.</summary>
        public void Steady(int percent)
        {
            if (percent == Steadied)
                return;
            if (Steadied == 0)
                _spread = Character.accuracy;
            Steadied = percent;
            Character.accuracy = _spread * (100 - percent) / 100f;
        }

        public void StopRepairing()
        {
            RepairId = null;
            WorkedFor = 0f;
            CleansNow = false;
        }

        public void StopCleaning()
        {
            if (Mess != null && Mess.Cleaner == this)
                Mess.Cleaner = null;
            Mess = null;
            CleansNow = false;
        }

        public void StopHelping()
        {
            Patient = null;
            HelpFor = 0f;
        }

        public void StopSharing()
        {
            Receiver = null;
            ShareFor = 0f;
        }

        public bool HasLoadedGun
        {
            get { return Weapon != null && Weapon.IsGun && Rounds > 0; }
        }

        /// <summary>His gun is loaded and in his hands.</summary>
        public bool AimsGun
        {
            get { return _gunDrawn && HasLoadedGun; }
        }

        public bool CanChangeWeapon
        {
            get { return _gun != null && _hands != null; }
        }

        /// <summary>He is a gunman now, and strikes like this when he puts the gun away.</summary>
        public void Carry(WeaponStance hands)
        {
            _gun = Character.hasRangedAttack ? WeaponStance.Of(Character) : null;
            _hands = hands;
            _gunDrawn = _gun != null;
            if (CanChangeWeapon && Rounds <= 0)
                Draw(false);
        }

        /// <summary>Takes the gun or the melee weapon in his hands, but not in the middle of a blow.</summary>
        public void Draw(bool gun)
        {
            if (!CanChangeWeapon || gun == _gunDrawn || Time.time < _nextDrawAt || Down || Lying || AtRest || !IsUp || Character.attacking || Character.gettingHit
                || Character.inBearTrap || _burstLeft > 0)
                return;
            _nextDrawAt = Time.time + DrawPauseSeconds;
            _gunDrawn = gun;
            Steady(0);
            (gun ? _gun : _hands).Apply(Character);
        }

        /// <summary>True when he has lost health since the last time.</summary>
        public bool WasHit()
        {
            bool hit = Character.health < _healthBefore - 0.5f;
            _healthBefore = Character.health;
            return hit;
        }

        public static TeamMate Of(Component part)
        {
            if (part == null || Everyone.Count == 0)
                return null;
            foreach (TeamMate mate in Everyone)
            {
                if (mate != null && (part.transform == mate.transform || part.transform.IsChildOf(mate.transform)))
                    return mate;
            }

            return null;
        }

        /// <summary>The player or one of his men: nobody a teammate would ever harm.</summary>
        public static bool IsOwnSide(Component part)
        {
            return part != null && (Of(part) != null || Player.Instance != null && part.transform.IsChildOf(Player.Instance.transform));
        }

        private void Awake()
        {
            Everyone.Add(this);
            _renderer = GetComponent<Renderer>();
        }

        private Renderer _renderer;
        private Texture _dyed;

        /// <summary>Another weapon or a bed brings another sheet, which has to be dyed before it is seen.</summary>
        private void OnWillRenderObject()
        {
            Texture worn = _renderer != null && _renderer.sharedMaterial != null ? _renderer.sharedMaterial.mainTexture : null;
            if (worn == null || worn == _dyed)
                return;
            _dyed = worn;
            FactionClothes.Dress(Character, OwnClothes, FactionCombatAdapter.OwnTint);
        }

        private const string OwnClothes = "own";

        private void FixedUpdate()
        {
            if (Time.time >= BackUntil || Down || !IsUp || Character.attacking || Character.inBearTrap || Character.behaviour != global::Character.Behaviour.chasingTarget)
                return;
            Rigidbody body = Character.GetComponent<Rigidbody>();
            if (body != null)
                body.velocity = new Vector3(BackWay.x * BackSpeed, body.velocity.y, BackWay.z * BackSpeed);
        }

        // After Darkwood's own turning.
        private void LateUpdate()
        {
            if (Down || AtRest)
                return;
            if (CleansNow && IsUp && Time.timeScale > 0f)
            {
                // Bent over the spot, he works from side to side.
                Vector3 toMess = WorkAt - transform.position;
                float yaw = Mathf.Atan2(toMess.x, toMess.z) * Mathf.Rad2Deg + Mathf.Sin(Time.time * SweepsPerSecond * Mathf.PI * 2f) * SweepAngle;
                transform.rotation = Quaternion.Euler(90f, yaw, 0f);
                return;
            }
            if (Character == null || !IsUp || Lying || Character.dontRotate || Character.inBearTrap || Time.timeScale <= 0f)
                return;
            bool stands = Watches == null && Time.time < FacingUntil && Character.behaviour == Character.Behaviour.idle;
            if (Watches == null && !stands)
                return;
            Vector3 way = stands ? Facing : Watches.position - transform.position;
            way.y = 0f;
            if (way.sqrMagnitude < 1f)
                return;
            Quaternion rotation = Quaternion.Euler(90f, Mathf.MoveTowardsAngle(transform.eulerAngles.y, Mathf.Atan2(way.x, way.z) * Mathf.Rad2Deg, (stands ? CalmTurnSpeed : TurnSpeed) * Time.deltaTime), 0f);
            transform.rotation = rotation;
            Rigidbody body = Character.GetComponent<Rigidbody>();
            if (body != null)
                body.rotation = rotation;
        }

        private void OnDestroy()
        {
            Everyone.Remove(this);
            if (Waypoint != null)
                Destroy(Waypoint.gameObject);
        }

        /// <summary>A round has left the barrel.</summary>
        public void OnShot()
        {
            if (Weapon == null || !Weapon.IsGun)
                return;
            Shots++;
            LastShotAt = Time.time;
            Rounds = Mathf.Max(0, Rounds - 1);
            if (_burstInFlight > 0)
            {
                _burstInFlight--;
            }
            else if (Weapon.Burst > 1)
            {
                _burstLeft = Mathf.Min(Weapon.Burst - 1, Rounds);
                _nextBurstShot = Time.time + BurstSeconds;
            }

            if (Rounds == LowRounds)
                Say(LowRounds + " RDS LEFT", SpeechSeconds);
            if (Rounds > 0)
                return;
            Say("NO AMMO", SpeechSeconds);
            _burstLeft = 0;
            if (!CanChangeWeapon)
                ArmedScavConfigurator.PutGunAway(Character);
            PluginServices.Coordinator?.NotifyContractToast(Person.Name + ": NO AMMO");
        }

        private void Stagger()
        {
            if (!IsUp)
                return;
            bool staggered = Character.gettingHit;
            if (staggered && !_staggered)
            {
                _steadyUntil = Time.time + SteadySeconds;
                if (HasLoadedGun)
                    ArmedScavConfigurator.ReturnShot(Character);
            }

            _staggered = staggered;
            Character.dontGetInterrupted = Time.time < _steadyUntil;
        }

        private void Update()
        {
            if (Down)
            {
                _burstLeft = 0;
                return;
            }
            Stagger();
            if (_burstLeft <= 0 || Time.time < _nextBurstShot)
                return;
            _nextBurstShot = Time.time + BurstSeconds;
            _burstLeft--;
            if (!IsUp || Character.gettingHit || Character.target == null || ManGunJam.Holds(Character))
            {
                _burstLeft = 0;
                return;
            }

            _burstInFlight++;
            if (!ArmedScavConfigurator.Shoot(Character, Character.target, Weapon.Damage, Character.accuracy, PluginServices.Diagnostics))
                _burstInFlight--;
        }
    }
}
