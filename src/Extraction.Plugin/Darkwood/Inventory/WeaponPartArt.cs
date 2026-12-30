using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Raid;
using DarkwoodExtraction.Plugin.Runtime;
using Newtonsoft.Json;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Darkwood.Inventory
{
    /// <summary>
    /// Fitted parts on the player's pictures and on icons. content/art/weapon_parts.png holds only what differs from
    /// the pictures of the installed game, content/weapon_part_art.json where it goes. They are put together here.
    /// </summary>
    internal static class WeaponPartArt
    {
        internal sealed class LibraryArt
        {
            /// <summary>How far the end of the barrel moves, across and forward.</summary>
            public float[] MuzzleShift;
            /// <summary>By picture: left, bottom, width and height around the player's middle, then the patch: column, row, width and
            /// height on the sheet, left and bottom in the picture.</summary>
            public Dictionary<string, int[]> Sprites = new Dictionary<string, int[]>();
        }

        internal sealed class Data
        {
            public Dictionary<string, LibraryArt> Libraries = new Dictionary<string, LibraryArt>();
            /// <summary>By item, or item and look: column, row, width, height. Whole pictures.</summary>
            /// <summary>Column, row, width and height, and for a weapon how far its own icon has moved in this one and where its muzzle is.</summary>
            public Dictionary<string, int[]> Icons = new Dictionary<string, int[]>();
            /// <summary>Where each of <see cref="WeaponPartPolicy.Slots"/> is on the weapon's own icon. Only the last three for melee weapons.</summary>
            public Dictionary<string, int[]> Ends = new Dictionary<string, int[]>();
            /// <summary>By library and picture: the end of the weapon, across and forward from the player's middle.</summary>
            public Dictionary<string, Dictionary<string, float[]>> Tips = new Dictionary<string, Dictionary<string, float[]>>();
        }

        /// <summary>In the hand they look the same.</summary>
        internal const string Poisoned = "poisoned_edge", Edge = "ground_edge";

        /// <summary>The player is drawn at twice the size of his pictures.</summary>
        internal const float Magnified = 2f;

        /// <summary>The longest side of an icon that fits its place in the backpack.</summary>
        private const float IconPixels = 31f;

        private static Data _data;
        private static bool _tried;
        private static Color32[] _sheet;
        private static int _width, _height;
        private static readonly Dictionary<string, tk2dSpriteAnimation> Libraries = new Dictionary<string, tk2dSpriteAnimation>();
        private static tk2dSpriteCollectionData _icons;
        private static tk2dSpriteCollectionData _nativeIcons;

        private static Data Load()
        {
            if (_tried)
                return _data;
            _tried = true;
            Texture2D file = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            try
            {
                string content = Path.Combine(PluginServices.PluginDirectory, "content");
                Data data = JsonConvert.DeserializeObject<Data>(File.ReadAllText(Path.Combine(content, "weapon_part_art.json")));
                if (!file.LoadImage(File.ReadAllBytes(Path.Combine(content, "art", "weapon_parts.png"))))
                    throw new InvalidDataException("no picture");
                _sheet = file.GetPixels32();
                _width = file.width;
                _height = file.height;
                _data = data;
            }
            catch (Exception ex)
            {
                PluginServices.Diagnostics?.LogWarning("[Weapons] No pictures of parts: " + ex.Message);
            }
            finally
            {
                UnityEngine.Object.Destroy(file);
            }

            return _data;
        }

        private static LibraryArt Find(string library, string look)
        {
            LibraryArt art;
            return library != null && Load() != null && _data.Libraries.TryGetValue(library + WeaponBuilds.LookMark + look, out art) ? art : null;
        }

        /// <summary>The parts of a look that have a picture on this weapon, or in these hands. The rest is not seen.</summary>
        internal static string Shown(IEnumerable<string> keys, string native, string look)
        {
            string start = native + WeaponBuilds.LookMark;
            HashSet<string> drawn = new HashSet<string>(keys.Where(k => k.StartsWith(start, StringComparison.Ordinal))
                .SelectMany(k => k.Substring(start.Length).Split(WeaponBuilds.LookMark)), StringComparer.Ordinal);
            return string.Join(WeaponBuilds.LookMark.ToString(), look.Split(WeaponBuilds.LookMark).Where(drawn.Contains).ToArray());
        }

        internal static string ShownInHand(string library, string look)
        {
            return library == null || Load() == null ? string.Empty : Shown(_data.Libraries.Keys, library, look.Replace(Poisoned, Edge));
        }

        /// <summary>What differs on this picture: see <see cref="LibraryArt.Sprites"/>. Null when nothing does.</summary>
        internal static int[] PatchOf(string library, string look, string sprite)
        {
            int[] patch;
            LibraryArt art = Find(library, look);
            return art != null && art.Sprites.TryGetValue(sprite, out patch) ? patch : null;
        }

        /// <summary>A pixel of the patch, from its lower left. Clear where nothing changes, magenta where the weapon ends sooner.</summary>
        internal static Color32 PatchPixel(int[] patch, int across, int up)
        {
            return _sheet[(_height - patch[5] - patch[7] + up) * _width + patch[4] + across];
        }

        internal static bool IsGap(Color32 pixel)
        {
            return pixel.r == 255 && pixel.g == 0 && pixel.b == 255;
        }

        internal static bool Has(string library, string look)
        {
            return Find(library, look) != null;
        }

        internal static float[] MuzzleShiftOf(string library, string look)
        {
            LibraryArt art = Find(library, look);
            return art != null ? art.MuzzleShift : null;
        }

        /// <summary>The player's animations with the part on the weapon. Null leaves him the plain ones.</summary>
        internal static tk2dSpriteAnimation LibraryFor(tk2dSpriteAnimation native, string look)
        {
            LibraryArt art = Find(native.name, look);
            string key = native.name + WeaponBuilds.LookMark + look;
            tk2dSpriteAnimation made;
            if (art == null)
                return null;
            if (Libraries.TryGetValue(key, out made))
                return made;
            try
            {
                made = Build(native, key, art);
            }
            catch (Exception ex)
            {
                made = null;
                PluginServices.Diagnostics?.LogWarning("[Weapons] " + key + " keeps the plain picture: " + ex.Message);
            }

            return Libraries[key] = made;
        }

        /// <summary>Where the end of the weapon is in every step of the player's animations. Null when that is not known.</summary>
        internal static EmitterPositions TipsOf(string library, bool isLong)
        {
            Dictionary<string, float[]> tips;
            tk2dSpriteAnimation native = Load() != null ? Resources.Load<tk2dSpriteAnimation>(library) : null;
            if (native == null || !(isLong && _data.Tips.TryGetValue(library + WeaponBuilds.LookMark + "long_handle", out tips)) && !_data.Tips.TryGetValue(library, out tips))
                return null;
            EmitterPositions all = new EmitterPositions { types = new List<EmitterPositions.Type>() };
            foreach (tk2dSpriteAnimationClip clip in native.clips)
            {
                if (clip == null || clip.Empty || all.typesDict.ContainsKey(clip.name))
                    continue;
                EmitterPositions.Type steps = new EmitterPositions.Type { type = clip.name };
                Vector2 last = new Vector2(0f, 20f);
                foreach (tk2dSpriteAnimationFrame frame in clip.frames)
                {
                    float[] tip;
                    if (frame.spriteCollection != null && tips.TryGetValue(frame.spriteCollection.inst.spriteDefinitions[frame.spriteId].name, out tip))
                        last = new Vector2(tip[0], tip[1]) * Magnified;
                    steps.positions.Add(last);
                }

                all.types.Add(steps);
                all.typesDict[clip.name] = steps;
            }

            return all;
        }

        private static tk2dSpriteAnimation Build(tk2dSpriteAnimation native, string key, LibraryArt art)
        {
            Dictionary<string, tk2dSpriteDefinition> plain = MenArt.PicturesOf(native.name);
            List<string> names = art.Sprites.Keys.Where(plain.ContainsKey).ToList();
            if (names.Count == 0)
                throw new InvalidDataException("none of its pictures are in this version of the game");
            int width = 512, x = 1, y = 1, row = 0;
            List<Rect> regions = new List<Rect>();
            List<Vector2> anchors = new List<Vector2>();
            foreach (string name in names)
            {
                int[] s = art.Sprites[name];
                if (x + s[2] + 1 > width)
                {
                    x = 1;
                    y += row + 1;
                    row = 0;
                }

                regions.Add(new Rect(x, y, s[2], s[3]));
                anchors.Add(new Vector2(-s[0], s[1] + s[3]));
                x += s[2] + 1;
                row = Math.Max(row, s[3]);
            }

            int height = Mathf.NextPowerOfTwo(y + row + 1);
            Color32[] pixels = new Color32[width * height];
            for (int i = 0; i < names.Count; i++)
            {
                int[] s = art.Sprites[names[i]];
                for (int v = 0; v < s[3]; v++)
                {
                    for (int u = 0; u < s[2]; u++)
                    {
                        // Rows count from the top in the regions and from the bottom in the pixels.
                        int across = u - s[8], up = v - s[9];
                        Color32 part = across < 0 || up < 0 || across >= s[6] || up >= s[7] ? default(Color32) : PatchPixel(s, across, up);
                        pixels[(height - (int)regions[i].y - s[3] + v) * width + (int)regions[i].x + u] =
                            part.a == 0 ? MenArt.PixelAt(plain[names[i]], s[0] + u + 0.5f, s[1] + v + 0.5f)
                            : IsGap(part) ? new Color32(0, 0, 0, 0) : part;
                    }
                }
            }

            MenArt.Forget();
            tk2dSpriteDefinition first = plain[names[0]];
            tk2dSpriteCollectionData collection = Collection("ExtractionParts_" + key, pixels, width, height, names, regions, anchors, 2f,
                first.materialInst != null ? first.materialInst : first.material);
            GameObject holder = new GameObject(key);
            UnityEngine.Object.DontDestroyOnLoad(holder);
            tk2dSpriteAnimation made = holder.AddComponent<tk2dSpriteAnimation>();
            made.clips = native.clips.Select(clip => WithParts(clip, collection, names)).ToArray();
            return made;
        }

        private static tk2dSpriteAnimationClip WithParts(tk2dSpriteAnimationClip clip, tk2dSpriteCollectionData parts, List<string> names)
        {
            if (clip == null || clip.Empty)
                return clip;
            tk2dSpriteAnimationClip copy = new tk2dSpriteAnimationClip(clip);
            for (int i = 0; i < copy.frames.Length; i++)
            {
                tk2dSpriteAnimationFrame old = clip.frames[i];
                tk2dSpriteDefinition[] all = old.spriteCollection != null ? old.spriteCollection.inst.spriteDefinitions : null;
                int at = all != null && old.spriteId >= 0 && old.spriteId < all.Length ? names.IndexOf(all[old.spriteId].name) : -1;
                if (at < 0)
                    continue;
                // Steps keep their sound and events.
                tk2dSpriteAnimationFrame frame = new tk2dSpriteAnimationFrame();
                frame.CopyFrom(old);
                frame.spriteCollection = parts;
                frame.spriteId = at;
                copy.frames[i] = frame;
            }

            return copy;
        }

        private static tk2dSpriteCollectionData Collection(string name, Color32[] pixels, int width, int height, List<string> names,
            List<Rect> regions, List<Vector2> anchors, float size, Material like)
        {
            Texture2D sheet = new Texture2D(width, height, TextureFormat.RGBA32, false)
            {
                name = name, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave
            };
            sheet.SetPixels32(pixels);
            sheet.Apply(false, true);
            tk2dSpriteCollectionData collection = tk2dSpriteCollectionData.CreateFromTexture(sheet, tk2dSpriteCollectionSize.Explicit(1f, size),
                names.ToArray(), regions.ToArray(), anchors.ToArray());
            collection.name = name;
            UnityEngine.Object.DontDestroyOnLoad(collection.gameObject);
            Material material = new Material(like) { name = name, mainTexture = sheet, hideFlags = HideFlags.HideAndDontSave };
            UnityEngine.Object.Destroy(collection.material);
            collection.material = material;
            collection.materials = new[] { material };
            collection.textures = new Texture[] { sheet };
            foreach (tk2dSpriteDefinition definition in collection.spriteDefinitions)
                definition.material = material;
            return collection;
        }

        // ---- icons ------------------------------------------------------------------------

        private static string IconKey(InvItemClass item)
        {
            if (InvItemClass.isNull(item) || item.isRecipe || Load() == null)
                return null;
            WeaponBuilds.Build build = WeaponBuilds.Of(item);
            return IconKey(item.type, build != null ? build.Look : string.Empty);
        }

        private static string IconKey(string typeId, string look)
        {
            string shown = look.Length > 0 ? Shown(_data.Icons.Keys, typeId, look) : look, key = shown.Length > 0 ? typeId + WeaponBuilds.LookMark + shown : typeId;
            return _data.Icons.ContainsKey(key) ? key : null;
        }

        private static readonly Dictionary<string, Sprite> Drawn = new Dictionary<string, Sprite>(StringComparer.Ordinal);
        private static Texture2D _page;

        /// <summary>Where each slot is on the icon of a weapon with these parts, in its pixels from the upper left.</summary>
        internal static Vector2[] EndsOf(string typeId, IEnumerable<string> partIds)
        {
            int[] own, icon = null;
            if (Load() == null || !_data.Ends.TryGetValue(typeId, out own))
                return null;
            string key = IconKey(typeId, string.Join(WeaponBuilds.LookMark.ToString(), partIds.OrderBy(p => p, StringComparer.Ordinal).ToArray()));
            if (key != null)
                icon = _data.Icons[key];
            Vector2[] ends = new Vector2[WeaponPartPolicy.Slots.Length];
            bool isGun = own.Length > 2 * WeaponPartPolicy.MeleeSlots.Length;
            int first = isGun ? 0 : ends.Length - WeaponPartPolicy.MeleeSlots.Length;
            for (int i = 0; i < own.Length / 2; i++)
                ends[first + i] = new Vector2(own[2 * i] + (icon != null ? icon[4] : 0), own[2 * i + 1] + (icon != null ? icon[5] : 0));
            if (icon == null)
                return ends;
            if (!isGun)
            {
                // A longer or shorter handle moves the grip.
                Vector2 grip = new Vector2(icon[6], icon[7]);
                ends[ends.Length - 1] += grip;
                ends[ends.Length - 2] += grip * 0.5f;
                return ends;
            }
            const int muzzle = 3, barrel = 4;
            ends[muzzle] = new Vector2(icon[6], icon[7]);
            // On a barrel that was cut.
            if (ends[barrel].x > ends[muzzle].x - 4f)
                ends[barrel] = ends[muzzle] + new Vector2(-5f, 2f);
            return ends;
        }

        /// <summary>The icon for a paper page, or null when the game's own will do.</summary>
        internal static Sprite SpriteOf(string typeId, IEnumerable<string> partIds)
        {
            if (string.IsNullOrEmpty(typeId) || Load() == null)
                return null;
            string key = IconKey(typeId, string.Join(WeaponBuilds.LookMark.ToString(), partIds.OrderBy(p => p, StringComparer.Ordinal).ToArray()));
            Sprite sprite;
            if (key == null || Drawn.TryGetValue(key, out sprite) && sprite != null)
                return key != null ? Drawn[key] : null;
            if (_page == null)
            {
                _page = new Texture2D(_width, _height, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
                _page.SetPixels32(_sheet);
                _page.Apply(false, true);
            }

            int[] at = _data.Icons[key];
            sprite = Sprite.Create(_page, new Rect(at[0], _height - at[1] - at[3], at[2], at[3]), new Vector2(0.5f, 0.5f), 1f, 0, SpriteMeshType.FullRect);
            sprite.hideFlags = HideFlags.HideAndDontSave;
            return Drawn[key] = sprite;
        }

        /// <summary>The game looks icons up by name on the sheet the icon is on, so that must be its own again first.</summary>
        internal static void NativeIcon(UIInvItem icon)
        {
            if (icon != null && icon.sprite != null && _icons != null && icon.sprite.Collection == _icons && _nativeIcons != null)
                icon.sprite.SetSprite(_nativeIcons, 0);
        }

        internal static void DrawIcon(InvItemClass item)
        {
            string key = IconKey(item);
            if (key == null || item.UIInvItem == null || item.UIInvItem.sprite == null || item.slot == null || item.slot.inventory == null || !item.slot.inventory.open)
                return;
            tk2dBaseSprite sprite = item.UIInvItem.sprite;
            if (_icons == null && !MakeIcons(sprite))
                return;
            sprite.SetSprite(_icons, _icons.GetSpriteIdByName(key));
            sprite.Build();
        }

        private static bool MakeIcons(tk2dBaseSprite native)
        {
            tk2dSpriteDefinition like = native.CurrentSprite;
            if (like == null || like.positions.Length < 4)
                return false;
            List<string> names = _data.Icons.Keys.ToList();
            List<Rect> regions = names.Select(n => new Rect(_data.Icons[n][0], _data.Icons[n][1], _data.Icons[n][2], _data.Icons[n][3])).ToList();
            List<Vector2> anchors = regions.Select(r => new Vector2(r.width / 2f, r.height / 2f)).ToList();
            // As large per pixel as the game's icons, some of which lie on their side on the sheet.
            Texture page = like.material.mainTexture;
            float across = Mathf.Abs(like.positions[1].x - like.positions[0].x);
            float pixels = Mathf.Max(Mathf.Abs(like.uvs[1].x - like.uvs[0].x) * page.width, Mathf.Abs(like.uvs[1].y - like.uvs[0].y) * page.height);
            if (across <= 0f || pixels < 1f)
                return false;
            _nativeIcons = native.Collection;
            _icons = Collection("ExtractionPartIcons", _sheet, _width, _height, names, regions, anchors, 2f * pixels / across,
                like.materialInst != null ? like.materialInst : like.material);
            // A long barrel would stick out of its place.
            foreach (tk2dSpriteDefinition icon in _icons.spriteDefinitions)
            {
                float longest = Mathf.Max(icon.positions[3].x - icon.positions[0].x, icon.positions[3].y - icon.positions[0].y), most = IconPixels * across / pixels;
                if (longest <= most)
                    continue;
                foreach (Vector3[] part in new[] { icon.positions, icon.boundsData, icon.untrimmedBoundsData })
                    for (int i = 0; i < part.Length; i++)
                        part[i] *= most / longest;
            }

            return true;
        }
    }
}
