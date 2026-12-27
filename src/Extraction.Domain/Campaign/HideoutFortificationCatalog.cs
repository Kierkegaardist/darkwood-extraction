using System;
using System.Collections.Generic;

namespace DarkwoodExtraction.Domain.Campaign
{
    public sealed class FixtureBaselineSpec
    {
        public string FixtureId { get; set; } = string.Empty;
        public string Kind { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public int BaseDoorHealth { get; set; }
        public int BaseBarricadeHealth { get; set; }
        public bool InitiallyBarricaded { get; set; }
        public bool InitiallyDestroyed { get; set; }
        public bool IsPerimeterDefense { get; set; }
    }

    /// <summary>
    /// Static fixture definitions and fortification rules for the standalone hideout layout.
    /// Absent records in <see cref="HideoutState.Fortifications"/> resolve to these baselines.
    /// </summary>
    public static class HideoutFortificationCatalog
    {
        public const string KindDoor = "door";
        public const string KindWindow = "window";

        public const int DefaultDoorHealth = 60;
        public const int BaseDoorBarricadeHealth = 180;
        public const int BaseWindowBarricadeHealth = 200;
        public const int MaxPlacedTraps = 12;

        public const int BarricadeWoodCost = 3;
        public const int BarricadeNailCost = 7;
        public const int RebuildDoorWoodCost = 5;
        public const int RebuildDoorNailCost = 9;
        public const int RepairWoodCost = 1;
        public const int RepairNailCost = 3;

        public const string TrapBearTrap = "beartrap";
        public const string TrapChainTrap = "chainTrap";
        public const string TrapBrokenGlass = "brokenGlass";
        public const string ScrapTypeId = "junk";
        public const string WoodTypeId = "wood";
        public const string NailTypeId = "nail";

        private static readonly string[] SupportedTraps =
        {
            TrapBearTrap,
            TrapChainTrap,
            TrapBrokenGlass
        };

        private static readonly FixtureBaselineSpec[] MedHideout04Specs =
        {
            new FixtureBaselineSpec
            {
                FixtureId = "med_hideout_04/Door1@96,608",
                Kind = KindDoor,
                DisplayName = "North Main Door",
                BaseDoorHealth = DefaultDoorHealth,
                BaseBarricadeHealth = BaseDoorBarricadeHealth,
                IsPerimeterDefense = true
            },
            new FixtureBaselineSpec
            {
                FixtureId = "med_hideout_04/DoorSmall1@-352,224",
                Kind = KindDoor,
                DisplayName = "West Inner Door",
                BaseDoorHealth = DefaultDoorHealth,
                BaseBarricadeHealth = BaseDoorBarricadeHealth,
                IsPerimeterDefense = false
            },
            new FixtureBaselineSpec
            {
                FixtureId = "med_hideout_04/DoorSmall1@224,224",
                Kind = KindDoor,
                DisplayName = "East Inner Door",
                BaseDoorHealth = DefaultDoorHealth,
                BaseBarricadeHealth = BaseDoorBarricadeHealth,
                IsPerimeterDefense = false
            },
            new FixtureBaselineSpec
            {
                FixtureId = "med_hideout_04/DoorSmall1@-96,416",
                Kind = KindDoor,
                DisplayName = "Inner Hall Door",
                BaseDoorHealth = DefaultDoorHealth,
                BaseBarricadeHealth = BaseDoorBarricadeHealth,
                InitiallyDestroyed = true,
                IsPerimeterDefense = false
            },
            new FixtureBaselineSpec
            {
                FixtureId = "med_hideout_04/DoorSmall1@160,-352",
                Kind = KindDoor,
                DisplayName = "South Annex Door",
                BaseDoorHealth = DefaultDoorHealth,
                BaseBarricadeHealth = BaseDoorBarricadeHealth,
                IsPerimeterDefense = false
            },
            new FixtureBaselineSpec
            {
                FixtureId = "med_hideout_04/Window_2x1@-544,416",
                Kind = KindWindow,
                DisplayName = "West Workshop Window",
                BaseBarricadeHealth = BaseWindowBarricadeHealth,
                InitiallyBarricaded = true,
                IsPerimeterDefense = true
            },
            new FixtureBaselineSpec
            {
                FixtureId = "med_hideout_04/Window_2x1@-288,608",
                Kind = KindWindow,
                DisplayName = "North-West Window",
                BaseBarricadeHealth = BaseWindowBarricadeHealth,
                IsPerimeterDefense = true
            },
            new FixtureBaselineSpec
            {
                FixtureId = "med_hideout_04/Window_2x1@416,608",
                Kind = KindWindow,
                DisplayName = "North-East Window",
                BaseBarricadeHealth = BaseWindowBarricadeHealth,
                IsPerimeterDefense = true
            },
            new FixtureBaselineSpec
            {
                FixtureId = "med_hideout_04/Window_2x1@608,224",
                Kind = KindWindow,
                DisplayName = "East Exterior Window",
                BaseBarricadeHealth = BaseWindowBarricadeHealth,
                IsPerimeterDefense = true
            },
            new FixtureBaselineSpec
            {
                FixtureId = "med_hideout_04/Window_2x1@416,-96",
                Kind = KindWindow,
                DisplayName = "South-East Window",
                BaseBarricadeHealth = BaseWindowBarricadeHealth,
                IsPerimeterDefense = true
            },
            new FixtureBaselineSpec
            {
                FixtureId = "med_hideout_04/Window_2x1@-32,-96",
                Kind = KindWindow,
                DisplayName = "South Porch Window",
                BaseBarricadeHealth = BaseWindowBarricadeHealth,
                IsPerimeterDefense = true
            },
            new FixtureBaselineSpec
            {
                FixtureId = "med_hideout_04/Window_2x1@-416,-96",
                Kind = KindWindow,
                DisplayName = "South-West Window",
                BaseBarricadeHealth = BaseWindowBarricadeHealth,
                IsPerimeterDefense = true
            }
        };

