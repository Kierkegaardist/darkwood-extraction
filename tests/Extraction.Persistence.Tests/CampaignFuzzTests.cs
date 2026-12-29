using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using Newtonsoft.Json;
using Xunit;

namespace DarkwoodExtraction.Persistence.Tests
{
    /// <summary>
    /// Plays random campaigns against the real store: every action of every service with arguments that may or may not
    /// make sense, raids and sieges with random endings, and restarts in between. DWX_FUZZ sets how many campaigns,
    /// DWX_FUZZ_SEED where they start.
    /// </summary>
    public sealed class CampaignFuzzTests : IDisposable
    {
        private const int Steps = 160;
        private static readonly Dictionary<string, int> Successes = new Dictionary<string, int>();

        private readonly string _dir = Path.Combine(Path.GetTempPath(), "dwx-fuzz-" + Guid.NewGuid().ToString("N"));
        private readonly ContentCatalog _catalog = ContentCatalogLoader.LoadFromDirectory(FindContent());
        private readonly List<string> _log = new List<string>();
        private JsonCampaignStore _store;
        private object[] _services;
        private Random _random;
        private HideoutPlanRun _run;
        private WarArea _area;

        public static IEnumerable<object[]> Seeds()
        {
            int.TryParse(Environment.GetEnvironmentVariable("DWX_FUZZ"), out var count);
            int.TryParse(Environment.GetEnvironmentVariable("DWX_FUZZ_SEED"), out var first);
            return Enumerable.Range(first, count > 0 ? count : 12).Select(seed => new object[] { seed });
        }

        public void Dispose()
        {
            _store?.Dispose();
            if (Directory.Exists(_dir))
                Directory.Delete(_dir, true);
            var tally = Environment.GetEnvironmentVariable("DWX_FUZZ_TALLY");
            if (!string.IsNullOrEmpty(tally))
                File.WriteAllLines(tally, Successes.OrderBy(p => p.Key).Select(p => p.Value + " " + p.Key));
        }

        [Theory]
        [MemberData(nameof(Seeds))]
        public void A_random_campaign_stays_sound(int seed)
        {
            _random = new Random(seed);
            Open();
            if (seed % 3 != 0)
                Enrich();
            for (var i = 0; i < Steps; i++)
            {
                var before = JsonConvert.SerializeObject(_store.Current);
                try
                {
                    var roll = _random.Next(100);
                    if (roll < 9)
                        Raid();
                    else if (roll < 12)
                        Siege();
                    else if (roll < 15)
                        Reopen();
                    else if (roll < 17)
                        Enrich();
                    else if (roll < 35)
                        Recruit();
                    else if (roll < 45)
                        SetUp();
                    else
                    {
                        // Most make no sense at the moment, so there are a few tries.
                        for (var t = 0; t < 6 && !Act(before); t++)
                        {
                        }
                    }
                    Check();
                }
                catch (Exception ex)
                {
                    var cause = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
                    throw new Xunit.Sdk.XunitException($"seed {seed} step {i}: {cause}\n--- last steps\n" + string.Join("\n", _log.Skip(Math.Max(0, _log.Count - 12))));
                }
            }
            Reopen();
            Check();
        }

        // ---- actions ----

        private bool Act(string before)
        {
            var service = Pick(_services);
            var methods = service.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(m => m.ReturnType.GetProperty("Success") != null || m.Name == "EnsureSeeded" || m.Name == "PlaceStarters" || m.Name == "PlaceOldUpgrades" || m.Name == "FreeFromWalls").ToList();
            var method = Pick(methods);
            var arguments = method.GetParameters().Select(p => Argument(p)).ToArray();
            var name = service.GetType().Name + "." + method.Name;
            _log.Add(name + "(" + string.Join(", ", arguments.Select(a => a is string || a == null || a.GetType().IsPrimitive ? a ?? "null" : a.GetType().Name)) + ")");
            var held = _store.Current;
            var result = method.Invoke(service, arguments);
            Note(service, held);
            var success = result is bool done ? done : (bool)result.GetType().GetProperty("Success").GetValue(result);
            _log[_log.Count - 1] += success ? " OK" : " no: " + (result.GetType().GetProperty("Message") ?? result.GetType().GetProperty("Feedback"))?.GetValue(result);
            if (success)
            {
                lock (Successes)
                {
                    Successes.TryGetValue(name, out var n);
                    Successes[name] = n + 1;
                }
            }
            else
            {
                if (Environment.GetEnvironmentVariable("DWX_FUZZ_WHY") != null) lock (Successes) File.AppendAllText(Environment.GetEnvironmentVariable("DWX_FUZZ_WHY"), _log[_log.Count - 1] + "\n");
                Assert.True(before == JsonConvert.SerializeObject(_store.Current), name + " failed, but it has changed the campaign.");
            }
            return success;
        }

