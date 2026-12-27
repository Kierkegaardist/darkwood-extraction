using System;
using System.IO;
using System.Linq;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Persistence;
using Xunit;

namespace DarkwoodExtraction.Persistence.Tests
{
    public sealed class SavedRoomStoreTests : IDisposable
    {
        private readonly string _folder = Path.Combine(Path.GetTempPath(), "dwx-rooms-" + Guid.NewGuid().ToString("N"));

        private string File_
        {
            get { return Path.Combine(_folder, "rooms.json"); }
        }

        public void Dispose()
        {
            if (Directory.Exists(_folder))
                Directory.Delete(_folder, true);
        }

        private static RoomBlueprint Room(int width)
        {
            var room = new RoomBlueprint { DisplayName = "ROOM " + width, Width = width, Depth = 4 }.Turned(0);
            room.Pieces = new[] { new BlueprintPiece { TypeId = "decor_chair", X = 3f, Yaw = 90f } }.ToList();
            return room;
        }

        [Fact]
        public void RoomsComeBackWithTheLastOneFirst()
        {
            var store = new SavedRoomStore(File_);
            Assert.Empty(store.Rooms);
            store.Add(Room(4));
            store.Add(Room(5));
            store.Add(Room(4));
            Assert.Equal(string.Empty, store.LastError);
            var again = new SavedRoomStore(File_);
            Assert.Equal(new[] { 4, 5 }, again.Rooms.Select(r => r.Width));
            Assert.Equal(16, new Domain.Campaign.HideoutPlanGrid(again.Rooms[0].ToPlan()).FloorCount);
            Assert.Equal(90f, again.Rooms[0].Pieces.Single().Yaw);
            again.Remove(again.Rooms[0]);
            Assert.Equal(5, new SavedRoomStore(File_).Rooms.Single().Width);
        }

        [Fact]
        public void ThereIsAnUpperLimitAndBrokenFilesAreSkipped()
        {
            var store = new SavedRoomStore(File_);
            for (var i = 0; i < SavedRoomStore.MaxRooms + 3; i++)
                store.Add(Room(3 + i));
            Assert.Equal(SavedRoomStore.MaxRooms, store.Rooms.Count);
            Assert.Equal(5 + SavedRoomStore.MaxRooms, store.Rooms[0].Width);
            File.WriteAllText(File_, "[ { \"Width\": -3 }, null, ");
            var broken = new SavedRoomStore(File_);
            Assert.Empty(broken.Rooms);
            Assert.NotEqual(string.Empty, broken.LastError);
            File.WriteAllText(File_, "[ { \"Width\": -3 }, null, { \"Width\": 4, \"Depth\": 4 } ]");
            Assert.Single(new SavedRoomStore(File_).Rooms);
        }
    }
}
