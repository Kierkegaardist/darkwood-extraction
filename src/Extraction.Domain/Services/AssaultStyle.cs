namespace DarkwoodExtraction.Domain.Services
{
    /// <summary>How the men of a faction attack, be it a base or the hideout.</summary>
    public sealed class AssaultStyle
    {
        private static readonly AssaultStyle Plain = new AssaultStyle();
        private static readonly AssaultStyle Couriers = new AssaultStyle { GunEvery = 2, ExtraGuns = true, Sides = 2, Text = "MORE GUNS", SiegeText = "MORE GUNS, 2 SIDES" };
        private static readonly AssaultStyle Salvagers = new AssaultStyle { Toughness = 1.25f, FewerMen = 2, Sides = 1, Text = "HEALTH +25%", SiegeText = "HEALTH +25%, 1 SIDE" };
        private static readonly AssaultStyle Pack = new AssaultStyle { GunEvery = 4, Dogs = 3, Sides = 1, Text = "DOGS", SiegeText = "1 SIDE, DOGS FROM ANOTHER" };
        private static readonly AssaultStyle Swampfolk = new AssaultStyle { Groups = 2, WaveTime = 0.75f, Text = "2 GATES", SiegeText = "WAVES 25% SOONER, ALL SIDES" };

        private AssaultStyle()
        {
        }

        /// <summary>One in so many men has a gun.</summary>
        public int GunEvery { get; private set; } = 3;
        /// <summary>In a siege, one man with a melee weapon less and a gunman more in each wave after the first.</summary>
        public bool ExtraGuns { get; private set; }
        /// <summary>In the attack on a base, for what each of them is worth more.</summary>
        public int FewerMen { get; private set; }
        /// <summary>On top of the men, in the attack on a base.</summary>
        public int Dogs { get; private set; }
        /// <summary>Each comes to another gate.</summary>
        public int Groups { get; private set; } = 1;
        public float Toughness { get; private set; } = 1f;
        /// <summary>Of the usual time until each wave of a siege.</summary>
        public float WaveTime { get; private set; } = 1f;
        /// <summary>From how many sides of the house each wave of a siege comes. 0 for all of them.</summary>
        public int Sides { get; private set; }
        /// <summary>For the display. Empty for attackers without a faction.</summary>
        public string Text { get; private set; } = string.Empty;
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