        private object Argument(ParameterInfo parameter)
        {
            var profile = _store.Current;
            var type = parameter.ParameterType;
            var name = parameter.Name.ToLowerInvariant();
            if (type == typeof(HomeInventorySnapshot))
                return profile.HomeInventory.Clone();
            if (type == typeof(bool))
                return _random.Next(2) == 0;
            if (type == typeof(float))
                return name.Contains("yaw") ? _random.Next(4) * 90f : name == "y" ? 0f : _random.Next(5) == 0 ? (float)(_random.NextDouble() * 1600 - 800) : Indoors(name.EndsWith("x"));
            if (type == typeof(int))
                return Pick(new[] { 1, 1, 1, 2, 3, 0, 5, 10, -1, 99, int.MaxValue });
            if (type.IsEnum)
                return Pick(Enum.GetValues(type).Cast<object>().ToList());
            if (type == typeof(NativeItemReference))
                return Reference(profile);
            if (type == typeof(TrapPlacementRequest))
                return new TrapPlacementRequest { Source = Reference(profile), WorldX = _random.Next(-600, 600), WorldZ = _random.Next(-600, 600) };
            if (type == typeof(HideoutPlanEdit))
                return Edit(profile);
            if (type == typeof(RoomBlueprint))
                return Pick(_catalog.Furniture.Rooms);
            if (type == typeof(PoweredRecipeSpec))
                return new PoweredRecipeSpec { OutputTypeId = Pick(_catalog.Items.Items).TypeId, Ingredients = Ingredients(), WorkbenchLevel = _random.Next(4), RequiresWorkbench = _random.Next(2) == 0 };
            if (type == typeof(PoweredWeaponUpgradeSpec))
                return new PoweredWeaponUpgradeSpec { Target = Reference(profile), UpgradeId = "up" + _random.Next(4), Ingredients = Ingredients() };
            if (type == typeof(RepairQuote))
            {
                return _services.OfType<HideoutActionService>().First().QuoteRepair(profile, profile.HomeInventory, Reference(profile),
                    new List<RepairRequirementEntry> { new RepairRequirementEntry { TypeId = "wood", Amount = 1 } }, 100f, true);
            }
            if (type == typeof(IEnumerable<GroupSpot>))
            {
                return Some(profile.Hideout.BuiltFurniture, 3).Select(f => new GroupSpot { FurnitureId = f.FurnitureId, TypeId = f.TypeId, X = f.WorldX + _random.Next(-2, 3) * 24, Z = f.WorldZ + _random.Next(-2, 3) * 24, Yaw = _random.Next(4) * 90f }).ToList();
            }
            if (typeof(IEnumerable<string>).IsAssignableFrom(type) && type != typeof(string))
                return name.Contains("furniture") ? Some(profile.Hideout.BuiltFurniture, 3).Select(f => f.FurnitureId).ToList()
                    : name.Contains("person") ? Some(TeamPolicy.Members(profile), 3).Select(p => p.Id).ToList()
                    : Some(_catalog.Items.Items, 2).Select(i => i.TypeId).ToList();
            if (type == typeof(string))
                return _random.Next(40) == 0 ? Pick(new[] { null, string.Empty, "nonsense" }) : Text(profile, parameter.Member.DeclaringType, name);
            return null;
        }

        /// <summary>The game does so after every action of the builder.</summary>
        private void Note(object service, CampaignProfile before)
        {
            if ((service is HideoutBuildService || service is HideoutStructureService || service is RoomBlueprintService || service is HideoutDefenseService) && !ReferenceEquals(before, _store.Current))
                _services.OfType<HideoutUndoService>().First().Note(before, _store.Current);
        }