        public static IReadOnlyList<string> SupportedTrapTypes => SupportedTraps;

        public static IReadOnlyList<FixtureBaselineSpec> GetSpecs(string layoutId, int layoutVersion)
        {
            if (string.Equals(layoutId, HideoutState.DefaultLayoutId, StringComparison.OrdinalIgnoreCase)
                && layoutVersion == HideoutState.DefaultLayoutVersion)
                return MedHideout04Specs;
            return Array.Empty<FixtureBaselineSpec>();
        }

        public static FixtureBaselineSpec FindSpec(string layoutId, int layoutVersion, string fixtureId)
        {
            if (string.IsNullOrEmpty(fixtureId))
                return null;
            var specs = GetSpecs(layoutId, layoutVersion);
            for (var i = 0; i < specs.Count; i++)
            {
                if (string.Equals(specs[i].FixtureId, fixtureId, StringComparison.Ordinal))
                    return specs[i];
            }
            return null;
        }

        /// <summary>
        /// The doors and windows of this campaign's own floor plan. Native ones keep their name and the state they were found in.
        /// </summary>
        public static IReadOnlyList<FixtureBaselineSpec> GetSpecs(HideoutState hideout)
        {
            if (hideout == null || GetSpecs(hideout.LayoutId, hideout.LayoutVersion).Count == 0)
                return Array.Empty<FixtureBaselineSpec>();
            var plan = hideout.Plan ?? HideoutPlan.Default;
            var cached = _planSpecs;
            if (cached != null && ReferenceEquals(cached.Item1, plan))
                return cached.Item2;

            var grid = new HideoutPlanGrid(plan);
            var perimeter = grid.PerimeterOpenings();
            var specs = new List<FixtureBaselineSpec>();
            var numbers = new Dictionary<string, int>();
            foreach (var opening in grid.Openings)
            {
                var id = HideoutPlanGeometry.FixtureId(opening);
                var native = FindSpec(HideoutState.DefaultLayoutId, HideoutState.DefaultLayoutVersion, id);
                var isDoor = opening.Kind != HideoutPlanOpening.KindWindow;
                var name = native?.DisplayName;
                if (name == null)
                {
                    name = isDoor ? "Door" : "Window";
                    numbers.TryGetValue(name, out var number);
                    numbers[name] = ++number;
                    name += " " + number;
                }
                specs.Add(new FixtureBaselineSpec
                {
                    FixtureId = id,
                    Kind = isDoor ? KindDoor : KindWindow,
                    DisplayName = name,
                    BaseDoorHealth = isDoor ? DefaultDoorHealth : 0,
                    BaseBarricadeHealth = isDoor ? BaseDoorBarricadeHealth : BaseWindowBarricadeHealth,
                    InitiallyBarricaded = native != null && native.InitiallyBarricaded,
                    InitiallyDestroyed = native != null && native.InitiallyDestroyed,
                    IsPerimeterDefense = perimeter.Contains(opening)
                });
            }
            _planSpecs = Tuple.Create(plan, (IReadOnlyList<FixtureBaselineSpec>)specs);
            return specs;
        }

        // Plans are never changed in place, so the object stands for its content.
        private static Tuple<HideoutPlan, IReadOnlyList<FixtureBaselineSpec>> _planSpecs;

