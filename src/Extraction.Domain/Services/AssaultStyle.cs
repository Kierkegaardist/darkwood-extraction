namespace DarkwoodExtraction.Domain.Services
{
    /// <summary>How the men of a faction attack a base. For the hideout they have the plans of <see cref="SiegePlanner"/>.</summary>
    public sealed class AssaultStyle
    {
        private static readonly AssaultStyle Plain = new AssaultStyle();
        private static readonly AssaultStyle Couriers = new AssaultStyle { GunEvery = 2, Text = "MORE GUNS", SiegeText = "COVERING FIRE, ALL ARMED" };
        private static readonly AssaultStyle Salvagers = new AssaultStyle { Toughness = 1.25f, FewerMen = 2, Text = "HEALTH +25%", SiegeText = "POWER CUTS, WRECKERS" };
        private static readonly AssaultStyle Pack = new AssaultStyle { GunEvery = 4, Dogs = 3, Text = "DOGS", SiegeText = "DOG PACKS, RUSHES" };
        private static readonly AssaultStyle Swampfolk = new AssaultStyle { Groups = 2, Text = "2 GATES", SiegeText = "SILENT, SWAMP MUTANTS" };

        private AssaultStyle()
        {
        }

        /// <summary>One in so many men has a gun.</summary>
        public int GunEvery { get; private set; } = 3;
        /// <summary>In the attack on a base, for what each of them is worth more.</summary>
        public int FewerMen { get; private set; }
        /// <summary>On top of the men, in the attack on a base.</summary>
        public int Dogs { get; private set; }
        /// <summary>Each comes to another gate.</summary>
        public int Groups { get; private set; } = 1;
        public float Toughness { get; private set; } = 1f;
        /// <summary>For the display. Empty for attackers without a faction.</summary>
        public string Text { get; private set; } = string.Empty;
        /// <summary>What they may do in a siege; which of it is up to <see cref="SiegePlanner"/>.</summary>
        private string SiegeText { get; set; }
        public string InSiege => SiegeText ?? Text;

        public static AssaultStyle Of(string factionId)
        {
            switch ((factionId ?? string.Empty).ToLowerInvariant())
            {
                case "trader": return Couriers;
                case "piotrek": return Salvagers;
                case "wolfman": return Pack;
                case "the_three": return Swampfolk;
                default: return Plain;
            }
        }
    }
}
