using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DarkwoodExtraction.Plugin.Darkwood.Inventory;
using DarkwoodExtraction.Plugin.Presentation;
using DarkwoodExtraction.Plugin.Runtime;
using Newtonsoft.Json;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    /// <summary>
    /// Villagers who hold and swing a weapon the way the player does. Their pictures are put together from the player's
    /// own, out of the installed game: the hat gives way to a villager's cap and the coat is dyed.
    /// content/men.json says which pictures, and content/art/men_*.png what on them is coat, hat and cap.
    /// </summary>
    internal static class MenArt
    {
        internal sealed class Clip
        {
            public float Fps = 15f;
            public List<string> Frames = new List<string>();
            /// <summary>Step, text, number, fraction. The text "*" stands for the blow of the model itself.</summary>
            public List<object[]> Events = new List<object[]>();
        }

        internal sealed class Library
        {
            public int[] Sheet;
            /// <summary>The end of the barrel when he aims, in pixels from his middle.</summary>
            public float[] Muzzle;
            /// <summary>Upper body, legs, left, bottom, width, height, column and row on the sheet, middle of the hat, turn of the hat.</summary>
            public Dictionary<string, object[]> Sprites = new Dictionary<string, object[]>();
            public Dictionary<string, Clip> Clips = new Dictionary<string, Clip>();

            internal tk2dSpriteCollectionData Collection;
            internal Color32[] Plain;
            /// <summary>How bright the coat is, 0 for everything else.</summary>
            internal byte[] Coat;
            /// <summary>The player's hat under the cap. Clear elsewhere.</summary>
            internal Color32[] Hat;
            internal bool Failed;
            internal readonly Dictionary<string, Texture2D> Sheets = new Dictionary<string, Texture2D>();
        }

        internal sealed class CapPicture
        {
            public string Sprite;
            public float X, Y, Rx, Ry;
        }

        internal sealed class Data
        {
            public string Legs;
            public CapPicture Cap;
            public Dictionary<string, Library> Libraries = new Dictionary<string, Library>();
        }

        private const byte CoatMark = 80, HatMark = 160, CapMark = 240;
        private const int HatRoom = 14;
        private const float CoatGain = 2.4f;
        internal static readonly Color Brown = new Color(0.46f, 0.33f, 0.215f);
        private static readonly Color32 UnderHat = new Color32(20, 17, 15, 255);

        private static Data _data;
        private static bool _tried;
        private static readonly Dictionary<tk2dSpriteCollectionData, Library> ByCollection = new Dictionary<tk2dSpriteCollectionData, Library>();
        private static readonly Dictionary<int, Color32[]> Atlases = new Dictionary<int, Color32[]>();

        private static Data Load()
        {
            if (_tried)
                return _data;
            _tried = true;
            try
            {
                _data = JsonConvert.DeserializeObject<Data>(File.ReadAllText(Path.Combine(PluginServices.PluginDirectory, "content", "men.json")));
            }
            catch (Exception ex)
            {
                PluginServices.Diagnostics?.LogWarning("Encounters: men.json is unusable: " + ex.Message);
            }

            return _data;
        }

        /// <summary>The set of the player's animations for this item. Null when there are no men with it.</summary>
        internal static string NameFor(string typeId)
        {
            ItemsDatabase items = ItemsDatabase.Instance;
            InvItem item = typeId != null && items != null && items.hasItem(typeId) ? items.getItem(typeId, false) : null;
            Data data = item != null ? Load() : null;
            return data != null && item.aniLibrary != null && data.Libraries.ContainsKey(item.aniLibrary) ? item.aniLibrary : null;
        }

        internal static bool Owns(tk2dSpriteCollectionData collection)
        {
            return collection != null && ByCollection.ContainsKey(collection);
        }

        internal static float[] MuzzleOf(string name, string shown = "")
        {
            Library library;
            if (name == null || Load() == null || !_data.Libraries.TryGetValue(name, out library) || library.Muzzle == null)
                return null;
            float[] shift = shown.Length > 0 ? WeaponPartArt.MuzzleShiftOf(name, shown) : null;
            return shift == null ? library.Muzzle : new[] { library.Muzzle[0] + shift[0], library.Muzzle[1] + shift[1] };
        }

        /// <summary>The clip with the player's pictures, or null when this one keeps its own.</summary>
        internal static tk2dSpriteAnimationClip ClipFor(string name, string shown, string clip, tk2dSpriteAnimationClip native, string blow, tk2dSpriteDefinition villager)
        {
            Clip made;
            Library library = Ready(name, shown, villager);
            if (library == null || !library.Clips.TryGetValue(clip, out made))
                return null;
            tk2dSpriteAnimationFrame[] frames = new tk2dSpriteAnimationFrame[made.Frames.Count];
            for (int i = 0; i < frames.Length; i++)
            {
                frames[i] = new tk2dSpriteAnimationFrame();
                if (!WeaponLook.SetPicture(frames[i], library.Collection, made.Frames[i]))
                    return null;
            }

            foreach (object[] one in made.Events)
            {
                tk2dSpriteAnimationFrame frame = frames[Convert.ToInt32(one[0])];
                string text = (string)one[1];
                ArmedScavConfigurator.SetEvent(frame, text == "*" ? blow : text, Convert.ToInt32(one[2]));
                frame.eventFloat = Convert.ToSingle(one[3]);
            }

            return new tk2dSpriteAnimationClip { name = clip, fps = made.Fps, wrapMode = native != null ? native.wrapMode : tk2dSpriteAnimationClip.WrapMode.Once, frames = frames };
        }

        /// <summary>The whole sheet with coats of this color, and with hats of that color instead of the caps.</summary>
        internal static Texture2D SheetFor(tk2dSpriteCollectionData collection, Color color, Color? hat = null)
        {
            Library library;
            if (collection == null || !ByCollection.TryGetValue(collection, out library))
                return null;
            Texture2D sheet;
            string key = color + "/" + hat;
            if (library.Sheets.TryGetValue(key, out sheet) && sheet != null)
                return sheet;
            Color32[] pixels = (Color32[])library.Plain.Clone();
            for (int i = 0; i < pixels.Length; i++)
            {
                if (hat != null && library.Hat[i].a > 0)
                {
                    pixels[i] = Dyed(library.Hat[i], hat.Value);
                    continue;
                }

                float light = library.Coat[i] * CoatGain;
                if (light > 0f)
                    pixels[i] = new Color32((byte)Mathf.Min(255f, light * color.r), (byte)Mathf.Min(255f, light * color.g), (byte)Mathf.Min(255f, light * color.b), pixels[i].a);
            }

            sheet = new Texture2D(library.Sheet[0], library.Sheet[1], TextureFormat.RGBA32, false)
            {
                name = "ExtractionMen", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave
            };
            sheet.SetPixels32(pixels);
            sheet.Apply(false, true);
            return library.Sheets[key] = sheet;
        }

        private static Color32 Dyed(Color32 pixel, Color color)
        {
            float light = Math.Max(pixel.r, Math.Max(pixel.g, pixel.b));
            return new Color32((byte)Mathf.Min(255f, light * color.r), (byte)Mathf.Min(255f, light * color.g), (byte)Mathf.Min(255f, light * color.b), pixel.a);
        }

        /// <summary>
        /// The hat alone, off the armed picture with the most of it, upright. Null while none of them are built.
        /// The pivot is the middle of the hat, from the upper left.
        /// </summary>
        internal static Texture2D HatOf(Color color, out Vector2 pivot)
        {
            pivot = new Vector2(HatRoom, HatRoom);
            Library library = ByCollection.Values.FirstOrDefault();
            if (library == null)
                return null;
            const int side = HatRoom * 2;
            Color32[] best = null;
            int most = 0;
            foreach (object[] s in library.Sprites.Values)
            {
                if (Mathf.Abs(Convert.ToSingle(s[10])) > 5f)
                    continue;
                int left = Convert.ToInt32(s[2]), bottom = Convert.ToInt32(s[3]), wide = Convert.ToInt32(s[4]), high = Convert.ToInt32(s[5]);
                int start = (library.Sheet[1] - Convert.ToInt32(s[7]) - high) * library.Sheet[0] + Convert.ToInt32(s[6]);
                int hatX = Mathf.RoundToInt(Convert.ToSingle(s[8])) - left - HatRoom, hatY = Mathf.RoundToInt(Convert.ToSingle(s[9])) - bottom - HatRoom;
                Color32[] cut = new Color32[side * side];
                int found = 0;
                for (int i = 0; i < cut.Length; i++)
                {
                    int x = hatX + i % side, y = hatY + i / side;
                    if (x < 0 || y < 0 || x >= wide || y >= high)
                        continue;
                    Color32 one = library.Hat[start + y * library.Sheet[0] + x];
                    if (one.a == 0)
                        continue;
                    cut[i] = Dyed(one, color);
                    found++;
                }

                if (found <= most)
                    continue;
                most = found;
                best = cut;
            }

            if (best == null)
                return null;
            Texture2D picture = new Texture2D(side, side, TextureFormat.RGBA32, false)
            {
                name = "ExtractionHat", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave
            };
            picture.SetPixels32(best);
            picture.Apply(false, true);
            return picture;
        }

        /// <summary>Their pictures with these parts on the weapon, or without them if that does not work.</summary>
        private static Library Ready(string name, string shown, tk2dSpriteDefinition villager)
        {
            Library plain = Ready(name, villager), made;
            if (plain == null || string.IsNullOrEmpty(shown))
                return plain;
            string key = name + WeaponBuilds.LookMark + shown;
            if (WithParts.TryGetValue(key, out made))
                return made ?? plain;
            try
            {
                made = AddParts(name, shown, plain, villager);
            }
            catch (Exception ex)
            {
                made = null;
                PluginServices.Diagnostics?.LogWarning("Encounters: men with " + key + " show the plain weapon: " + ex.Message);
            }
            finally
            {
                Atlases.Clear();
            }

            WithParts[key] = made;
            return made ?? plain;
        }

        private static readonly Dictionary<string, Library> WithParts = new Dictionary<string, Library>(StringComparer.Ordinal);

        /// <summary>The finished pictures once more, with the patches of <see cref="WeaponPartArt"/> on them and room for what stands out.</summary>
        private static Library AddParts(string name, string shown, Library plain, tk2dSpriteDefinition villager)
        {
            Dictionary<string, tk2dSpriteDefinition> legs = PicturesOf(_data.Legs);
            Library made = new Library { Muzzle = MuzzleOf(name, shown), Clips = plain.Clips };
            int width = plain.Sheet[0], x = 0, y = 0, row = 0;
            foreach (KeyValuePair<string, object[]> entry in plain.Sprites)
            {
                object[] s = (object[])entry.Value.Clone();
                int left = Convert.ToInt32(s[2]), bottom = Convert.ToInt32(s[3]), right = left + Convert.ToInt32(s[4]), top = bottom + Convert.ToInt32(s[5]);
                int[] patch = WeaponPartArt.PatchOf(name, shown, (string)s[0]);
                if (patch != null)
                {
                    left = Math.Min(left, patch[0] + patch[8]);
                    bottom = Math.Min(bottom, patch[1] + patch[9]);
                    right = Math.Max(right, patch[0] + patch[8] + patch[6]);
                    top = Math.Max(top, patch[1] + patch[9] + patch[7]);
                }

                int wide = right - left, high = top - bottom;
                if (x + wide > width)
                {
                    x = 0;
                    y += row + 1;
                    row = 0;
                }

                s[2] = left;
                s[3] = bottom;
                s[4] = wide;
                s[5] = high;
                s[6] = x;
                s[7] = y;
                made.Sprites[entry.Key] = s;
                x += wide + 1;
                row = Math.Max(row, high);
            }

            int height = y + row;
            made.Sheet = new[] { width, height };
            made.Plain = new Color32[width * height];
            made.Coat = new byte[width * height];
            made.Hat = new Color32[width * height];
            foreach (KeyValuePair<string, object[]> entry in made.Sprites)
            {
                object[] s = entry.Value, old = plain.Sprites[entry.Key];
                int left = Convert.ToInt32(s[2]), bottom = Convert.ToInt32(s[3]), start = StartOf(s, made.Sheet);
                int oldStart = StartOf(old, plain.Sheet), shiftX = Convert.ToInt32(old[2]) - left, shiftY = Convert.ToInt32(old[3]) - bottom;
                for (int v = 0; v < Convert.ToInt32(old[5]); v++)
                {
                    int from = oldStart + v * plain.Sheet[0], to = start + (v + shiftY) * width + shiftX, count = Convert.ToInt32(old[4]);
                    Array.Copy(plain.Plain, from, made.Plain, to, count);
                    Array.Copy(plain.Coat, from, made.Coat, to, count);
                    Array.Copy(plain.Hat, from, made.Hat, to, count);
                }

                int[] patch = WeaponPartArt.PatchOf(name, shown, (string)s[0]);
                if (patch == null)
                    continue;
                tk2dSpriteDefinition under = (string)s[1] != string.Empty ? legs[(string)s[1]] : null;
                for (int v = 0; v < patch[7]; v++)
                {
                    for (int u = 0; u < patch[6]; u++)
                    {
                        Color32 part = WeaponPartArt.PatchPixel(patch, u, v);
                        if (part.a == 0)
                            continue;
                        int px = patch[0] + patch[8] + u, py = patch[1] + patch[9] + v, at = start + (py - bottom) * width + px - left;
                        // The cap is the villager's: the patch knows only the player's hat.
                        if (made.Hat[at].a > 0)
                            continue;
                        made.Coat[at] = 0;
                        made.Plain[at] = !WeaponPartArt.IsGap(part) ? part : under != null ? PixelAt(under, px + 0.5f, py + 0.5f) : new Color32(0, 0, 0, 0);
                    }
                }
            }

            Finish(name + WeaponBuilds.LookMark + shown, made, villager);
            return made;
        }

        /// <summary>The lower left pixel of a picture on its sheet. Rows count from the top in the file and from the bottom in Unity.</summary>
        private static int StartOf(object[] sprite, int[] sheet)
        {
            return (sheet[1] - Convert.ToInt32(sprite[7]) - Convert.ToInt32(sprite[5])) * sheet[0] + Convert.ToInt32(sprite[6]);
        }

        private static Library Ready(string name, tk2dSpriteDefinition villager)
        {
            Library library;
            if (name == null || Load() == null || !_data.Libraries.TryGetValue(name, out library) || library.Failed)
                return null;
            if (library.Collection != null)
                return library;
            try
            {
                Build(name, library, villager);
                return library;
            }
            catch (Exception ex)
            {
                library.Failed = true;
                PluginServices.Diagnostics?.LogWarning("Encounters: men with " + name + " keep their own pictures: " + ex.Message);
                return null;
            }
            finally
            {
                Atlases.Clear();
            }
        }

        private static void Build(string name, Library library, tk2dSpriteDefinition villager)
        {
            Dictionary<string, tk2dSpriteDefinition> bodies = PicturesOf(name), legs = PicturesOf(_data.Legs);
            tk2dSpriteDefinition cap = villager;
            int width = library.Sheet[0], height = library.Sheet[1];
            Color32[] marks = LoadMarks(name, width, height);
            library.Plain = new Color32[width * height];
            library.Coat = new byte[width * height];
            library.Hat = new Color32[width * height];
            foreach (KeyValuePair<string, object[]> entry in library.Sprites)
            {
                object[] s = entry.Value;
                tk2dSpriteDefinition body = bodies[(string)s[0]], under = (string)s[1] != string.Empty ? legs[(string)s[1]] : null;
                int left = Convert.ToInt32(s[2]), bottom = Convert.ToInt32(s[3]), wide = Convert.ToInt32(s[4]), high = Convert.ToInt32(s[5]);
                int column = Convert.ToInt32(s[6]), row = Convert.ToInt32(s[7]);
                float hatX = Convert.ToSingle(s[8]), hatY = Convert.ToSingle(s[9]), turn = Convert.ToSingle(s[10]) * Mathf.Deg2Rad;
                for (int y = 0; y < high; y++)
                {
                    for (int x = 0; x < wide; x++)
                    {
                        // Rows count from the top in the file and from the bottom in Unity.
                        int at = (height - row - high + y) * width + column + x;
                        Paint(library, marks[at].r, at, body, under, cap, left + x + 0.5f, bottom + y + 0.5f, hatX, hatY, turn);
                    }
                }

            }

            Finish(name, library, villager);
        }

        private static void Finish(string name, Library library, tk2dSpriteDefinition villager)
        {
            int width = library.Sheet[0], height = library.Sheet[1];
            List<string> names = new List<string>();
            List<Rect> regions = new List<Rect>();
            List<Vector2> anchors = new List<Vector2>();
            foreach (KeyValuePair<string, object[]> entry in library.Sprites)
            {
                object[] s = entry.Value;
                int left = Convert.ToInt32(s[2]), bottom = Convert.ToInt32(s[3]), wide = Convert.ToInt32(s[4]), high = Convert.ToInt32(s[5]);
                names.Add(entry.Key);
                regions.Add(new Rect(Convert.ToInt32(s[6]), Convert.ToInt32(s[7]), wide, high));
                anchors.Add(new Vector2(-left, bottom + high));
            }

            Texture2D sheet;
            tk2dSpriteCollectionData collection = tk2dSpriteCollectionData.CreateFromTexture(new Texture2D(width, height, TextureFormat.RGBA32, false),
                tk2dSpriteCollectionSize.Explicit(1f, 2f), names.ToArray(), regions.ToArray(), anchors.ToArray());
            collection.name = "ExtractionMen_" + name;
            UnityEngine.Object.DontDestroyOnLoad(collection.gameObject);
            ByCollection[collection] = library;
            sheet = SheetFor(collection, Brown);
            // The villager's material, so light, dark and the player's view treat him like the others.
            Material material = new Material(villager.materialInst != null ? villager.materialInst : villager.material) { name = "ExtractionMen", mainTexture = sheet, hideFlags = HideFlags.HideAndDontSave };
            UnityEngine.Object.Destroy(collection.material.mainTexture);
            UnityEngine.Object.Destroy(collection.material);
            collection.material = material;
            collection.materials = new[] { material };
            collection.textures = new Texture[] { sheet };
            foreach (tk2dSpriteDefinition definition in collection.spriteDefinitions)
                definition.material = material;
            library.Collection = collection;
        }

        private static void Paint(Library library, byte mark, int at, tk2dSpriteDefinition body, tk2dSpriteDefinition under, tk2dSpriteDefinition cap,
            float x, float y, float hatX, float hatY, float turn)
        {
            if (mark == CapMark || mark == HatMark)
                library.Hat[at] = PixelAt(body, x, y);
            if (mark == CapMark)
            {
                library.Plain[at] = CapAt(cap, x - hatX, y - hatY, turn);
                return;
            }

            Color32 color = PixelAt(body, x, y);
            if (mark == HatMark)
                color = new Color32(UnderHat.r, UnderHat.g, UnderHat.b, color.a);
            else if (mark == CoatMark)
                library.Coat[at] = Math.Max(color.r, Math.Max(color.g, color.b));
            if (under != null && color.a < 255)
            {
                Color32 leg = PixelAt(under, x, y);
                if (color.a < 128)
                    library.Coat[at] = 0;
                float over = color.a / 255f, below = leg.a / 255f * (1f - over), all = over + below;
                if (all > 0f)
                    color = new Color32((byte)((color.r * over + leg.r * below) / all), (byte)((color.g * over + leg.g * below) / all), (byte)((color.b * over + leg.b * below) / all), (byte)(all * 255f + 0.5f));
            }

            library.Plain[at] = color;
        }

        /// <summary>The villager's cap, turned like the hat was.</summary>
        private static Color32 CapAt(tk2dSpriteDefinition villager, float dx, float dy, float turn)
        {
            CapPicture cap = _data.Cap;
            float sin = Mathf.Sin(turn), cos = Mathf.Cos(turn), r = 0f, g = 0f, b = 0f;
            int found = 0;
            for (int i = 0; i < 16; i++)
            {
                float x = dx + (i % 4 - 1.5f) * 0.25f, y = dy + (i / 4 - 1.5f) * 0.25f;
                float sx = x * cos + y * sin, sy = y * cos - x * sin;
                if (sx * sx / (cap.Rx * cap.Rx) + sy * sy / (cap.Ry * cap.Ry) > 1f)
                    continue;
                Color32 one = PixelAt(villager, cap.X + sx, cap.Y + sy);
                if (one.a < 120)
                    continue;
                found++;
                r += one.r;
                g += one.g;
                b += one.b;
            }

            return found == 0 ? UnderHat : new Color32((byte)(r / found), (byte)(g / found), (byte)(b / found), 255);
        }

        /// <summary>The picture whose cap is taken.</summary>
        internal static string CapSprite
        {
            get { return Load() != null ? _data.Cap.Sprite : null; }
        }

        internal static Dictionary<string, tk2dSpriteDefinition> PicturesOf(string name)
        {
            tk2dSpriteAnimation animations = Resources.Load(name, typeof(tk2dSpriteAnimation)) as tk2dSpriteAnimation;
            if (animations == null)
                throw new InvalidDataException("no animations " + name);
            Dictionary<string, tk2dSpriteDefinition> found = new Dictionary<string, tk2dSpriteDefinition>();
            foreach (tk2dSpriteAnimationClip clip in animations.clips)
            {
                if (clip == null || clip.Empty)
                    continue;
                foreach (tk2dSpriteAnimationFrame frame in clip.frames)
                {
                    if (frame.spriteCollection == null)
                        continue;
                    tk2dSpriteDefinition[] all = frame.spriteCollection.inst.spriteDefinitions;
                    if (frame.spriteId >= 0 && frame.spriteId < all.Length)
                        found[all[frame.spriteId].name] = all[frame.spriteId];
                }
            }

            return found;
        }

        private static Color32[] LoadMarks(string name, int width, int height)
        {
            Texture2D file = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            try
            {
                if (!file.LoadImage(File.ReadAllBytes(Path.Combine(PluginServices.PluginDirectory, "content", "art", "men_" + name + ".png"))) || file.width != width || file.height != height)
                    throw new InvalidDataException("the marks do not fit");
                return file.GetPixels32();
            }
            finally
            {
                UnityEngine.Object.Destroy(file);
            }
        }

        /// <summary>Lets go of the game's sheets that <see cref="PixelAt"/> has read.</summary>
        internal static void Forget()
        {
            Atlases.Clear();
        }

        /// <summary>The pixel of a picture at this place, measured from its middle. Clear outside.</summary>
        internal static Color32 PixelAt(tk2dSpriteDefinition picture, float x, float y)
        {
            Vector3[] corners = picture.positions;
            for (int tile = 0; tile + 3 < corners.Length; tile += 4)
            {
                Vector3 origin = corners[tile];
                float across = (x - origin.x) / (corners[tile + 1].x - origin.x), up = (y - origin.y) / (corners[tile + 2].y - origin.y);
                if (!(across >= 0f && across < 1f && up >= 0f && up < 1f))
                    continue;
                Vector2 uv = picture.uvs[tile] + (picture.uvs[tile + 1] - picture.uvs[tile]) * across + (picture.uvs[tile + 2] - picture.uvs[tile]) * up;
                Texture source = (picture.materialInst != null ? picture.materialInst : picture.material).mainTexture;
                Color32[] atlas;
                if (!Atlases.TryGetValue(source.GetInstanceID(), out atlas))
                    Atlases[source.GetInstanceID()] = atlas = DarkwoodAssetBridge.GetReadableAtlas(source).GetPixels32();
                int column = Mathf.Clamp((int)(uv.x * source.width), 0, source.width - 1), row = Mathf.Clamp((int)(uv.y * source.height), 0, source.height - 1);
                return atlas[row * source.width + column];
            }

            return new Color32(0, 0, 0, 0);
        }

    }

    /// <summary>A man in the color of his side, whichever sheet his picture of the moment is on.</summary>
    internal sealed class DyedCoat : MonoBehaviour
    {
        private static readonly int MainTexture = Shader.PropertyToID("_MainTex");

        internal string FactionId;
        internal Color Color = MenArt.Brown;
        /// <summary>Null for the cap everybody wears.</summary>
        internal Color? Hat;
        private tk2dBaseSprite _sprite;
        private Renderer _renderer;
        private tk2dSpriteCollectionData _last;

        internal static void Put(Component man, string factionId, Color color)
        {
            DyedCoat coat = man.GetComponent<DyedCoat>();
            if (coat == null)
                coat = man.gameObject.AddComponent<DyedCoat>();
            coat.FactionId = factionId;
            coat.Color = color;
            coat._last = null;
            coat.Fit(coat._sprite);
        }

        internal static void PutHat(Component man, Color hat)
        {
            DyedCoat coat = man.GetComponent<DyedCoat>();
            if (coat == null)
                coat = man.gameObject.AddComponent<DyedCoat>();
            coat.Hat = hat;
            coat._last = null;
            coat.Fit(coat._sprite);
        }

        private void Awake()
        {
            _sprite = GetComponent<tk2dBaseSprite>();
            _renderer = GetComponent<Renderer>();
            if (_sprite != null)
                _sprite.SpriteChanged += Fit;
        }

        private void OnDestroy()
        {
            if (_sprite != null)
                _sprite.SpriteChanged -= Fit;
        }

        private void LateUpdate()
        {
            Fit(_sprite);
        }

        private void Fit(tk2dBaseSprite sprite)
        {
            if (sprite == null || _renderer == null || FactionId == null && Hat == null || ReferenceEquals(sprite.Collection, _last) || sprite.Collection == null)
                return;
            _last = sprite.Collection;
            Texture2D sheet = MenArt.Owns(_last) ? MenArt.SheetFor(_last, Color, Hat) : FactionId == null ? null : FactionClothes.SheetOf(this, sprite, FactionId, Color);
            MaterialPropertyBlock block = new MaterialPropertyBlock();
            _renderer.GetPropertyBlock(block);
            if (sheet != null)
                block.SetTexture(MainTexture, sheet);
            else
                block.Clear();
            _renderer.SetPropertyBlock(block);
        }
    }
}