        public static FixtureBaselineSpec FindSpec(HideoutState hideout, string fixtureId)
        {
            var specs = GetSpecs(hideout);
            for (var i = 0; i < specs.Count; i++)
            {
                if (string.Equals(specs[i].FixtureId, fixtureId, StringComparison.Ordinal))
                    return specs[i];
            }
            return null;
        }

        public static bool IsSupportedTrapType(string typeId)
        {
            if (string.IsNullOrEmpty(typeId))
                return false;
            for (var i = 0; i < SupportedTraps.Length; i++)
            {
                if (string.Equals(SupportedTraps[i], typeId, StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        public static int ComputeMaxBarricadeHealth(string kind, float barricadeHpMultiplier)
        {
            var baseHp = string.Equals(kind, KindDoor, StringComparison.OrdinalIgnoreCase)
                ? BaseDoorBarricadeHealth
                : BaseWindowBarricadeHealth;
            var mult = barricadeHpMultiplier > 0f && !float.IsNaN(barricadeHpMultiplier) && !float.IsInfinity(barricadeHpMultiplier)
                ? barricadeHpMultiplier
                : 1f;
            return (int)Math.Round(baseHp * mult, MidpointRounding.AwayFromZero);
        }

        public static HideoutFortificationRecord CreateBaseline(FixtureBaselineSpec spec, float barricadeHpMultiplier = 1f)
        {
            if (spec == null)
                throw new ArgumentNullException(nameof(spec));

            var isDoor = string.Equals(spec.Kind, KindDoor, StringComparison.OrdinalIgnoreCase);
            var maxBarricadeHp = ComputeMaxBarricadeHealth(spec.Kind, barricadeHpMultiplier);
            return new HideoutFortificationRecord
            {
                FixtureId = spec.FixtureId,
                Kind = isDoor ? KindDoor : KindWindow,
                DoorHealth = isDoor && !spec.InitiallyDestroyed ? spec.BaseDoorHealth : 0,
                MaxDoorHealth = isDoor ? spec.BaseDoorHealth : 0,
                Barricaded = spec.InitiallyBarricaded,
                BarricadeHealth = spec.InitiallyBarricaded ? maxBarricadeHp : 0,
                MaxBarricadeHealth = maxBarricadeHp,
                DoorDestroyed = isDoor && spec.InitiallyDestroyed,
                BarricadePlayerBuilt = false
            };
        }

        public static HideoutFortificationRecord ResolveEffective(HideoutState hideout, string fixtureId, float barricadeHpMultiplier = 1f)
        {
            if (hideout == null || string.IsNullOrEmpty(fixtureId))
                return null;

            if (hideout.Fortifications != null)
            {
                for (var i = 0; i < hideout.Fortifications.Count; i++)
                {
                    var rec = hideout.Fortifications[i];
                    if (rec != null && string.Equals(rec.FixtureId, fixtureId, StringComparison.Ordinal))
                        return rec.Clone();
                }
            }

            var spec = FindSpec(hideout, fixtureId) ?? FindSpec(hideout.LayoutId, hideout.LayoutVersion, fixtureId);
            return spec != null ? CreateBaseline(spec, barricadeHpMultiplier) : null;
        }

        /// <summary>
        /// Refunds scaled by remaining barricade HP so dismantling and rebuilding can never be cheaper than repair.
        /// Full HP yields 2 wood and 5 nails (matching Darkwood's native salvage rates).
        /// </summary>
        public static void GetDismantleRefund(string kind, int currentHp, int maxHp, out int wood, out int nails)
        {
            if (maxHp <= 0 || currentHp <= 0)
            {
                wood = 0;
                nails = 0;
                return;
            }
            var factor = string.Equals(kind, KindDoor, StringComparison.OrdinalIgnoreCase) ? 0.8 : 0.75;
            var ratio = Math.Max(0.0, Math.Min(1.0, (double)currentHp / maxHp));
            wood = (int)Math.Floor(BarricadeWoodCost * factor * ratio);
            nails = (int)Math.Floor(BarricadeNailCost * factor * ratio);
        }

        /// <summary>Deterministic 32-bit FNV-1a hash (independent of .NET randomized string.GetHashCode).</summary>
        public static int ComputeFnv1a(string value)
        {
            unchecked
            {
                const uint offsetBasis = 2166136261u;
                const uint prime = 16777619u;
                var hash = offsetBasis;
                if (!string.IsNullOrEmpty(value))
                {
                    for (var i = 0; i < value.Length; i++)
                    {
                        hash ^= value[i];
                        hash *= prime;
                    }
                }
                return (int)(hash & 0x7FFFFFFFu);
            }
        }
    }
}
