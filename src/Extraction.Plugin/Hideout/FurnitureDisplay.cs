using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;
using UObject = UnityEngine.Object;

namespace DarkwoodExtraction.Plugin.Hideout
{
    /// <summary>
    /// The pictures on a piece of built furniture: extra art, and the weapons in a rack. They have no body and no
    /// scripts, and they move with the piece.
    /// </summary>
    internal sealed class FurnitureDisplay : MonoBehaviour
    {
        private const float RefreshSeconds = 0.25f;
        // Above flat furniture, below the characters.
        private const float Height = 11f;
        private static readonly Quaternion Lying = Quaternion.Euler(90f, 0f, 0f);
        // Item icons are bright screen art.
        private static readonly Color IconTint = new Color(0.92f, 0.90f, 0.86f, 1f);
        // One picture fades into the next.
        private const float FadeSeconds = 0.8f;
        // For weapons without an entry in the catalog. Icons point up right.
        private static readonly WeaponArt UnknownWeapon = new WeaponArt { Yaw = -45f, Size = 38f };
        private static readonly Dictionary<Texture, Material> WorldMaterials = new Dictionary<Texture, Material>();

        // They live in the scene. A new scene makes them again.
        private static readonly Dictionary<string, tk2dSpriteCollectionData> CutSheets = new Dictionary<string, tk2dSpriteCollectionData>();

        private FurnitureDefinition _definition;
        private global::Inventory _inventory;
        private Material _worldMaterial;
        private readonly List<GameObject> _weapons = new List<GameObject>();
        private string _shown = string.Empty;
        private float _nextRefresh;
        private readonly List<Drifter> _drifters = new List<Drifter>();

        /// <summary>A part that moves: two pictures on top of each other, one coming and one going.</summary>
        private sealed class Drifter
        {
            public Transform Pivot;
            public Vector3 Rest;
            public bool Sways;
            public tk2dBaseSprite From;
            public tk2dBaseSprite To;
            public int[] Frames;
            public Color Color;
            public float Phase;
        }

        internal static Vector3 Stretch(FurnitureDefinition definition, Vector3 scale)
        {
            // Lying flat, the local Y of the art points along Z.
            return new Vector3(scale.x * definition.ScaleX, scale.y * definition.ScaleZ, scale.z);
        }

        /// <param name="center">Where the center of the furniture's own art is.</param>
        /// <param name="inventory">The live contents of a rack, or null.</param>
        /// <param name="ghost">A placement preview: it is painted in one color, so nothing on it moves.</param>
        internal static void Attach(GameObject furniture, FurnitureDefinition definition, Vector2 center, float yaw, global::Inventory inventory, bool ghost, HideoutBuiltFurnitureRecord record = null)
        {
            var isRack = HideoutBuildPolicy.IsKind(definition, FurnitureDefinition.KindWeapons) && inventory != null;
            var isDevice = HideoutBuildPolicy.IsDevice(definition) && !ghost;
            if (HideoutBuildPolicy.IsUpgrade(definition))
            {
                AttachStation(furniture, definition, center, yaw);
                return;
            }
            if (definition.Flat && HideoutBuildPolicy.IsTrophy(definition)
                && definition.Parts.Count == 1 && !string.IsNullOrEmpty(definition.Parts[0].Image))
            {
                Repaint(furniture, definition.Parts[0].Image);
                HideoutProjectionService.CenterOn(furniture, center);
                return;
            }
            if (!isRack && !isDevice && definition.Parts.Count == 0)
                return;
            var holder = new GameObject("DWX_Display");
            holder.layer = furniture.layer;
            holder.transform.rotation = Quaternion.Euler(0f, yaw, 0f) * Lying;
            holder.transform.position = new Vector3(center.x, HeightOn(furniture.transform), center.y);
            // Keeps its size, whatever the furniture is stretched to.
            holder.transform.SetParent(furniture.transform, true);
            var display = holder.AddComponent<FurnitureDisplay>();
            display._definition = definition;
            var order = 0;
            Transform swivel = null;
            var stage = FarmPolicy.StageOf(PluginServices.Catalog?.Furniture, record);
            foreach (var part in definition.Parts)
            {
                if (part.Stage > 0 && (part.Stage != stage || part.Crop.Length > 0 && !string.Equals(part.Crop, record.CropTypeId, StringComparison.OrdinalIgnoreCase)))
                    continue;
                var pivot = display.ShowPart(part, order, ghost);
                if (part.Swivels)
                    swivel = pivot;
                order += 2;
            }
            if (isDevice)
                holder.AddComponent<SecurityDevice>().Begin(definition, swivel);
            if (!isRack)
                return;
            display._inventory = inventory;
            var art = furniture.GetComponentsInChildren<tk2dBaseSprite>().Select(s => s.GetComponent<Renderer>()).FirstOrDefault(r => r != null);
            display._worldMaterial = art != null ? art.sharedMaterial : null;
        }

