using System.Collections.Generic;

namespace DarkwoodExtraction.Domain.Campaign
{
    /// <summary>Who holds one area of a sector. Kept from raid to raid.</summary>
    public sealed class WarArea
    {
        public string SectorId { get; set; } = string.Empty;
        public string LandmarkId { get; set; } = string.Empty;
        /// <summary>A faction, WarPolicy.Mutants, or empty for nobody.</summary>
        public string Holder { get; set; } = string.Empty;
        /// <summary>How firmly, 0 to 100.</summary>
        public int Hold { get; set; }
        /// <summary>Who tried to take it last, until it is firmly held again.</summary>
        public string Rival { get; set; } = string.Empty;
        /// <summary>Change of Hold in the last raid.</summary>
        public int Delta { get; set; }
        /// <summary>It changed hands in the last raid.</summary>
        public bool Taken { get; set; }
        /// <summary>From whom, or empty.</summary>
        public string TakenFrom { get; set; } = string.Empty;
        /// <summary>It was attacked hard in the last raid, or taken.</summary>
        public bool Fought { get; set; }
        /// <summary>For how many raids in a row the same holder has been fought over it.</summary>
        public int ContestedFor { get; set; }
        /// <summary>Whose outpost the player burned there in the last raid, or empty.</summary>
        public string Burned { get; set; } = string.Empty;
        /// <summary>Who died there since. They lie there during the next raid.</summary>
        public List<FallenMan> Fallen { get; set; } = new List<FallenMan>();

        public WarArea Clone()
        {
            var copy = (WarArea)MemberwiseClone();
            copy.Fallen = (Fallen ?? new List<FallenMan>()).FindAll(f => f != null).ConvertAll(f => f.Clone());
            return copy;
        }
    }

    public sealed class FallenMan
    {
        public string Name { get; set; } = string.Empty;
        public string Model { get; set; } = string.Empty;
        public string FactionId { get; set; } = string.Empty;

        public FallenMan Clone() => (FallenMan)MemberwiseClone();
    }

    public sealed class WarState
    {
        public List<WarArea> Areas { get; set; } = new List<WarArea>();
        public List<WarTreaty> Treaties { get; set; } = new List<WarTreaty>();
        /// <summary>What factions ask of the player over the radio.</summary>
        public List<RadioCall> Calls { get; set; } = new List<RadioCall>();
        /// <summary>Attacks that factions make after the next raid because the player asked.</summary>
        public List<WarOrder> Orders { get; set; } = new List<WarOrder>();
        /// <summary>What was sent since the last raid, as "kind:faction". Each only once.</summary>
        public List<string> Sent { get; set; } = new List<string>();
        /// <summary>The faction the player belongs to, or empty.</summary>
        public string JoinedFactionId { get; set; } = string.Empty;
        /// <summary>What the player has done for that faction. Decides the rank.</summary>
        public int Service { get; set; }
        public int NextCallNumber { get; set; } = 1;
        /// <summary>Only bases that have not recovered from a raid.</summary>
        public List<WarBase> Bases { get; set; } = new List<WarBase>();
        /// <summary>By faction, the id of its chief. Empty while there is none.</summary>
        public Dictionary<string, string> Chiefs { get; set; } = new Dictionary<string, string>();

        /// <summary>The faction that is out to win a sector, or null.</summary>
        public WarOffensive Offensive { get; set; }

        public WarState Clone()
        {
            var copy = (WarState)MemberwiseClone();
            copy.Areas = (Areas ?? new List<WarArea>()).FindAll(a => a != null).ConvertAll(a => a.Clone());
            copy.Treaties = (Treaties ?? new List<WarTreaty>()).FindAll(t => t != null).ConvertAll(t => t.Clone());
            copy.Calls = (Calls ?? new List<RadioCall>()).FindAll(c => c != null).ConvertAll(c => c.Clone());
            copy.Orders = (Orders ?? new List<WarOrder>()).FindAll(o => o != null).ConvertAll(o => o.Clone());
            copy.Bases = (Bases ?? new List<WarBase>()).FindAll(b => b != null).ConvertAll(b => b.Clone());
            copy.Chiefs = new Dictionary<string, string>(Chiefs ?? new Dictionary<string, string>());
            copy.Sent = new List<string>(Sent ?? new List<string>());
            copy.Offensive = Offensive?.Clone();
            copy.JoinedFactionId = JoinedFactionId ?? string.Empty;
            return copy;
        }
    }