        /// <summary>What hardly ever comes about by chance, and what can be done with it then.</summary>
        private void SetUp()
        {
            var actions = _services.OfType<HideoutActionService>().First();
            var building = _services.OfType<HideoutBuildService>().First();
            var team = _services.OfType<TeamService>().First();
            var undo = _services.OfType<HideoutUndoService>().First();
            var what = _random.Next(11);
            _log.Add("set up " + what);
            Change(p =>
            {
                foreach (var type in new[] { "wood", "nail", "rag", "junk", "wire", "woodLog", _catalog.Furniture.Crops[_random.Next(_catalog.Furniture.Crops.Count)].TypeId, "bread" })
                    InventoryOperations.AddItem(p.HomeInventory.Stash, new SerializedItem { TypeId = type, Amount = _random.Next(1, 30), Durability = -1f }, _catalog);
                p.Credits = Math.Max(p.Credits, _random.Next(4000));
                p.Hideout.GeneratorFuelUnits = Math.Max(p.Hideout.GeneratorFuelUnits, _random.Next(60));
            });
            string id;
            switch (what)
            {
                case 0:
                    var contracts = _services.OfType<ContractService>().First();
                    Change(contracts.EnsureContractsPopulated);
                    id = PickOrNull(_store.Current.Contracts.ActiveContracts)?.InstanceId;
                    if (_random.Next(3) == 0)
                    {
                        Try("reroll", () => contracts.RerollContract(id).Success);
                        break;
                    }
                    Change(p =>
                    {
                        var entry = p.Contracts.ActiveContracts.Find(c => c.InstanceId == id);
                        var wanted = _catalog.FindContract(entry?.ContractId);
                        if (entry == null)
                            return;
                        entry.Progress = entry.Target;
                        if (wanted?.Kind == ContractObjectiveKind.DeliverItems)
                            InventoryOperations.AddItem(p.HomeInventory.Stash, new SerializedItem { TypeId = wanted.TargetItemTypeId, Amount = wanted.TargetCount, Durability = _catalog.FindItem(wanted.TargetItemTypeId)?.NominalDurability ?? -1f }, _catalog);
                    });
                    Try("turn in", () => contracts.TurnInContract(id).Success);
                    Try("turn in twice", () => contracts.TurnInContract(id).Success);
                    break;
                case 1:
                    for (var t = 0; t < 30 && FarmPolicy.Beds(_catalog.Furniture, _store.Current).Count < 2; t++)
                        Built(building, () => building.Build("farm_mushrooms", Indoors(true), Indoors(false), _random.Next(4) * 90f).Success);
                    id = PickOrNull(FarmPolicy.Beds(_catalog.Furniture, _store.Current))?.FurnitureId;
                    Try("farm", () => team.UseFarm(id).Success);
                    if (_random.Next(2) == 0)
                        Change(p => p.Hideout.BuiltFurniture.ForEach(b => b.CropAge += string.IsNullOrEmpty(b.CropTypeId) ? 0 : 3));
                    if (_random.Next(2) == 0)
                        Try("farm", () => team.UseFarm(id).Success);
                    if (_random.Next(2) == 0)
                        Built(building, () => building.Scrap(id).Success);
                    break;
                case 2:
                    var rooms = _services.OfType<RoomBlueprintService>().First();
                    var kitchen = _catalog.Furniture.Rooms.Find(r => r.DisplayName == "KITCHEN");
                    for (var t = 0; t < 40 && TeamPolicy.MealHealth(_catalog.Furniture, _store.Current) == 0; t++)
                        Built(rooms, () => rooms.Build(kitchen, _random.Next(-25, 26), _random.Next(-25, 26), _random.Next(4), true).Success);
                    Try("feed", () => team.Feed().Success);
                    break;
                case 3:
                    Try("saw", () => actions.SawLogs(_store.Current.HomeInventory.Clone(), _random.Next(1, 6)).Success);
                    break;
                case 4:
                    Change(p => p.Upgrades.MedStationLevel = Math.Max(1, p.Upgrades.MedStationLevel));
                    Try("treatment", () => actions.PrepareEmergencyTreatment().Success);
                    break;
                case 5:
                    Change(p =>
                    {
                        foreach (var record in p.Hideout.Fortifications)
                        {
                            record.DoorDestroyed = record.MaxDoorHealth > 0 && !record.Barricaded && _random.Next(3) == 0;
                            record.DoorHealth = record.DoorDestroyed ? 0 : _random.Next(record.MaxDoorHealth + 1);
                            record.BarricadeHealth = record.Barricaded ? _random.Next(1, Math.Max(2, record.MaxBarricadeHealth)) : 0;
                        }
                    });
                    foreach (var record in _store.Current.Hideout.Fortifications.ToList())
                    {
                        if (record.DoorDestroyed)
                            Try("rebuild door", () => actions.RebuildDoor(_store.Current.HomeInventory.Clone(), record.FixtureId).Success);
                        else
                            Try("repair fixture", () => actions.RepairFixture(_store.Current.HomeInventory.Clone(), record.FixtureId).Success);
                    }
                    break;
                case 6:
                    var wall = PickOrNull(_catalog.Furniture.Pieces.Where(HideoutBuildPolicy.IsBarricade));
                    for (var t = 0; t < 10; t++)
                        Built(building, () => building.Build(wall.TypeId, Indoors(true), Indoors(false), _random.Next(4) * 90f).Success);
                    Change(p => p.Hideout.BuiltFurniture.ForEach(b => b.Health = b.Health > 0 ? _random.Next(b.Health) : 0));
                    Try("repair", () => building.Repair(null).Success);
                    break;
                case 7:
                    Change(p =>
                    {
                        p.Credits = 0;
                        p.HomeInventory.Stash.Slots.Clear();
                        p.HomeInventory.PlayerInventory.Slots.Clear();
                        p.HomeInventory.Hotbar.Slots.Clear();
                    });
                    Try("recovery kit", () => _services.OfType<TradeServiceCore>().First().ClaimRecoveryKit().Success);
                    Try("recovery kit twice", () => _services.OfType<TradeServiceCore>().First().ClaimRecoveryKit().Success);
                    break;
                case 8:
                    Change(p =>
                    {
                        foreach (var bed in FarmPolicy.Beds(_catalog.Furniture, p))
                        {
                            bed.CropTypeId = Pick(_catalog.Furniture.Crops).TypeId;
                            bed.CropAge = _random.Next(4);
                        }
                    });
                    var start = Holdings();
                    var steps = 0;
                    for (var t = 0; t < 6; t++)
                    {
                        var piece = Pick(_catalog.Furniture.Pieces);
                        steps += Built(building, () => building.Build(piece.TypeId, Indoors(true), Indoors(false), _random.Next(4) * 90f).Success) ? 1 : 0;
                        id = PickOrNull(_store.Current.Hideout.BuiltFurniture)?.FurnitureId;
                        if (_random.Next(2) == 0)
                            steps += Built(building, () => building.Scrap(id).Success) ? 1 : 0;
                    }
                    var back = 0;
                    while (back < steps && Try("undo all", () => undo.Undo().Success))
                        back++;
                    if (back == steps)
                        Assert.Equal(start, Holdings());
                    break;
                case 9:
                    var defense = _services.OfType<HideoutDefenseService>().First();
                    var bear = HideoutFortificationCatalog.TrapBearTrap;
                    Change(p => InventoryOperations.AddItem(p.HomeInventory.Stash, new SerializedItem { TypeId = bear, Amount = 3, Durability = -1f }, _catalog));
                    var traps = TrapsOwned(bear);
                    for (var t = 0; t < 8; t++)
                        Built(defense, () => defense.PlaceTrap(bear, _random.Next(-600, 600), 0f, _random.Next(-600, 600), _random.Next(4) * 90f).Success);
                    Assert.Equal(traps, TrapsOwned(bear));
                    for (var t = 0; t < 4; t++)
                    {
                        id = PickOrNull(_store.Current.Hideout.PlacedTraps)?.TrapId;
                        Try("move trap", () => defense.MoveTrap(id, _random.Next(-600, 600), _random.Next(-600, 600), 0f).Success);
                    }
                    Assert.Equal(traps, TrapsOwned(bear));
                    if (_random.Next(2) == 0)
                        Change(p => p.Hideout.PlacedTraps.Where(x => _random.Next(3) == 0).ToList().ForEach(x => x.Triggered = !(x.Armed = false)));
                    traps = TrapsOwned(bear) - _store.Current.Hideout.PlacedTraps.Count(x => x.TypeId == bear && x.Triggered);
                    foreach (var trap in _store.Current.Hideout.PlacedTraps.Where(x => _random.Next(3) > 0).ToList())
                    {
                        if (_random.Next(2) == 0)
                            Built(defense, () => defense.RemoveTrap(trap.TrapId).Success);
                        else
                            // Turns it into scrap.
                            traps -= Try("disarm trap", () => actions.DisarmTrap(_store.Current.HomeInventory.Clone(), trap.TrapId).Success) && trap.TypeId == bear && !trap.Triggered ? 1 : 0;
                    }
                    Assert.Equal(traps, TrapsOwned(bear) - _store.Current.Hideout.PlacedTraps.Count(x => x.TypeId == bear && x.Triggered));
                    break;
                case 10:
                    Change(p =>
                    {
                        p.Hideout.GeneratorOn = false; p.Hideout.GeneratorFuelUnits = _random.Next(5);
                        p.Upgrades.WorkbenchLevel = Math.Max(p.Upgrades.WorkbenchLevel, _random.Next(1, 4));
                        for (var t = 0; t < 2; t++)
                            InventoryOperations.AddItem(p.HomeInventory.Stash, new SerializedItem { TypeId = "gasoline", Amount = 1, Durability = _random.Next(3) == 0 ? -1f : (float)(_random.NextDouble() * GeneratorFuelService.GasolineNominalDurability) }, _catalog);
                    });
                    for (var t = 0; t < 3; t++)
                    {
                        var can = _store.Current.HomeInventory.Stash.Slots.Find(x => x.Item?.TypeId == "gasoline" && x.Item.Amount == 1);
                        if (can == null)
                            break;
                        var fuel = Fuel();
                        Try("refuel", () => actions.RefuelGenerator(_store.Current.HomeInventory.Clone(), new NativeItemReference { ContainerKind = "stash", SlotIndex = can.Index, InstanceId = can.Item.InstanceId, TypeId = "gasoline", Amount = 1 }).Success);
                        Assert.InRange(Fuel(), fuel - 0.01, fuel + 0.01);
                    }
                    Try("power", () => actions.SetGeneratorPower(true).Success);
                    var recipe = PickOrNull(_catalog.Recipes.Recipes.Where(x => x.WorkbenchLevel > 1 || _random.Next(8) == 0));
                    Change(p =>
                    {
                        if (_random.Next(4) > 0)
                        {
                            p.Hideout.GeneratorFuelUnits = Math.Max(20, p.Hideout.GeneratorFuelUnits);
                            p.Hideout.GeneratorOn = true;
                            p.Upgrades.WorkbenchLevel = 3;
                            foreach (var slot in Some(p.HomeInventory.Stash.Slots, 10))
                                p.HomeInventory.Stash.Slots.Remove(slot);
                        }
                        foreach (var part in recipe.Ingredients)
                            InventoryOperations.AddItem(p.HomeInventory.Stash, new SerializedItem { TypeId = part.TypeId, Amount = part.Amount, Durability = _catalog.FindItem(part.TypeId)?.NominalDurability ?? -1f }, _catalog);
                    });
                    var made = InventoryOperations.EnumerateOwned(_store.Current).Where(x => x.TypeId == recipe.OutputTypeId).Sum(x => x.Amount);
                    if (Try("craft", () => Why(actions.ExecutePoweredCraft(_store.Current.HomeInventory.Clone(), new PoweredRecipeSpec { OutputTypeId = recipe.OutputTypeId, OutputAmount = recipe.OutputAmount, InitialAmmo = recipe.InitialAmmo, Ingredients = recipe.Ingredients, WorkbenchLevel = 1, RequiresWorkbench = true })))
                        && recipe.Ingredients.All(x => x.TypeId != recipe.OutputTypeId))
                        Assert.Equal(made + recipe.OutputAmount, InventoryOperations.EnumerateOwned(_store.Current).Where(x => x.TypeId == recipe.OutputTypeId).Sum(x => x.Amount));
                    break;
            }
            for (var t = _random.Next(5); t > 0; t--)
            {
                Try("undo", () => undo.Undo().Success);
                Check();
            }
        }