        /// <summary>The level whose pictures a station shows. See <see cref="HideoutBuildPolicy.LevelShown"/>.</summary>
        internal static int LevelShown(FurnitureDefinition definition)
        {
            return HideoutBuildPolicy.LevelShown(definition, PluginServices.CampaignStore?.Current);
        }

        /// <summary>The pictures of an upgrade, laid out around its home and turned with the station. Its own art stays unseen.</summary>
        private static void AttachStation(GameObject furniture, FurnitureDefinition definition, Vector2 center, float yaw)
        {
            foreach (var own in furniture.GetComponentsInChildren<tk2dBaseSprite>(true))
                own.color = Color.clear;
            var holder = new GameObject("DWX_Display") { layer = furniture.layer };
            var order = 0;
            foreach (var piece in HideoutVisualPolicy.PiecesAt(HideoutProjectionService.Visuals, definition.UpgradeId, LevelShown(definition)))
            {
                var prefab = Resources.Load<GameObject>("Prefabs/" + piece.Prefab);
                if (prefab == null)
                {
                    PluginServices.Diagnostics?.LogWarning("[Furniture] Missing prefab " + piece.Prefab);
                    continue;
                }
                var art = HideoutProjectionService.CreateGhost(prefab, "Station_" + piece.Name);
                foreach (var body in art.GetComponentsInChildren<Collider>(true))
                    UObject.DestroyImmediate(body);
                HideoutVisualPolicy.TryGetLayerHeight(piece.Layer, out var height);
                var spot = new Vector2(piece.X - definition.Home[0], piece.Z - definition.Home[1]);
                art.transform.rotation = Quaternion.Euler(0f, piece.Yaw, 0f) * (piece.Image.Length > 0 ? Lying : prefab.transform.rotation);
                Dress(art, piece);
                art.transform.position = new Vector3(spot.x, height + order++ * 0.02f, spot.y);
                HideoutProjectionService.FitInto(art, spot, piece.Size, piece.Enlarge);
                ShowUnseen(art);
                art.transform.SetParent(holder.transform, true);
            }
            holder.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
            holder.transform.position = new Vector3(center.x, 0f, center.y);
            holder.transform.SetParent(furniture.transform, true);
            holder.AddComponent<FurnitureDisplay>()._definition = definition;
        }

        /// <summary>The own picture, the piece of the native one and the color that the content asks for.</summary>
        private static void Dress(GameObject art, HideoutVisualPiece piece)
        {
            var main = art.GetComponent<tk2dBaseSprite>();
            if (main != null && piece.Image.Length > 0)
            {
                Repaint(art, piece.Image);
                art.transform.localScale = main.scale = Vector3.one;
            }
            else if (main != null && piece.Cut.Count > 2)
            {
                var sheet = CutOut(piece.Prefab, piece.Cut, main.Collection, main.spriteId);
                foreach (var part in art.GetComponentsInChildren<Renderer>(true))
                    part.enabled = part.gameObject == art;
                main.SetSprite(sheet, 0);
            }
            if (piece.Tint == null || piece.Tint.Length < 3)
                return;
            foreach (var sprite in art.GetComponentsInChildren<tk2dBaseSprite>(true))
                sprite.color *= new Color(piece.Tint[0], piece.Tint[1], piece.Tint[2], 1f);
        }

        private static readonly Dictionary<Material, Material> Plain = new Dictionary<Material, Material>();

        /// <summary>Loose things vanish when nobody looks at them. On a station they stay, like the furniture they lie on.</summary>
        private static void ShowUnseen(GameObject art)
        {
            foreach (var part in art.GetComponentsInChildren<Renderer>(true))
            {
                var masked = part.sharedMaterial;
                if (masked == null || masked.shader == null || masked.shader.name != "Darkwood/FOVmasked")
                    continue;
                if (!Plain.TryGetValue(masked, out var plain) || plain == null)
                {
                    var shader = Shader.Find("Darkwood/DefaultTexture");
                    if (shader == null)
                        return;
                    Plain[masked] = plain = new Material(masked) { shader = shader, hideFlags = HideFlags.HideAndDontSave };
                }
                part.sharedMaterial = plain;
            }
        }

