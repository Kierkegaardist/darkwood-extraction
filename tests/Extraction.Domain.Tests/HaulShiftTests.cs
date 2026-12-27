using DarkwoodExtraction.Domain.Services;
using Xunit;

namespace Extraction.Domain.Tests
{
    public class HaulShiftTests
    {
        private static HaulStep Work(HaulShift shift, bool atStash, bool raided = false)
        {
            shift.Tick(false, atStash, true, raided, 1f);
            HaulStep step = HaulStep.None;
            for (int i = 0; i < 10; i++)
            {
                HaulStep next = shift.Tick(true, atStash, true, raided, 1f);
                if (next == HaulStep.PickedUp || next == HaulStep.DroppedOff)
                    step = next;
            }

            return step;
        }

        [Fact]
        public void CarriesEveryLoadOnceAndThenStops()
        {
            var shift = new HaulShift(2, 5f);
            Assert.True(shift.Loaded);
            Assert.Equal(HaulStep.DroppedOff, Work(shift, false));
            Assert.Equal(HaulStep.PickedUp, Work(shift, true));
            Assert.Equal(HaulStep.DroppedOff, Work(shift, false));
            Assert.Equal(HaulStep.None, Work(shift, true));
            Assert.False(shift.Loaded);
            Assert.Equal(0, shift.LoadsLeft);
        }

        [Fact]
        public void ARaidedStashEndsTheHaulsButNotTheLoadOnTheWay()
        {
            var shift = new HaulShift(4, 5f);
            Assert.Equal(HaulStep.DroppedOff, Work(shift, false, true));
            Assert.Equal(HaulStep.None, Work(shift, true, true));
        }

        [Fact]
        public void ALostLoadIsReplacedAtTheStash()
        {
            var shift = new HaulShift(3, 5f);
            shift.LoseLoad();
            Assert.Equal(HaulStep.None, Work(shift, false));
            Assert.Equal(HaulStep.PickedUp, Work(shift, true));
            Assert.Equal(1, shift.LoadsLeft);
        }

        [Fact]
        public void NothingHappensWhileTheCarrierIsElsewhereOrBusy()
        {
            var shift = new HaulShift(2, 5f);
            Assert.Equal(HaulStep.None, shift.Tick(true, false, false, false, 99f));
            Assert.Equal(HaulStep.Working, shift.Tick(true, false, true, false, 4f));
            Assert.Equal(HaulStep.DroppedOff, shift.Tick(true, false, true, false, 1f));
            Assert.Equal(HaulStep.None, shift.Tick(true, false, true, false, 99f));
        }
    }
}