    /// <summary>For some raids a faction puts everything into one sector. Kept after its end, so that the next one comes from another.</summary>
    public sealed class WarOffensive
    {
        public string FactionId { get; set; } = string.Empty;
        public string SectorId { get; set; } = string.Empty;
        /// <summary>0 when it is over.</summary>
        public int RaidsLeft { get; set; }
        /// <summary>Areas taken so far.</summary>
        public int Taken { get; set; }

        public WarOffensive Clone() => (WarOffensive)MemberwiseClone();
    }

    /// <summary>For how many more raids a base suffers from what was done to it.</summary>
    public sealed class WarBase
    {
        public string FactionId { get; set; } = string.Empty;
        public int HitFor { get; set; }
        /// <summary>What the damage looks like, the same on every visit.</summary>
        public int HitSeed { get; set; }
        public int ChiefGoneFor { get; set; }
        public int ArmoryEmptyFor { get; set; }
        /// <summary>Its own attack was beaten off.</summary>
        public int BeatenFor { get; set; }

        public WarBase Clone() => (WarBase)MemberwiseClone();
    }

    /// <summary>Two sides that leave each other alone for some raids. The player's side is DiplomacyPolicy.Player.</summary>
    public sealed class WarTreaty
    {
        public string A { get; set; } = string.Empty;
        public string B { get; set; } = string.Empty;
        public int RaidsLeft { get; set; }

        public WarTreaty Clone() => (WarTreaty)MemberwiseClone();
    }

    public enum RadioCallKind
    {
        /// <summary>Kill Amount of Enemy in an area.</summary>
        Kill = 0,
        /// <summary>Hand over Amount of TypeId.</summary>
        Supply = 1,
        /// <summary>A hostile faction offers a truce.</summary>
        Truce = 2,
        /// <summary>Kill the chief of Enemy at its base.</summary>
        Chief = 3,
        /// <summary>Be at the base of the caller when Enemy attacks it.</summary>
        Defend = 4,
        /// <summary>Bring a man of the caller out of the base of Enemy. He is held there while the call lasts, and dies with it.</summary>
        Rescue = 5,
        /// <summary>Take the base of Enemy together with men of the caller.</summary>
        Storm = 6,
        /// <summary>Burn the outpost of Enemy in an area.</summary>
        Burn = 7
    }

    public sealed class RadioCall
    {
        public string Id { get; set; } = string.Empty;
        public RadioCallKind Kind { get; set; }
        public string FactionId { get; set; } = string.Empty;
        public string SectorId { get; set; } = string.Empty;
        public string LandmarkId { get; set; } = string.Empty;
        public string Enemy { get; set; } = string.Empty;
        public string TypeId { get; set; } = string.Empty;
        /// <summary>The prisoner.</summary>
        public string PersonId { get; set; } = string.Empty;
        public string PersonName { get; set; } = string.Empty;
        public int Amount { get; set; }
        public int Done { get; set; }
        public int Credits { get; set; }
        public int Standing { get; set; }
        /// <summary>Gone after so many raids, accepted or not.</summary>
        public int RaidsLeft { get; set; }
        public bool Accepted { get; set; }
        /// <summary>Not listed any more, but what it was about still happens.</summary>
        public bool Declined { get; set; }

        public RadioCall Clone() => (RadioCall)MemberwiseClone();
    }

    public sealed class WarOrder
    {
        public string FactionId { get; set; } = string.Empty;
        public string SectorId { get; set; } = string.Empty;
        public string LandmarkId { get; set; } = string.Empty;

        public WarOrder Clone() => (WarOrder)MemberwiseClone();
    }
}
