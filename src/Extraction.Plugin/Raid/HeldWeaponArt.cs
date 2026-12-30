using System;
using System.Collections.Generic;
using System.IO;
using DarkwoodExtraction.Plugin.Runtime;
using Newtonsoft.Json;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    /// <summary>Which picture of a weapon belongs where on each picture of a man (content/held_weapons.json).</summary>
    internal sealed class HeldWeaponArt
    {
        /// <summary>A blow with a weapon of its own, put together from the man's pictures.</summary>
        internal sealed class Swing
        {
            public float Fps = 16f;
            /// <summary>The step that hurts.</summary>
            public int Hit;
            /// <summary>The picture of the man, then a pose.</summary>
            public List<object[]> Steps = new List<object[]>();
        }

        private static HeldWeaponArt _loaded;
        private static bool _tried;

        /// <summary>Item to picture.</summary>
        public Dictionary<string, string> Pictures = new Dictionary<string, string>();
        /// <summary>Picture to the group that is held the same way.</summary>
        public Dictionary<string, string> Groups = new Dictionary<string, string>();
        /// <summary>The pixel of the picture that lies in his hand, from the lower left.</summary>
        public Dictionary<string, float[]> Pivots = new Dictionary<string, float[]>();
        /// <summary>By group: clips he plays with other pictures of his own sheet.</summary>
        public Dictionary<string, Dictionary<string, string[]>> Swap = new Dictionary<string, Dictionary<string, string[]>>();
        /// <summary>By group and picture of the man: x, y, degrees and "over" or "under" him.</summary>
        public Dictionary<string, Dictionary<string, object[]>> Poses = new Dictionary<string, Dictionary<string, object[]>>();
        /// <summary>By picture. The guns have none.</summary>
        public Dictionary<string, Swing> Swings = new Dictionary<string, Swing>();

        private readonly Dictionary<string, Texture2D> _textures = new Dictionary<string, Texture2D>();

        /// <summary>Null when the file is missing or broken: weapons stay invisible then.</summary>
        internal static HeldWeaponArt Load()
        {
            if (_tried)
                return _loaded;
            _tried = true;
            try
            {
                _loaded = JsonConvert.DeserializeObject<HeldWeaponArt>(File.ReadAllText(Path.Combine(PluginServices.PluginDirectory, "content", "held_weapons.json")));
            }
            catch (Exception ex)
            {
                PluginServices.Diagnostics?.LogWarning("Encounters: no pictures of weapons: " + ex.Message);
            }

            return _loaded;
        }

        internal string PictureOf(string typeId)
        {
            string picture;
            return typeId != null && Pictures.TryGetValue(typeId, out picture) ? picture : null;
        }

        /// <summary>The picture with these parts, as many of them as there is one for.</summary>
        internal string PictureOf(string typeId, List<Domain.Services.WeaponPart> parts)
        {
            string plain = PictureOf(typeId);
            if (plain == null || parts.Count == 0)
                return plain;
            // Where the poison is, there is an edge.
            List<string> ids = parts.ConvertAll(p => p.PartId == Darkwood.Inventory.WeaponPartArt.Poisoned ? Darkwood.Inventory.WeaponPartArt.Edge : p.PartId);
            ids.Sort(StringComparer.Ordinal);
            string all = plain + "__" + string.Join("+", ids.FindAll(id => Pivots.ContainsKey(plain + "__" + id)).ToArray());
            if (Pivots.ContainsKey(all))
                return all;
            string one = ids.Find(id => Pivots.ContainsKey(plain + "__" + id));
            return one != null ? plain + "__" + one : plain;
        }

        internal string GroupOf(string picture)
        {
            string group;
            int mark = picture != null ? picture.IndexOf("__", StringComparison.Ordinal) : -1;
            if (mark > 0)
                picture = picture.Substring(0, mark);
            return picture != null && Groups.TryGetValue(picture, out group) ? group : string.Empty;
        }

        internal Texture2D Texture(string picture)
        {
            Texture2D texture;
            if (_textures.TryGetValue(picture, out texture))
                return texture;
            string path = Path.Combine(PluginServices.PluginDirectory, "content", "art", "held_" + picture + ".png");
            // Hard pixels, like the native art.
            texture = new Texture2D(2, 2, TextureFormat.RGBA32, false)
            {
                name = "ExtractionHeld_" + picture, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave
            };
            if (!File.Exists(path) || !texture.LoadImage(File.ReadAllBytes(path)))
            {
                UnityEngine.Object.Destroy(texture);
                texture = null;
                PluginServices.Diagnostics?.LogWarning("Encounters: no picture at " + path);
            }

            return _textures[picture] = texture;
        }
    }

    /// <summary>
    /// The clips of a plain villager with something in his hands, and the same for when they are empty. Kept for the
    /// whole session: characters of an ended raid may still be playing them.
    /// </summary>
    internal sealed class WeaponLook
    {
        private static readonly Dictionary<tk2dSpriteAnimation, WeaponLook> ByLibrary = new Dictionary<tk2dSpriteAnimation, WeaponLook>();

        /// <summary>The melee weapon. Null for the look of all gunmen.</summary>
        internal string Melee;
        /// <summary>The player's animations this look is made of, if it is.</summary>
        internal string Men;
        /// <summary>The parts of the weapon that are on these pictures.</summary>
        internal string Shown = string.Empty;
        /// <summary>The model's own animations.</summary>
        internal string Native;
        internal tk2dSpriteAnimation Armed;
        internal tk2dSpriteAnimation Empty;
        /// <summary>The blows, whose poses go by step.</summary>
        internal readonly Dictionary<tk2dSpriteAnimationClip, List<object[]>> Steps = new Dictionary<tk2dSpriteAnimationClip, List<object[]>>();

        /// <summary>Null for a man in his native pictures.</summary>
        internal static WeaponLook Of(tk2dSpriteAnimator animator)
        {
            WeaponLook look;
            return animator != null && animator.Library != null && ByLibrary.TryGetValue(animator.Library, out look) ? look : null;
        }

        internal static WeaponLook Create(string melee, tk2dSpriteAnimationClip[] armed, tk2dSpriteAnimationClip[] empty)
        {
            GameObject holder = new GameObject("ExtractionWeaponLook_" + (melee ?? "gun"));
            UnityEngine.Object.DontDestroyOnLoad(holder);
            WeaponLook look = new WeaponLook { Melee = melee, Armed = holder.AddComponent<tk2dSpriteAnimation>(), Empty = holder.AddComponent<tk2dSpriteAnimation>() };
            look.Armed.clips = armed;
            look.Empty.clips = empty;
            ByLibrary[look.Armed] = look;
            ByLibrary[look.Empty] = look;
            return look;
        }

        /// <summary>The clips of the model with those of the player's pictures in place of what they cover. Null if there are none.</summary>
        internal static WeaponLook CreateMen(string typeId, string shown, string melee, tk2dSpriteAnimation source, tk2dSpriteAnimationClip[] clips, string group, string blow, string shot)
        {
            string men = MenArt.NameFor(typeId);
            tk2dSpriteDefinition villager = men != null ? Find(source, "PistolAim", MenArt.CapSprite) : null;
            if (villager == null)
                return null;
            tk2dSpriteCollectionData sheet = source.GetClipByName("PistolAim").frames[0].spriteCollection;
            tk2dSpriteAnimationClip[] armed = new tk2dSpriteAnimationClip[clips.Length];
            for (int i = 0; i < clips.Length; i++)
            {
                tk2dSpriteAnimationClip clip = clips[i];
                if (clip == null)
                    continue;
                bool shoots = shot != null && clip.name == shot;
                armed[i] = MenArt.ClipFor(men, shown, shoots ? "Shoot" : clip.name, clip, blow, villager) ?? Suited(clip, group, sheet);
                armed[i].name = clip.name;
            }

            WeaponLook look = Create(melee, armed, clips);
            look.Men = men;
            look.Shown = shown;
            look.Native = source.name;
            return look;
        }

        private static tk2dSpriteDefinition Find(tk2dSpriteAnimation source, string clipName, string sprite)
        {
            tk2dSpriteAnimationClip clip = source.GetClipByName(clipName);
            if (clip == null || clip.Empty)
                return null;
            tk2dSpriteDefinition[] all = clip.frames[0].spriteCollection.inst.spriteDefinitions;
            return Array.Find(all, one => one.name == sprite);
        }

        /// <summary>From his next clip on.</summary>
        internal static void Hold(tk2dSpriteAnimator animator, bool holds)
        {
            WeaponLook look = Of(animator);
            if (look != null)
                animator.Library = holds ? look.Armed : look.Empty;
        }

        /// <summary>The same clip with the pictures that suit this group, if there are any.</summary>
        internal static tk2dSpriteAnimationClip Suited(tk2dSpriteAnimationClip clip, string group, tk2dSpriteCollectionData sheet)
        {
            string[] names;
            Dictionary<string, string[]> swap;
            HeldWeaponArt art = HeldWeaponArt.Load();
            if (clip == null || clip.Empty || art == null || !art.Swap.TryGetValue(group, out swap) || !swap.TryGetValue(clip.name, out names) || names.Length != clip.frames.Length)
                return clip;
            tk2dSpriteAnimationClip copy = new tk2dSpriteAnimationClip(clip);
            for (int i = 0; i < names.Length; i++)
            {
                // Steps keep their sound and events.
                tk2dSpriteAnimationFrame frame = new tk2dSpriteAnimationFrame();
                frame.CopyFrom(clip.frames[i]);
                if (!SetPicture(frame, sheet, names[i]))
                    return clip;
                copy.frames[i] = frame;
            }

            return copy;
        }

        internal static bool SetPicture(tk2dSpriteAnimationFrame frame, tk2dSpriteCollectionData sheet, string name)
        {
            int picture = sheet.GetSpriteIdByName(name, -1);
            if (picture < 0)
                return false;
            frame.spriteCollection = sheet;
            frame.spriteId = picture;
            return true;
        }
    }
}
