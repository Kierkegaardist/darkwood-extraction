using System.Collections.Generic;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Services;

namespace DarkwoodExtraction.Domain.Campaign
{
    /// <summary>One man in the woods. He keeps his name, model and traits whoever he belongs to.</summary>
    public sealed class Person
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        /// <summary>The game's prefab, which also decides what he fights with.</summary>
        public string Model { get; set; } = string.Empty;
        public List<string> Traits { get; set; } = new List<string>();
        /// <summary>Empty for an outsider, TeamPolicy.TeamId for a man of the player's.</summary>
        public string FactionId { get; set; } = string.Empty;
        /// <summary>Raids until he is back on his feet.</summary>
        public int WoundedFor { get; set; }
        /// <summary>Raids during which he attacks the player on sight, whatever his faction thinks.</summary>
        public int GrudgeFor { get; set; }
        /// <summary>The player has helped him. He never attacks first, whatever his faction thinks.</summary>
        public bool Grateful { get; set; }
        /// <summary>How close he is to becoming a friend; see PersonBondPolicy.</summary>
        public int Bond { get; set; }

        // The rest is for the player's own men.
        /// <summary>His gun, or null. In older campaigns also his only melee weapon: ask TeamPolicy.GunOf and MeleeOf.</summary>
        public SerializedItem Weapon { get; set; }
        /// <summary>On top of the gun.</summary>
        public SerializedItem Melee { get; set; }
        public int Rounds { get; set; }
        /// <summary>On top of the one he always has.</summary>
        public int Bandages { get; set; }
        /// <summary>Comes along on the next raid.</summary>
        public bool InSquad { get; set; }
        /// <summary>How he starts every raid and siege.</summary>
        public FireRule Fire { get; set; }
        public GunTargets GunTargets { get; set; } = FirePolicy.DefaultTargets;
        /// <summary>Badly hurt, or without a melee weapon and in reach of an attacker, he fires at anyone.</summary>
        public bool LastResort { get; set; } = true;
        public int JoinedNumber { get; set; }
        /// <summary>What he does at home. Empty for nothing.</summary>
        public string Duty { get; set; } = string.Empty;
        /// <summary>Where he stands in a siege, or null to choose himself.</summary>
        public HomeStation Station { get; set; }
        /// <summary>The bed the player gave him. Empty for any.</summary>
        public string BedId { get; set; } = string.Empty;
        /// <summary>At a meal he gets a seat before the others.</summary>
        public bool SeatFirst { get; set; }
        /// <summary>Raids he came home from.</summary>
        public int Raids { get; set; }
        public int Kills { get; set; }
        /// <summary>Experience from the training dummy.</summary>
        public int Training { get; set; }
        /// <summary>More health from a meal, in percent, until the end of the next raid or siege.</summary>
        public int FedHealth { get; set; }
        /// <summary>Where he is on his own or has gone missing. Empty at home.</summary>
        public string TripSector { get; set; } = string.Empty;
        /// <summary>Raids until he is due back.</summary>
        public int TripRaids { get; set; }
        /// <summary>Raids during which he can still be found.</summary>
        public int MissingFor { get; set; }
        /// <summary>What he is there for.</summary>
        public string TripTask { get; set; } = string.Empty;
        /// <summary>Taken along on top of his own gear. Whatever is not used up comes home with him.</summary>
        public List<SerializedItem> TripGear { get; set; } = new List<SerializedItem>();
        /// <summary>Trips he came home from, by task.</summary>
        public Dictionary<string, int> TripsDone { get; set; } = new Dictionary<string, int>();

        public bool Has(string trait)
        {
            return Traits != null && Traits.Contains(trait);
        }

