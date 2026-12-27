using DarkwoodExtraction.Domain.Services;
using Xunit;

namespace Extraction.Domain.Tests
{
    public class ClothTintTests
    {
        // Colors taken from the game's own sheets.
        [Theory]
        [InlineData(false, 72, 50, 30, true)]    // brown coat
        [InlineData(false, 178, 144, 118, false)] // hand
        [InlineData(false, 74, 74, 72, false)]   // cap
        [InlineData(false, 120, 120, 124, false)] // gun
        [InlineData(true, 160, 154, 144, true)]  // pale shirt
        [InlineData(true, 176, 144, 130, false)] // bare arm
        [InlineData(true, 66, 50, 34, false)]    // hair and trousers
        public void OnlyClothTakesTheColor(bool bareArms, byte r, byte g, byte b, bool isCloth)
        {
            var pixels = new byte[3 * 3 * 4];
            for (int i = 0; i < 9; i++)
            {
                pixels[i * 4] = r;
                pixels[i * 4 + 1] = g;
                pixels[i * 4 + 2] = b;
                pixels[i * 4 + 3] = 200;
            }

            var cloth = ClothTint.FindCloth(pixels, 3, 3, bareArms);
            Assert.Equal(isCloth ? 255 : 0, cloth[4]);

            var painted = ClothTint.Paint(pixels, cloth, 0.5f, 1f, 0.5f, bareArms);
            Assert.Equal(200, painted[4 * 4 + 3]);
            Assert.Equal(isCloth, painted[4 * 4] < r);
            Assert.Equal(r, pixels[4 * 4]);
        }

        [Fact]
        public void EmptyPixelsStayUntouched()
        {
            Assert.Equal(new byte[] { 0 }, ClothTint.FindCloth(new byte[] { 72, 50, 30, 0 }, 1, 1, false));
        }
    }
}
