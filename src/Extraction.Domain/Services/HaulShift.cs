namespace DarkwoodExtraction.Domain.Services
{
    public enum HaulStep
    {
        None,
        Working,
        PickedUp,
        DroppedOff
    }

    /// <summary>
    /// One crew's day: pick up a load at the stash, drop it off at the exit, go back for the next one.
    /// The first load is already packed when the day begins.
    /// </summary>
    public sealed class HaulShift
    {
        private readonly float _workSeconds;
        private float _workedFor;
        private bool _doneHere;

        public HaulShift(int loads, float workSeconds)
        {
            Loaded = loads > 0;
            LoadsLeft = loads > 0 ? loads - 1 : 0;
            _workSeconds = workSeconds;
        }

        public bool Loaded { get; private set; }

        /// <summary>Still at the stash, not counting the one on the way.</summary>
        public int LoadsLeft { get; private set; }

        /// <param name="resting">The crew stands at one of its two stops.</param>
        /// <param name="carrierInPlace">The man with the barrow is really there.</param>
        /// <param name="stashRaided">The player has been at the stash: nothing left to pick up.</param>
        public HaulStep Tick(bool resting, bool atStash, bool carrierInPlace, bool stashRaided, float deltaTime)
        {
            if (!resting)
            {
                _workedFor = 0f;
                _doneHere = false;
                return HaulStep.None;
            }

            if (stashRaided)
                LoadsLeft = 0;
            if (_doneHere || !carrierInPlace || (atStash ? Loaded || LoadsLeft == 0 : !Loaded))
                return HaulStep.None;
            _workedFor += deltaTime;
            if (_workedFor < _workSeconds)
                return HaulStep.Working;

            _doneHere = true;
            Loaded = atStash;
            if (!atStash)
                return HaulStep.DroppedOff;
            LoadsLeft--;
            return HaulStep.PickedUp;
        }

        /// <summary>He died, and the load lies where he fell.</summary>
        public void LoseLoad()
        {
            Loaded = false;
        }
    }
}