        private bool Why(HideoutActionResult result)
        {
            if (!result.Success && Environment.GetEnvironmentVariable("DWX_FUZZ_WHY") != null) lock (Successes) File.AppendAllText(Environment.GetEnvironmentVariable("DWX_FUZZ_WHY"), "craft: " + result.Feedback + "\n");
            return result.Success;
        }

        /// <summary>Those that are set included.</summary>
        private int TrapsOwned(string typeId)
        {
            var p = _store.Current;
            return InventoryOperations.EnumerateOwned(p).Where(i => i.TypeId == typeId).Sum(i => i.Amount) + p.Hideout.PlacedTraps.Count(t => t.TypeId == typeId);
        }

        /// <summary>In the generator and in all cans, in units.</summary>
        private double Fuel()
        {
            var p = _store.Current;
            return p.Hideout.GeneratorFuelUnits + InventoryOperations.EnumerateOwned(p).Where(i => i.TypeId == "gasoline")
                .Sum(i => i.Amount * (i.Durability < 0f ? GeneratorFuelService.GasolineNominalDurability : i.Durability) / (double)GeneratorFuelService.DurabilityPerFuelUnit);
        }

        private void Change(Action<CampaignProfile> change)
        {
            _store.ApplyProfileMutation(p =>
            {
                change(p);
                return p;
            }, Revision);
        }

        private bool Built(object service, Func<bool> build)
        {
            var before = _store.Current;
            if (!Try("build", build))
                return false;
            Note(service, before);
            var had = before.Hideout.BuiltFurniture;
            var has = _store.Current.Hideout.BuiltFurniture;
            _log.Add("   +" + string.Join(",", has.Where(a => !had.Exists(b => b.FurnitureId == a.FurnitureId)).Select(a => a.TypeId)) + " -" + string.Join(",", had.Where(a => !has.Exists(b => b.FurnitureId == a.FurnitureId)).Select(a => a.TypeId + " hp " + a.Health)));
            return true;
        }

        /// <summary>All that taking things back must not change.</summary>
        private string Holdings()
        {
            var p = _store.Current;
            return p.Credits + " | " + string.Join(", ", InventoryOperations.EnumerateOwned(p).GroupBy(i => i.TypeId).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => g.Key + " " + g.Sum(i => i.Amount)))
                + " | " + string.Join(", ", p.Hideout.BuiltFurniture.OrderBy(b => b.FurnitureId, StringComparer.Ordinal).Select(b => b.FurnitureId + b.CropTypeId + b.CropAge));
        }

        private bool Try(string name, Func<bool> action)
        {
            var before = JsonConvert.SerializeObject(_store.Current);
            var success = action();
            _log.Add(name + (success ? " OK" : " no"));
            if (!success)
                Assert.True(before == JsonConvert.SerializeObject(_store.Current), name + " failed, but it has changed the campaign.");
            lock (Successes)
            {
                Successes.TryGetValue("- " + name + (success ? "" : " (no)"), out var n);
                Successes["- " + name + (success ? "" : " (no)")] = n + 1;
            }
            return success;
        }

        /// <summary>One coordinate of a spot in the house; the x is asked for first.</summary>
        private float Indoors(bool x)
        {
            if (x)
                _run = PickOrNull(HideoutStructurePolicy.PlanOf(_store.Current).Floor);
            var cell = _run == null ? 0 : x ? _run.Start + _random.Next(_run.Length) : _run.Line;
            return HideoutPlanGrid.ToWorld(cell) + HideoutPlanGrid.CellSize * (float)_random.NextDouble();
        }