        /// <summary>The upgrade has a new level.</summary>
        internal static void ShowLevel(GameObject furniture, FurnitureDefinition definition, HideoutBuiltFurnitureRecord record, Vector2? center = null, float? yaw = null)
        {
            ShowCrop(furniture, definition, record, center, yaw);
        }

        /// <summary>What grows in the bed has changed.</summary>
        internal static void ShowCrop(GameObject furniture, FurnitureDefinition definition, HideoutBuiltFurnitureRecord record, Vector2? center = null, float? yaw = null)
        {
            foreach (var old in furniture.GetComponentsInChildren<FurnitureDisplay>(true))
                UObject.DestroyImmediate(old.gameObject);
            Attach(furniture, definition, center ?? new Vector2(record.WorldX, record.WorldZ), yaw ?? record.RotationY, null, false, record);
        }

        private static float HeightOn(Transform furniture)
        {
            return Mathf.Max(Height, furniture.position.y + 1f);
        }

        private Transform ShowPart(FurniturePart part, int order, bool ghost)
        {
            var prefab = Resources.Load<GameObject>("Prefabs/" + part.Prefab);
            var source = prefab != null ? prefab.GetComponent<tk2dBaseSprite>() : null;
            if (source == null || source.Collection == null)
            {
                PluginServices.Diagnostics?.LogWarning("[Furniture] No art in " + part.Prefab);
                return null;
            }
            var frames = part.Frames.Select(f => source.Collection.GetSpriteIdByName(f, -1)).Where(id => id >= 0).ToArray();
            if (frames.Length < part.Frames.Count)
                PluginServices.Diagnostics?.LogWarning("[Furniture] Missing pictures in " + part.Prefab);

            var sheet = source.Collection;
            var still = frames.Length > 0 ? frames[frames.Length / 2] : source.spriteId;
            var own = !string.IsNullOrEmpty(part.Image);
            if (own || part.Cut.Count > 2)
            {
                sheet = own ? OwnPicture(part.Image, sheet, still) : CutOut(part.Prefab, part.Cut, sheet, still);
                if (sheet == null)
                    return null;
                still = 0;
            }

            var pivot = new GameObject("Part").transform;
            pivot.gameObject.layer = gameObject.layer;
            pivot.SetParent(transform, false);
            // Up is where the local Z of the holder points away from.
            pivot.localPosition = new Vector3(part.X, part.Z, -0.02f * order);
            // Characters are turned by the way they look, so their pictures are taken as drawn.
            var native = own || frames.Length > 0 ? Quaternion.identity : Quaternion.Inverse(Lying) * prefab.transform.rotation;
            pivot.localRotation = Quaternion.Euler(0f, 0f, -part.Yaw) * native;
            pivot.localScale = new Vector3(prefab.transform.localScale.x * source.scale.x * part.ScaleX, prefab.transform.localScale.y * source.scale.y * part.ScaleZ, 1f);

            var color = part.Color != null && part.Color.Length == 4 ? new Color(part.Color[0], part.Color[1], part.Color[2], part.Color[3]) : source.color;
            // All pictures share the pivot of the sheet, so the middle one says where the center is.
            var offset = Vector3.zero;
            var from = OnPivot(pivot, sheet, still, color, ref offset, true);
            if (!ghost && own && part.Drifts)
            {
                var body = _drifters.LastOrDefault(d => d.Sways);
                if (body != null)
                    pivot.SetParent(body.Pivot, true);
            }
            if (ghost || own || part.Cut.Count > 2 || frames.Length < 2 && !part.Drifts)
                return pivot;
            _drifters.Add(new Drifter
            {
                Pivot = pivot,
                Rest = pivot.localPosition,
                Sways = part.Drifts,
                From = from,
                To = frames.Length > 1 ? OnPivot(pivot, sheet, still, color, ref offset, false) : null,
                Frames = frames,
                Color = color,
                Phase = UnityEngine.Random.Range(0f, 100f)
            });
            return pivot;
        }