        public Person Clone()
        {
            var copy = (Person)MemberwiseClone();
            copy.Traits = new List<string>(Traits ?? new List<string>());
            copy.Weapon = Weapon?.Clone();
            copy.Melee = Melee?.Clone();
            copy.Station = Station == null ? null : new HomeStation { X = Station.X, Z = Station.Z, Yaw = Station.Yaw };
            copy.TripGear = (TripGear ?? new List<SerializedItem>()).FindAll(item => item != null).ConvertAll(item => item.Clone());
            copy.TripsDone = new Dictionary<string, int>(TripsDone ?? new Dictionary<string, int>());
            return copy;
        }
    }

    /// <summary>A spot at home, and which way a man looks there: 0 is +Z, 90 is +X.</summary>
    public sealed class HomeStation
    {
        public float X { get; set; }
        public float Z { get; set; }
        public float Yaw { get; set; }
    }

    /// <summary>Everyone alive. The dead are removed for good.</summary>
    public sealed class PeopleState
    {
        public List<Person> People { get; set; } = new List<Person>();
        public int NextNumber { get; set; } = 1;
        /// <summary>The men fill up on ammo and bandages by themselves after every raid and siege.</summary>
        public bool AutoSupply { get; set; }
        /// <summary>Sectors where scouts have marked who is around, for the next raid there.</summary>
        public List<string> ScoutedSectors { get; set; } = new List<string>();
        /// <summary>Sectors where hunters have thinned out the mutants, for the next raid there.</summary>
        public List<string> HuntedSectors { get; set; } = new List<string>();

        public PeopleState Clone()
        {
            var copy = new PeopleState
            {
                NextNumber = NextNumber,
                AutoSupply = AutoSupply,
                ScoutedSectors = new List<string>(ScoutedSectors ?? new List<string>()),
                HuntedSectors = new List<string>(HuntedSectors ?? new List<string>())
            };
            foreach (var person in People ?? new List<Person>())
            {
                if (person != null)
                    copy.People.Add(person.Clone());
            }
            return copy;
        }
    }

    /// <summary>What one of the player's men did on a raid or in a siege, for the summary.</summary>
    public sealed class SquadReportLine
    {
        public const string Unharmed = "OK";
        public const string Hurt = "WOUNDED";
        public const string Killed = "KILLED";
        public const string StillMissing = "MISSING";
        public const string Joined = "JOINED";

        public string Name { get; set; } = string.Empty;
        public string Rank { get; set; } = string.Empty;
        public bool Promoted { get; set; }
        public string Status { get; set; } = Unharmed;
        public int Kills { get; set; }
        public int Shots { get; set; }
        public int Aid { get; set; }
        public bool WentDown { get; set; }
    }

    /// <summary>What a raid did to one man. Whoever has no entry came through unharmed.</summary>
    public sealed class PersonFate
    {
        public string PersonId { get; set; } = string.Empty;
        public bool Dead { get; set; }
        public bool Wounded { get; set; }
        public bool HitByPlayer { get; set; }
        public bool Helped { get; set; }
        /// <summary>The player has seen to his wounds.</summary>
        public bool Treated { get; set; }
        /// <summary>By how much closer he has come to the player.</summary>
        public int Bond { get; set; }
        /// <summary>He follows the player and joins if both get out.</summary>
        public bool Recruited { get; set; }
        public int RecruitPrice { get; set; }
        /// <summary>What a recruit brings along: the weapon he fought with. Empty for bare hands.</summary>
        public string OwnWeapon { get; set; } = string.Empty;
        /// <summary>What is fitted to it.</summary>
        public List<string> OwnWeaponParts { get; set; } = new List<string>();
        /// <summary>Sent along by his faction.</summary>
        public bool Escort { get; set; }
        /// <summary>He came through a battle over a base that the player's side has won.</summary>
        public bool FoughtBeside { get; set; }
        /// <summary>He was a prisoner, and the player has opened the door for him.</summary>
        public bool Freed { get; set; }
        /// <summary>He was missing, and the player has found him.</summary>
        public bool Rescued { get; set; }
        /// <summary>Rounds he has used up.</summary>
        public int Shots { get; set; }
        public int Kills { get; set; }
        /// <summary>Rounds he has found and loaded.</summary>
        public int FoundRounds { get; set; }
        public int BandagesUsed { get; set; }
        /// <summary>Of the rounds he has used up, those he gave to others.</summary>
        public int RoundsGiven { get; set; }
        /// <summary>How often he has bandaged someone else.</summary>
        public int Aid { get; set; }
        public bool WentDown { get; set; }
        /// <summary>What he has in his bag. It comes home with him.</summary>
        public List<SerializedItem> Carried { get; set; } = new List<SerializedItem>();

        public PersonFate Clone()
        {
            var copy = (PersonFate)MemberwiseClone();
            copy.OwnWeaponParts = new List<string>(OwnWeaponParts ?? new List<string>());
            copy.Carried = (Carried ?? new List<SerializedItem>()).FindAll(item => item != null).ConvertAll(item => item.Clone());
            return copy;
        }
    }
}