        private string Text(CampaignProfile profile, Type service, string name)
        {
            if (name.Contains("person")) return PickOrNull(profile.Population?.People.Where(p => TeamPolicy.IsMember(p) || _random.Next(8) == 0))?.Id;
            if (name.Contains("merchant")) return Pick(_catalog.Merchants.Merchants).MerchantId;
            if (name.Contains("step"))
            {
                var lines = _catalog.Questlines.Questlines.SelectMany(q => q.Steps.Take(2)).ToList();
                return Pick(lines).Contract.ContractId;
            }
            if (name.Contains("sector") && service == typeof(DiplomacyService)) return (_area = PickOrNull(profile.War?.Areas))?.SectorId;
            if (name.Contains("sector")) return Pick(_catalog.Raids.Raids).SectorId;
            if (name.Contains("landmark")) return _area?.LandmarkId;
            if (name.Contains("contract")) return PickOrNull(profile.Contracts.ActiveContracts)?.InstanceId;
            if (name.Contains("upgrade")) return Pick(_catalog.Upgrades.Upgrades).UpgradeId;
            if (name.Contains("trap")) return PickOrNull(profile.Hideout.PlacedTraps)?.TrapId;
            if (name.Contains("fixture")) return PickOrNull(HideoutDefensePolicy.Openings(_catalog.Furniture, profile))?.Id;
            if (name.Contains("bed")) return PickOrNull(profile.Hideout.BuiltFurniture.Where(f => HideoutBuildPolicy.IsBed(_catalog.Furniture.Pieces.Find(p => p.TypeId == f.TypeId))))?.FurnitureId;
            if (name.Contains("furniture")) return PickOrNull(profile.Hideout.BuiltFurniture)?.FurnitureId;
            if (name.Contains("mess")) return PickOrNull(profile.Hideout.Mess)?.Id;
            if (name.Contains("duty")) return Pick(TeamPolicy.Duties.ToList());
            if (name.Contains("task")) return PickOrNull(_catalog.Team.TripTasks)?.Id;
            if (name.Contains("branch")) return Pick(new OvenPerkService().GetAllPerks().ToList()).BranchId;
            if (name.Contains("skill")) return Pick(new OvenPerkService().GetAllSkills().ToList()).SkillId;
            if (name.Contains("instance")) return PickOrNull(InventoryOperations.EnumerateOwned(profile))?.InstanceId;
            if (name == "subject") return _random.Next(2) == 0 ? Pick(FactionStandingPolicy.All.ToList()).FactionId : PickOrNull(profile.War?.Calls)?.Id;
            if (name == "typeid")
            {
                if (service == typeof(HideoutBuildService)) return Pick(_catalog.Furniture.Pieces).TypeId;
                if (service == typeof(HideoutDefenseService)) return Pick(new[] { "beartrap", "trap_bear", "wood", Pick(_catalog.Items.Items).TypeId });
                return Pick(_catalog.Merchants.Merchants.SelectMany(m => m.Offers).ToList()).TypeId;
            }
            return "name";
        }

        private NativeItemReference Reference(CampaignProfile profile)
        {
            var home = profile.HomeInventory;
            var places = new Dictionary<string, SerializedInventory> { ["stash"] = home.Stash, ["backpack"] = home.PlayerInventory, ["hotbar"] = home.Hotbar };
            var place = Pick(places.ToList());
            var slot = PickOrNull(place.Value.Slots.Where(s => s?.Item != null));
            return slot == null ? new NativeItemReference() : new NativeItemReference { ContainerKind = place.Key, SlotIndex = slot.Index, InstanceId = slot.Item.InstanceId, TypeId = slot.Item.TypeId, Amount = slot.Item.Amount };
        }

        private List<RecipeIngredientSpec> Ingredients()
        {
            return Some(_catalog.Items.Items, 2).Select(i => new RecipeIngredientSpec { TypeId = _random.Next(2) == 0 ? "wood" : i.TypeId, Amount = _random.Next(1, 3) }).ToList();
        }

        private HideoutPlanEdit Edit(CampaignProfile profile)
        {
            int x = _random.Next(-14, 15), z = _random.Next(-14, 15);
            return new HideoutPlanEdit
            {
                Tool = Pick(Enum.GetValues(typeof(HideoutPlanTool)).Cast<HideoutPlanTool>().ToList()),
                X0 = x, Z0 = z, X1 = x + _random.Next(0, 7), Z1 = z + _random.Next(0, 7),
                Vertical = _random.Next(2) == 0, Line = _random.Next(-14, 15), From = _random.Next(-14, 15), Length = _random.Next(0, 6),
                Flip = _random.Next(2) == 0, Style = _random.Next(-1, 6)
            };
        }

        /// <summary>The team only grows with free beds, so it gets some, and then something to do.</summary>
        private void Recruit()
        {
            var service = _services.OfType<TeamService>().First();
            var building = _services.OfType<HideoutBuildService>().First();
            var beds = _catalog.Furniture.Pieces.Where(HideoutBuildPolicy.IsBed).ToList();
            _store.ApplyProfileMutation(p =>
            {
                p.Credits = Math.Max(p.Credits, 2000);
                PeopleRoster.EnsureInitialized(p);
                foreach (var material in beds.SelectMany(b => HideoutBuildPolicy.Materials(b)))
                    InventoryOperations.AddItem(p.HomeInventory.Stash, new SerializedItem { TypeId = material.Key, Amount = material.Value, Durability = -1f }, _catalog);
                return p;
            }, Revision);
            for (var t = 0; t < 25 && TeamPolicy.FreeBeds(_catalog.Furniture, _store.Current) < 3; t++)
                building.Build(Pick(beds).TypeId, Indoors(true), Indoors(false), _random.Next(4) * 90f);
            if (TeamPolicy.Members(_store.Current).Count < 3)
            {
                _store.ApplyProfileMutation(p =>
                {
                    TeamPolicy.Join(_catalog, p, p.Population.People.Find(x => x.FactionId.Length == 0), 50, Pick(_catalog.Team.Weapons).TypeId);
                    return p;
                }, Revision);
                Check();
            }
            var man = PickOrNull(TeamPolicy.Members(_store.Current));
            if (man == null)
                return;
            _log.Add("orders for " + man.Id);
            if (_random.Next(6) == 0)
            {
                service.Dismiss(man.Id);
                return;
            }
            foreach (var weapon in Some(service.Weapons(_store.Current), 2))
                service.Arm(man.Id, weapon.InstanceId);
            service.GiveAmmo(man.Id, _random.Next(1, 20));
            service.GiveBandage(man.Id, false);
            if (_random.Next(2) == 0)
                service.SetSquad(man.Id, true);
            else
                service.SendOnTrip(Pick(_catalog.Team.Trips).SectorId, new List<string> { man.Id });
        }

        // ---- raids and sieges ----