        /// <summary>A sheet with one picture, which is the given piece of another one.</summary>
        private static tk2dSpriteCollectionData CutOut(string prefab, List<float[]> cut, tk2dSpriteCollectionData collection, int spriteId)
        {
            var key = prefab + "/" + spriteId + "/" + string.Join(" ", cut.Select(c => c[0] + "," + c[1]));
            if (CutSheets.TryGetValue(key, out var sheet) && sheet != null)
                return sheet;

            var whole = collection.inst.spriteDefinitions[spriteId];
            // The first four corners of a picture: lower left, lower right, upper left, upper right.
            var origin = whole.positions[0];
            var right = whole.positions[1] - origin;
            var up = whole.positions[2] - origin;
            var uvOrigin = whole.uvs[0];
            var uvRight = whole.uvs[1] - uvOrigin;
            var uvUp = whole.uvs[2] - uvOrigin;
            return CutSheets[key] = SheetOf(cut.Select(c => origin + right * c[0] + up * c[1]).ToArray(),
                cut.Select(c => uvOrigin + uvRight * c[0] + uvUp * c[1]).ToArray(), PolygonCut.Triangles(cut), whole.material, whole.texelSize, collection.version);
        }

        /// <summary>Shows a picture of the mod itself instead of the native one.</summary>
        internal static void Repaint(GameObject go, string file)
        {
            var sprite = go.GetComponent<tk2dBaseSprite>();
            var sheet = sprite != null && sprite.Collection != null ? OwnPicture(file, sprite.Collection, sprite.spriteId) : null;
            if (sheet == null)
                return;
            foreach (var part in go.GetComponentsInChildren<Renderer>(true))
                part.enabled = part.gameObject == go;
            sprite.SetSprite(sheet, 0);
        }

        /// <summary>A sheet with one picture from content/art, lit like the given native one. Null if the file is missing.</summary>
        private static tk2dSpriteCollectionData OwnPicture(string file, tk2dSpriteCollectionData collection, int spriteId)
        {
            if (CutSheets.TryGetValue(file, out var sheet) && sheet != null)
                return sheet;
            var path = Path.Combine(PluginServices.PluginDirectory, "content", "art", Path.GetFileName(file));
            // Hard pixels, like the native art.
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false) { name = file, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
            if (!File.Exists(path) || !texture.LoadImage(File.ReadAllBytes(path)))
            {
                UObject.Destroy(texture);
                PluginServices.Diagnostics?.LogWarning("[Furniture] No picture at " + path);
                return null;
            }
            var native = collection.inst.spriteDefinitions[spriteId];
            var x = texture.width * 0.5f;
            var y = texture.height * 0.5f;
            return CutSheets[file] = SheetOf(
                new[] { new Vector3(-x, -y, 0f), new Vector3(x, -y, 0f), new Vector3(-x, y, 0f), new Vector3(x, y, 0f) },
                new[] { new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f) },
                new[] { 0, 3, 1, 2, 3, 0 }, new Material(native.material) { mainTexture = texture }, native.texelSize, collection.version);
        }

        private static tk2dSpriteCollectionData SheetOf(Vector3[] corners, Vector2[] uvs, int[] triangles, Material material, Vector2 texelSize, int version)
        {
            var bounds = new Bounds(corners[0], Vector3.zero);
            foreach (var corner in corners)
                bounds.Encapsulate(corner);
            var piece = new tk2dSpriteDefinition
            {
                name = "cut",
                positions = corners,
                uvs = uvs,
                indices = triangles,
                normals = new Vector3[0],
                tangents = new Vector4[0],
                boundsData = new[] { bounds.center, bounds.size },
                untrimmedBoundsData = new[] { bounds.center, bounds.size },
                texelSize = texelSize,
                material = material,
                complexGeometry = true
            };
            var holder = new GameObject("DWX_CutPicture");
            var sheet = holder.AddComponent<tk2dSpriteCollectionData>();
            sheet.spriteDefinitions = new[] { piece };
            sheet.material = material;
            sheet.materials = new[] { material };
            sheet.version = version;
            sheet.materialIdsValid = true;
            return sheet;
        }

        private static tk2dBaseSprite OnPivot(Transform pivot, tk2dSpriteCollectionData collection, int spriteId, Color color, ref Vector3 offset, bool measure)
        {
            var go = new GameObject("Picture");
            go.layer = pivot.gameObject.layer;
            go.transform.SetParent(pivot, false);
            var sprite = tk2dSprite.AddComponent(go, collection, spriteId);
            if (measure)
                offset = -sprite.GetBounds().center;
            go.transform.localPosition = new Vector3(offset.x, offset.y, measure ? 0f : -0.01f);
            sprite.color = color;
            return sprite;
        }

