using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using DarkwoodExtraction.Domain.Services;
using Newtonsoft.Json;

namespace DarkwoodExtraction.Persistence
{
    /// <summary>The rooms that the player copied, the last one first. They are the same for all campaigns.</summary>
    public sealed class SavedRoomStore
    {
        public const int MaxRooms = 12;

        private static readonly JsonSerializerSettings Json = new JsonSerializerSettings
        {
            NullValueHandling = NullValueHandling.Ignore,
            ObjectCreationHandling = ObjectCreationHandling.Replace
        };

        private readonly string _path;
        private readonly List<RoomBlueprint> _rooms = new List<RoomBlueprint>();

        public SavedRoomStore(string path)
        {
            _path = path ?? throw new ArgumentNullException(nameof(path));
            try
            {
                if (File.Exists(_path))
                    _rooms.AddRange((JsonConvert.DeserializeObject<List<RoomBlueprint>>(File.ReadAllText(_path), Json) ?? new List<RoomBlueprint>())
                        .Where(r => r != null && r.FindError().Length == 0).Take(MaxRooms));
            }
            catch (Exception ex) when (ex is JsonException || ex is IOException || ex is UnauthorizedAccessException)
            {
                LastError = ex.Message;
            }
        }

        public string LastError { get; private set; } = string.Empty;

        public IReadOnlyList<RoomBlueprint> Rooms
        {
            get { return _rooms; }
        }

        /// <summary>A room that is there already only moves to the front.</summary>
        public RoomBlueprint Add(RoomBlueprint room)
        {
            var text = JsonConvert.SerializeObject(room, Json);
            _rooms.RemoveAll(r => JsonConvert.SerializeObject(r, Json) == text);
            _rooms.Insert(0, room);
            if (_rooms.Count > MaxRooms)
                _rooms.RemoveRange(MaxRooms, _rooms.Count - MaxRooms);
            Save();
            return room;
        }

        public void Remove(RoomBlueprint room)
        {
            if (_rooms.Remove(room))
                Save();
        }

        private void Save()
        {
            LastError = string.Empty;
            var temp = _path + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path)));
                File.WriteAllText(temp, JsonConvert.SerializeObject(_rooms, Json), new UTF8Encoding(false));
                if (File.Exists(_path))
                    File.Replace(temp, _path, null);
                else
                    File.Move(temp, _path);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                // They stay for this session.
                LastError = ex.Message;
            }
        }
    }
}