        private void Raid()
        {
            if (_store.Current.Hideout.PendingSiege != null)
            {
                Assert.Throws<InvalidRunTransitionException>(() => _store.PrepareDeployment(_store.Current.HomeInventory, "dry_meadow", 1, Revision));
                Siege();
                return;
            }
            var raids = _catalog.Raids.Raids.Concat(_catalog.Bases.Raids).ToList();
            var sector = Pick(raids);
            var home = _store.Current.HomeInventory.Clone();
            // Something to lose.
            foreach (var slot in Some(home.Stash.Slots, 3))
            {
                var free = InventoryOperations.FindFreeSlot(home.PlayerInventory);
                if (free < 0)
                    break;
                home.Stash.Slots.Remove(slot);
                InventoryOperations.SetSlot(home.PlayerInventory, free, slot.Item);
            }
            var options = _random.Next(2) == 0 ? null : new DeploymentOptions { Insure = true, QuotedInsuranceFee = RaidInsurancePolicy.Quote(home, _catalog, _store.Current).Fee };
            var credits = _store.Current.Credits;
            try
            {
                _store.PrepareDeployment(home, sector.SectorId, _random.Next(), options, Revision);
            }
            catch (InvalidOperationException ex)
            {
                _log.Add("raid " + sector.SectorId + " refused: " + ex.Message);
                return;
            }
            var run = _store.Current.ActiveRun.RunId;
            var end = _random.Next(10);
            _log.Add("raid " + sector.SectorId + " ending " + end);
            if (end == 0)
            {
                Reopen();
                _store.RecoverInterruptedRun(_catalog, out _);
                Assert.Equal(credits, _store.Current.Credits);
                return;
            }
            _store.CommitRaidActive(run, Revision);
            if (end == 1)
            {
                Reopen();
                _store.RecoverInterruptedRun(_catalog, out _);
                return;
            }
            var facts = Facts(sector);
            var outcome = end < 7 ? RunOutcomeKind.Extracted : end < 9 ? RunOutcomeKind.KilledInAction : RunOutcomeKind.Abandoned;
            var ledger = _store.Current.ActiveRun;
            var survivors = ledger.DeployedLoadout.Clone();
            foreach (var slot in Some(survivors.PlayerInventory.Slots, 2))
                survivors.PlayerInventory.Slots.Remove(slot);
            foreach (var found in Loot(6))
            {
                var free = InventoryOperations.FindFreeSlot(survivors.PlayerInventory);
                if (free >= 0)
                    InventoryOperations.SetSlot(survivors.PlayerInventory, free, found);
            }
            _store.CaptureOutcome(new RunOutcomeCapture
            {
                RunId = run,
                Outcome = outcome,
                Facts = facts,
                SurvivingInventory = outcome == RunOutcomeKind.Extracted ? survivors : null,
                SecurePouch = _random.Next(3) == 0 ? null : ledger.DeployedSecurePouch.Clone(),
                SurvivalSeconds = _random.Next(2000),
                ReachedNightfall = _random.Next(3) == 0,
                ExtractionPointName = "X"
            }, Revision);
            if (_random.Next(3) == 0)
                Reopen();
            _store.CommitSettlement(run, _catalog, Revision, out var report);
            Assert.NotNull(report);
            Assert.Null(_store.Current.ActiveRun);
            var settled = JsonConvert.SerializeObject(_store.Current);
            _store.CommitSettlement(run, _catalog, 0, out _);
            Assert.Equal(settled, JsonConvert.SerializeObject(_store.Current));
        }

        private CapturedRaidFacts Facts(RaidDefinition sector)
        {
            var profile = _store.Current;
            var facts = new CapturedRaidFacts
            {
                SectorId = sector.SectorId,
                ExtractionKind = Pick(new[] { "radio", "shortcut", "" }),
                HvtDefeated = _random.Next(6) == 0,
                VaultsUnlocked = _random.Next(2),
                FieldCachesLooted = _random.Next(3),
                MutantKills = _random.Next(5),
                BaseTheft = _random.Next(6) == 0,
                BaseChiefKilled = _random.Next(8) == 0,
                BaseArmoryOpened = _random.Next(8) == 0,
                BaseArmoryIssued = _random.Next(8) == 0,
                BaseDefended = _random.Next(8) == 0,
                AssaultLeaderKilled = _random.Next(8) == 0,
                BaseLost = _random.Next(8) == 0,
                TradeCredits = _random.Next(3) == 0 ? _random.Next(-3000, 3000) : 0,
                Health = _random.Next(3) == 0 ? (float?)null : (float)_random.NextDouble()
            };
            foreach (var faction in Some(FactionStandingPolicy.All, 2))
                facts.FactionKills[faction.FactionId] = _random.Next(0, 12);
            facts.SuppliedFactions.AddRange(Some(FactionStandingPolicy.All, 1).Select(f => f.FactionId));
            foreach (var area in Some(profile.War.Areas, 5))
            {
                var key = WarPolicy.LossKey(area.LandmarkId, Pick(FactionStandingPolicy.All.ToList()).FactionId);
                facts.AreaLosses[key] = _random.Next(1, 9);
                if (_random.Next(2) == 0)
                    facts.AreaKills[key] = _random.Next(0, facts.AreaLosses[key] + 1);
                if (_random.Next(3) == 0)
                    facts.BurnedOutposts.Add(WarPolicy.LossKey(area.LandmarkId, area.Holder));
                if (_random.Next(3) == 0)
                    facts.ReinforcedOutposts.Add(WarPolicy.LossKey(area.LandmarkId, area.Holder));
            }
            facts.SoldInstanceIds.AddRange(Some(InventoryOperations.EnumerateItems(profile.ActiveRun.DeployedLoadout).ToList(), 2).Select(i => i.InstanceId));
            facts.People = Fates(profile, true);
            return facts;
        }