        private static void Drift(Drifter part, float time)
        {
            if (part.Sways)
            {
                // Uneven periods, so it never visibly repeats.
                part.Pivot.localPosition = part.Rest + new Vector3(Mathf.Sin(time * 0.43f) * 2.2f, Mathf.Sin(time * 0.29f + 1f) * 3.5f, 0f);
                part.Pivot.localRotation = Quaternion.Euler(0f, 0f, Mathf.Sin(time * 0.37f + 2f) * 4f);
            }
            if (part.To == null)
                return;
            var step = time / FadeSeconds;
            var index = Mathf.FloorToInt(step);
            var blend = step - index;
            Fade(part.From, part.Frames[index % part.Frames.Length], part.Color, 1f - blend);
            Fade(part.To, part.Frames[(index + 1) % part.Frames.Length], part.Color, blend);
        }

        private static void Fade(tk2dBaseSprite sprite, int spriteId, Color color, float share)
        {
            if (sprite.spriteId != spriteId)
                sprite.SetSprite(spriteId);
            color.a *= share;
            sprite.color = color;
        }

        private void Update()
        {
            // The game sets the height of new furniture a moment after it appears.
            var height = transform.parent != null ? HeightOn(transform.parent) : transform.position.y;
            if (Mathf.Abs(transform.position.y - height) > 0.01f)
                transform.position = new Vector3(transform.position.x, height, transform.position.z);
            foreach (var part in _drifters)
                Drift(part, Time.time + part.Phase);
            if (_inventory == null || Time.unscaledTime < _nextRefresh)
                return;
            _nextRefresh = Time.unscaledTime + RefreshSeconds;
            var types = _inventory.slots.Select(s => s != null && !InvItemClass.isNull(s.invItem) ? s.invItem.type : string.Empty).ToArray();
            var contents = string.Join("|", types);
            if (contents == _shown)
                return;
            _shown = contents;
            try
            {
                ShowWeapons(types);
            }
            catch (Exception ex)
            {
                PluginServices.Diagnostics?.LogError("[Furniture] Problem while showing weapons: " + ex);
            }
        }

        private void ShowWeapons(string[] types)
        {
            foreach (var old in _weapons.Where(w => w != null))
            {
                old.SetActive(false);
                UObject.Destroy(old);
            }
            _weapons.Clear();
            var icons = InventoryController.Instance != null ? InventoryController.Instance.invSprites : null;
            if (icons == null || ItemsDatabase.Instance == null)
                return;
            for (var i = 0; i < types.Length && i < _definition.Display.Count; i++)
            {
                var item = types[i].Length > 0 ? ItemsDatabase.Instance.getItem(types[i], false) : null;
                var id = item != null && !string.IsNullOrEmpty(item.iconType) ? icons.GetSpriteIdByName(item.iconType, -1) : -1;
                if (id < 0)
                    continue;
                var art = PluginServices.Catalog?.Furniture?.WeaponArt.FirstOrDefault(a => string.Equals(a.Icon, item.iconType, StringComparison.OrdinalIgnoreCase)) ?? UnknownWeapon;
                var sprite = Show(icons, id, _definition.Display[i].X, _definition.Display[i].Z, _definition.Parts.Count * 2 + i,
                    Quaternion.Inverse(Lying) * Quaternion.Euler(0f, art.Yaw, 0f) * Lying, art.Size);
                _weapons.Add(sprite.gameObject);
                sprite.color = IconTint;
                UseWorldMaterial(sprite.GetComponent<Renderer>());
            }
        }

        /// <summary>Icons are drawn for the screen, unlit. In the world they have to darken with the room.</summary>
        private void UseWorldMaterial(Renderer renderer)
        {
            var texture = renderer != null && renderer.sharedMaterial != null ? renderer.sharedMaterial.mainTexture : null;
            if (texture == null || _worldMaterial == null)
                return;
            if (!WorldMaterials.TryGetValue(texture, out var material) || material == null)
                WorldMaterials[texture] = material = new Material(_worldMaterial) { mainTexture = texture };
            renderer.sharedMaterial = material;
        }

        private tk2dSprite Show(tk2dSpriteCollectionData collection, int spriteId, float x, float z, int order, Quaternion rotation, float size)
        {
            var go = new GameObject("Picture");
            go.layer = gameObject.layer;
            go.transform.SetParent(transform, false);
            var sprite = tk2dSprite.AddComponent(go, collection, spriteId);
            var bounds = sprite.GetBounds();
            var largest = Mathf.Max(bounds.size.x, bounds.size.y);
            var scale = largest > 0.01f && size > 0f ? size / largest : 1f;
            go.transform.localScale = Vector3.one * scale;
            go.transform.localRotation = rotation;
            // Up is where the local Z of the holder points away from.
            go.transform.localPosition = new Vector3(x, z, -0.02f * order) - rotation * (bounds.center * scale);
            return sprite;
        }
    }
}