        private List<PersonFate> Fates(CampaignProfile profile, bool raid)
        {
            var people = profile.Population?.People ?? new List<Person>();
            var fates = raid ? Some(people, 8) : new List<Person>();
            fates.AddRange(people.Where(p => p.InSquad || !raid && TeamPolicy.IsAtHome(p)).Where(p => !fates.Contains(p)).ToList());
            return fates.Select(p =>
            {
                var fate = new PersonFate
                {
                    PersonId = p.Id,
                    Dead = _random.Next(5) == 0,
                    Wounded = _random.Next(4) == 0,
                    HitByPlayer = _random.Next(6) == 0,
                    Helped = _random.Next(6) == 0,
                    Treated = _random.Next(6) == 0,
                    Bond = _random.Next(3) == 0 ? _random.Next(1, 130) : 0,
                    Freed = _random.Next(8) == 0,
                    Rescued = _random.Next(8) == 0,
                    Escort = _random.Next(8) == 0,
                    FoughtBeside = _random.Next(8) == 0,
                    WentDown = _random.Next(6) == 0,
                    Shots = _random.Next(30),
                    Kills = _random.Next(4),
                    FoundRounds = _random.Next(10),
                    BandagesUsed = _random.Next(2),
                    RoundsGiven = _random.Next(6),
                    Aid = _random.Next(3)
                };
                if (raid && !TeamPolicy.IsMember(p) && _random.Next(2) == 0)
                {
                    fate.Recruited = true;
                    fate.RecruitPrice = _random.Next(0, 400);
                    fate.OwnWeapon = Pick(_catalog.Team.Weapons).TypeId;
                }
                if (raid && p.InSquad)
                    fate.Carried = Loot(3);
                return fate;
            }).ToList();
        }

        private List<SerializedItem> Loot(int most)
        {
            return Some(_catalog.Items.Items, most).Select(i => new SerializedItem
            {
                TypeId = i.TypeId, Amount = _random.Next(1, Math.Max(2, i.MaxStack + 1)), Durability = i.NominalDurability, Origin = ItemOrigin.FoundInRaid
            }).ToList();
        }

        private void Siege()
        {
            if (_store.Current.Hideout.PendingSiege == null)
            {
                _store.ApplyProfileMutation(p =>
                {
                    p.Hideout.Heat = 100;
                    p.Hideout.PendingSiege = new PendingSiegeRecord { Kind = _random.Next(2) == 0 ? SiegeKind.ScavengerRaid : SiegeKind.NightfallSwarm, ThreatTier = _random.Next(1, 4), Seed = _random.Next(), TriggeredUtc = DateTime.UtcNow };
                    if (p.Hideout.PendingSiege.Kind == SiegeKind.ScavengerRaid)
                        p.Hideout.PendingSiege.AttackerFactionId = Pick(FactionStandingPolicy.All.ToList()).FactionId;
                    return p;
                }, Revision);
            }
            _store.PrepareSiege(_store.Current.HomeInventory, Revision);
            var id = _store.Current.ActiveSiege.SiegeId;
            var end = _random.Next(6);
            _log.Add("siege ending " + end);
            if (end > 0)
                _store.CommitSiegeActive(id, Revision);
            var profile = _store.Current;
            var barricades = profile.Hideout.BuiltFurniture.Where(f => f.Health > 0).ToDictionary(f => f.FurnitureId, f => _random.Next(0, f.Health + 1));
            var traps = profile.Hideout.PlacedTraps.Where(t => _random.Next(2) == 0).Select(t => { var c = t.Clone(); c.Triggered = _random.Next(2) == 0; c.Armed = !c.Triggered; return c; }).ToList();
            var fixtures = profile.Hideout.Fortifications.Select(f => { var c = f.Clone(); if (_random.Next(2) == 0 && c.Barricaded) { c.Barricaded = c.BarricadePlayerBuilt = false; c.BarricadeHealth = 0; } return c; }).ToList();
            var people = Fates(profile, false);
            if (end > 1)
                _store.CheckpointSiege(id, fixtures, traps, _random.Next(200), 30f, 2, Revision, barricades, people);
            if (end < 3)
            {
                Reopen();
                _store.RecoverInterruptedSiege(_catalog, out _);
            }
            else
            {
                var outcome = end == 3 ? SiegeOutcomeKind.Defeat : SiegeOutcomeKind.Victory;
                _store.CaptureSiegeOutcome(new SiegeOutcomeCapture
                {
                    SiegeId = id, Outcome = outcome, SurvivingLoadout = profile.ActiveSiege.DeployedLoadout.Clone(), Fortifications = fixtures, Traps = traps,
                    Barricades = barricades, People = people, FuelConsumed = _random.Next(300), SurvivalSeconds = 60, EnemiesDefeated = _random.Next(9), Health = 0.5f
                }, Revision);
                if (_random.Next(3) == 0)
                    Reopen();
                _store.CommitSiegeSettlement(id, _catalog, Revision, out var report);
                Assert.NotNull(report);
            }
            Assert.Null(_store.Current.ActiveSiege);
            Assert.Null(_store.Current.Hideout.PendingSiege == null || end == 0 ? null : _store.Current.Hideout.PendingSiege);
        }

        /// <summary>Means for the actions that cost something.</summary>
        private void Enrich()
        {
            _log.Add("enrich");
            _store.ApplyProfileMutation(p =>
            {
                p.Credits = Math.Max(p.Credits, _random.Next(20000));
                p.Upgrades.FieldRadioLevel = Math.Max(p.Upgrades.FieldRadioLevel, _random.Next(3));
                p.Upgrades.WorkbenchLevel = Math.Max(p.Upgrades.WorkbenchLevel, _random.Next(4));
                p.Hideout.RawEssence += _random.Next(12);
                p.Hideout.CookedEssence += _random.Next(12);
                p.Hideout.GeneratorFuelUnits = Math.Max(p.Hideout.GeneratorFuelUnits, _random.Next(200));
                foreach (var faction in FactionStandingPolicy.All)
                {
                    if (_random.Next(3) == 0)
                        p.FactionStanding[faction.FactionId] = _random.Next(FactionStandingPolicy.MinStanding, FactionStandingPolicy.MaxStanding + 1);
                }
                var types = _catalog.Furniture.Pieces.SelectMany(d => HideoutBuildPolicy.Materials(d)).Select(m => m.Key).Concat(new[] { "wood", "nail", "gasoline", "bandage", "beartrap" })
                    .Concat(_catalog.Team.Weapons.SelectMany(w => new[] { w.TypeId, w.AmmoTypeId })).Where(t => _catalog.FindItem(t ?? string.Empty) != null).Distinct().ToList();
                foreach (var type in Some(types, 14))
                {
                    var entry = _catalog.FindItem(type);
                    InventoryOperations.AddItem(p.HomeInventory.Stash, new SerializedItem { TypeId = type, Amount = Math.Max(1, entry.MaxStack), Durability = entry.NominalDurability }, _catalog);
                }
                return p;
            }, Revision);
        }

        // ---- what must always hold ----

        private void Check()
        {
            var p = _store.Current;
            Assert.True(p.Credits >= 0, "credits " + p.Credits);
            Assert.True(p.Standing >= 0, "standing " + p.Standing);
            Assert.True(p.Hideout.RawEssence >= 0 && p.Hideout.CookedEssence >= 0, "essence");
            Assert.InRange(p.Hideout.Heat, 0, 100);
            Assert.InRange(p.Hideout.HealthShare, 0f, 1f);
            Assert.InRange(p.Hideout.GeneratorFuelUnits, 0, new GeneratorFuelService().GetMaxFuelCapacity(p));
            Assert.All(p.FactionStanding.Values, v => Assert.InRange(v, FactionStandingPolicy.MinStanding, FactionStandingPolicy.MaxStanding));
            Assert.All(p.MerchantTrust.Values, v => Assert.InRange(v, MerchantTrustPolicy.MinTrust, MerchantTrustPolicy.MaxTrust));

            var items = InventoryOperations.EnumerateOwned(p).Concat(InventoryOperations.EnumerateReserved(p))
                .Concat((p.Population?.People ?? new List<Person>()).SelectMany(x => new[] { x.Weapon, x.Melee }.Concat(x.TripGear ?? new List<SerializedItem>())).Where(i => i != null)).ToList();
            var twice = items.GroupBy(i => i.InstanceId).FirstOrDefault(g => g.Count() > 1);
            Assert.True(twice == null, "the same item twice: " + twice?.First().TypeId);
            Assert.All(items, i => Assert.True(i.Amount > 0, i.TypeId + " x" + i.Amount));
            foreach (var inventory in InventoryOperations.EnumerateAllInventories(p.HomeInventory))
            {
                Assert.Equal(inventory.Slots.Count, inventory.Slots.Select(s => s.Index).Distinct().Count());
                Assert.All(inventory.Slots, s => Assert.InRange(s.Index, 0, inventory.Capacity - 1));
            }

            var built = p.Hideout.BuiltFurniture;
            Assert.Equal(built.Count, built.Select(f => f.FurnitureId).Distinct().Count());
            if (p.Population != null)
            {
                var people = p.Population.People;
                Assert.Equal(people.Count, people.Select(x => x.Id).Distinct().Count());
                Assert.All(people, x => Assert.True(x.Rounds >= 0 && x.Bandages >= 0 && x.WoundedFor >= 0 && x.GrudgeFor >= 0 && x.Bond is >= 0 and <= PersonBondPolicy.FriendBond && !(x.Grateful && x.GrudgeFor > 0) && x.TripRaids >= 0 && x.MissingFor >= 0, x.Name));
                Assert.True(TeamPolicy.Squad(p).Count <= _catalog.Team.SquadSize, "squad of " + TeamPolicy.Squad(p).Count);
            }
            if (p.War != null)
            {
                Assert.All(p.War.Areas, a => Assert.InRange(a.Hold, 0, WarPolicy.MaxHold));
                Assert.True(p.War.Calls.Count <= DiplomacyPolicy.MaxCalls, "calls " + p.War.Calls.Count);
                Assert.Equal(p.War.Calls.Count, p.War.Calls.Select(c => c.Id).Distinct().Count());
                Assert.All(p.War.Treaties, t => Assert.True(t.RaidsLeft > 0, "a treaty that is over"));
                Assert.All(p.War.Bases, b => Assert.True(b.HitFor >= 0 && b.ChiefGoneFor >= 0 && b.ArmoryEmptyFor >= 0 && b.BeatenFor >= 0, b.FactionId));
            }
        }

        // ---- helpers ----

        private long Revision => _store.Current.CampaignRevision;

        private void Reopen()
        {
            _log.Add("reopen");
            var before = Comparable(_store.Current);
            Open();
            Assert.False(_store.RecoveredFromBackup, "recovered from the backup: " + _store.BackupRecoveryDetail);
            Assert.Equal(before, Comparable(_store.Current));
        }

        private static string Comparable(CampaignProfile profile)
        {
            var copy = profile.Clone();
            if (copy.ActiveRun != null)
                copy.ActiveRun.CheckpointMirrorPending = false;
            if (copy.ActiveSiege != null)
                copy.ActiveSiege.CheckpointMirrorPending = false;
            return JsonConvert.SerializeObject(copy, Formatting.Indented);
        }

        private void Open()
        {
            _store?.Dispose();
            _store = new JsonCampaignStore(_dir);
            _store.LoadOrCreate(_catalog);
            var perks = new OvenPerkService();
            var fuel = new GeneratorFuelService();
            var structure = new HideoutStructureService(_store, _catalog);
            var building = new HideoutBuildService(_store, _catalog);
            _services = new object[]
            {
                new TradeServiceCore(_store, _catalog), new ContractService(_store, _catalog), new DiplomacyService(_store, _catalog), new DiplomacyService(_store, _catalog),
                new HideoutActionService(_store, _catalog, fuel, perks), new HideoutActionService(_store, _catalog, fuel, perks),
                building, building, new HideoutDefenseService(_store, _catalog), new HideoutMessService(_store, _catalog), structure, new HideoutUndoService(_store, _catalog, structure, building),
                new HideoutUpgradeService(_store, _catalog), new MerchantRotationService(_store, _catalog, fuel), new QuestlineService(_store, _catalog), new RaidInsuranceService(_store, _catalog),
                new RoomBlueprintService(_store, _catalog, structure, building), new TeamService(_store, _catalog), new TeamService(_store, _catalog), new TeamService(_store, _catalog)
            };
        }

        private T Pick<T>(IReadOnlyList<T> list) => list[_random.Next(list.Count)];

        private T PickOrNull<T>(IEnumerable<T> items) where T : class
        {
            var list = items?.Where(i => i != null).ToList();
            return list == null || list.Count == 0 ? null : Pick(list);
        }

        private List<T> Some<T>(IEnumerable<T> items, int most)
        {
            return items.OrderBy(_ => _random.Next()).Take(_random.Next(most + 1)).ToList();
        }

        private static string FindContent()
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            {
                var content = Path.Combine(dir.FullName, "content");
                if (File.Exists(Path.Combine(content, "raids.json")))
                    return content;
            }
            throw new DirectoryNotFoundException("content");
        }
    }
}
