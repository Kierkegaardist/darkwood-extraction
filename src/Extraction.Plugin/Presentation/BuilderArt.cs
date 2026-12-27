using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Hideout;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;
using UnityEngine.UI;
using UObject = UnityEngine.Object;

namespace DarkwoodExtraction.Plugin.Presentation
{
    /// <summary>A few straight lines as a symbol, in a square from -1 to 1.</summary>
    internal sealed class LineGlyph : MaskableGraphic
    {
        /// <summary>x0, y0, x1, y1 and thickness of each line.</summary>
        private float[][] _lines = new float[0][];

        internal void Set(params float[][] lines)
        {
            _lines = lines;
            SetVerticesDirty();
        }

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            var rect = GetPixelAdjustedRect();
            var half = Mathf.Min(rect.width, rect.height) / 2f;
            foreach (var l in _lines)
            {
                Vector2 a = rect.center + new Vector2(l[0], l[1]) * half, b = rect.center + new Vector2(l[2], l[3]) * half;
                var along = (b - a).normalized;
                var side = new Vector2(-along.y, along.x) * (l[4] * half / 2f);
                var first = vh.currentVertCount;
                foreach (var corner in new[] { a - side, a + side, b + side, b - side })
                    vh.AddVert(corner, color, Vector2.zero);
                vh.AddTriangle(first, first + 1, first + 2);
                vh.AddTriangle(first, first + 2, first + 3);
            }
        }
    }

    /// <summary>A room from above: floor, furniture, walls, doors and windows.</summary>
    internal sealed class RoomSketch : MaskableGraphic
    {
        private static readonly Color Floor = new Color(0.33f, 0.27f, 0.2f, 1f);
        private static readonly Color Rug = new Color(0.42f, 0.24f, 0.17f, 1f);
        private static readonly Color Piece = new Color(0.62f, 0.54f, 0.4f, 1f);
        private static readonly Color Lamp = new Color(0.95f, 0.78f, 0.38f, 1f);
        private static readonly Color Wall = new Color(0.86f, 0.82f, 0.72f, 1f);
        private static readonly Color Door = new Color(0.7f, 0.4f, 0.18f, 1f);
        private static readonly Color Glass = new Color(0.45f, 0.66f, 0.72f, 1f);

        private readonly List<KeyValuePair<Rect, Color>> _boxes = new List<KeyValuePair<Rect, Color>>();
        private Vector2 _size = Vector2.one;

        internal void Set(RoomBlueprint room, FurnitureCatalogConfig config)
        {
            const float cell = HideoutPlanGrid.CellSize;
            _boxes.Clear();
            _size = new Vector2(room.Width, room.Depth) * cell;
            var grid = new HideoutPlanGrid(room.ToPlan());
            foreach (var c in grid.Cells())
                Box(c[0] * cell, c[1] * cell, (c[0] + 1) * cell, (c[1] + 1) * cell, Floor);
            foreach (var piece in room.Pieces.Select(p => new { At = p, Type = config.Find(p.TypeId) }).Where(p => p.Type != null).OrderBy(p => p.Type.Flat ? 0 : 1))
            {
                var body = HideoutBuildPolicy.Around(piece.Type, piece.At.X + _size.x / 2f, piece.At.Z + _size.y / 2f, piece.At.Yaw);
                Box(body.X0 + 3f, body.Z0 + 3f, body.X1 - 3f, body.Z1 - 3f, piece.Type.Flat ? Rug : HideoutBuildPolicy.IsLamp(piece.Type) ? Lamp : Piece);
            }
            foreach (var vertical in new[] { false, true })
            {
                foreach (var e in grid.Edges(vertical))
                    Edge(vertical, e[0], e[1], e[1] + 1, 9f, Wall);
            }
            foreach (var o in grid.Openings)
                Edge(o.Vertical, o.Line, o.Start + 0.7f, o.Start + HideoutPlanGrid.OpeningEdges - 0.7f, 10f, o.Kind == HideoutPlanOpening.KindWindow ? Glass : Door);
            SetVerticesDirty();
        }

        private void Edge(bool vertical, float line, float from, float to, float half, Color tint)
        {
            const float cell = HideoutPlanGrid.CellSize;
            if (vertical)
                Box(line * cell - half, from * cell - half, line * cell + half, to * cell + half, tint);
            else
                Box(from * cell - half, line * cell - half, to * cell + half, line * cell + half, tint);
        }

        private void Box(float x0, float z0, float x1, float z1, Color tint)
        {
            _boxes.Add(new KeyValuePair<Rect, Color>(Rect.MinMaxRect(x0, z0, x1, z1), tint));
        }

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            var rect = GetPixelAdjustedRect();
            // Small rooms look small beside large ones.
            var scale = Mathf.Min(rect.width / Mathf.Max(_size.x + 20f, 420f), rect.height / Mathf.Max(_size.y + 20f, 340f));
            foreach (var box in _boxes)
            {
                Vector2 a = rect.center + (box.Key.min - _size / 2f) * scale, b = rect.center + (box.Key.max - _size / 2f) * scale;
                var first = vh.currentVertCount;
                vh.AddVert(new Vector3(a.x, a.y), box.Value * color, Vector2.zero);
                vh.AddVert(new Vector3(a.x, b.y), box.Value * color, Vector2.zero);
                vh.AddVert(new Vector3(b.x, b.y), box.Value * color, Vector2.zero);
                vh.AddVert(new Vector3(b.x, a.y), box.Value * color, Vector2.zero);
                vh.AddTriangle(first, first + 1, first + 2);
                vh.AddTriangle(first, first + 2, first + 3);
            }
        }
    }

    /// <summary>One mesh of a native object, flat in the interface.</summary>
    internal sealed class ArtPiece : MaskableGraphic
    {
        private Texture _texture;
        private Vector2[] _points = new Vector2[0];
        private Vector2[] _uvs = new Vector2[0];
        private Color32[] _tints = new Color32[0];
        private int[] _triangles = new int[0];
        private Vector2 _extent = Vector2.one;

        public override Texture mainTexture
        {
            get { return _texture != null ? _texture : s_WhiteTexture; }
        }

        /// <param name="points">Relative to the middle.</param>
        /// <param name="extent">Half the size of the whole picture, which is fitted into the rect.</param>
        internal void Set(Texture texture, Vector2[] points, Vector2[] uvs, Color32[] tints, int[] triangles, Vector2 extent)
        {
            _extent = extent;
            _texture = texture;
            _points = points;
            _uvs = uvs;
            _tints = tints;
            _triangles = triangles;
            SetAllDirty();
        }

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            var rect = GetPixelAdjustedRect();
            var half = Mathf.Min(rect.width / _extent.x, rect.height / _extent.y) / 2f;
            for (var i = 0; i < _points.Length; i++)
                vh.AddVert(rect.center + _points[i] * half, (Color)_tints[i] * color, _uvs[i]);
            for (var i = 0; i + 2 < _triangles.Length; i += 3)
                vh.AddTriangle(_triangles[i], _triangles[i + 1], _triangles[i + 2]);
        }
    }

    /// <summary>Pictures of what can be built, taken from the art that will stand in the hideout.</summary>
    internal static class BuilderArt
    {
        private sealed class Layer
        {
            internal Texture Texture;
            internal Vector2[] Points;
            internal Vector2[] Uvs;
            internal Color32[] Tints;
            internal int[] Triangles;
            internal float Height;
            internal Vector2 Extent;
        }

        private static readonly Dictionary<string, List<Layer>> Known = new Dictionary<string, List<Layer>>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, Texture2D> Floors = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);

        internal static void AddFurniture(Transform parent, FurnitureDefinition definition, Color tint)
        {
            if (!Known.TryGetValue(definition.TypeId, out var layers))
            {
                layers = new List<Layer>();
                try
                {
                    layers = Photograph(definition);
                }
                catch (Exception ex)
                {
                    PluginServices.Diagnostics?.LogWarning("[Builder] No picture of " + definition.TypeId + ": " + ex.Message);
                }
                Known[definition.TypeId] = layers;
            }
            foreach (var layer in layers)
            {
                var piece = SovietUiStyle.NewRect("Art", parent).gameObject.AddComponent<ArtPiece>();
                SovietUiStyle.Stretch(piece.rectTransform, 0f, 0f, 0f, 0f);
                piece.raycastTarget = false;
                piece.color = tint;
                piece.Set(layer.Texture, layer.Points, layer.Uvs, layer.Tints, layer.Triangles, layer.Extent);
            }
        }

        private static List<Layer> Photograph(FurnitureDefinition definition)
        {
            var prefab = Resources.Load<GameObject>("Prefabs/" + definition.Prefab);
            if (prefab == null)
                throw new InvalidOperationException("missing prefab");
            var ghost = HideoutProjectionService.CreateGhost(prefab, "Photo");
            try
            {
                ghost.transform.localScale = FurnitureDisplay.Stretch(definition, ghost.transform.localScale);
                ghost.transform.rotation = HideoutFurnitureService.BaseRotation(prefab, definition);
                HideoutProjectionService.CenterOn(ghost, Vector2.zero);
                FurnitureDisplay.Attach(ghost, definition, Vector2.zero, 0f, null, true);
                var layers = new List<Layer>();
                foreach (var filter in ghost.GetComponentsInChildren<MeshFilter>())
                {
                    var renderer = filter.GetComponent<MeshRenderer>();
                    var mesh = filter.sharedMesh;
                    if (renderer == null || !renderer.enabled || mesh == null || renderer.sharedMaterial == null || renderer.sharedMaterial.mainTexture == null || mesh.vertexCount == 0)
                        continue;
                    var world = mesh.vertices.Select(v => filter.transform.TransformPoint(v)).ToArray();
                    var colors = mesh.colors32;
                    layers.Add(new Layer
                    {
                        Texture = renderer.sharedMaterial.mainTexture,
                        Points = world.Select(w => new Vector2(w.x, w.z)).ToArray(),
                        Uvs = mesh.uv,
                        Tints = colors.Length == world.Length ? colors : Enumerable.Repeat(new Color32(255, 255, 255, 255), world.Length).ToArray(),
                        Triangles = mesh.triangles,
                        Height = world[0].y
                    });
                }
                if (layers.Count == 0)
                    throw new InvalidOperationException("no art");
                var all = layers.SelectMany(l => l.Points).ToList();
                var min = new Vector2(all.Min(p => p.x), all.Min(p => p.y));
                var max = new Vector2(all.Max(p => p.x), all.Max(p => p.y));
                var middle = (min + max) / 2f;
                var half = Mathf.Max(1f, Mathf.Max(max.x - min.x, max.y - min.y) / 2f);
                foreach (var layer in layers)
                {
                    layer.Points = layer.Points.Select(p => (p - middle) / half).ToArray();
                    // Small things stay smaller than big ones.
                    layer.Extent = (max - min) / 2f / half * Mathf.Clamp(38f / half, 1f, 1.8f);
                }
                return layers.OrderBy(l => l.Height).ToList();
            }
            finally
            {
                ghost.SetActive(false);
                UObject.Destroy(ghost);
            }
        }

        internal static void AddFloor(Transform parent, FloorStyle style)
        {
            var tint = style.Tint != null && style.Tint.Count >= 3 ? new Color(style.Tint[0], style.Tint[1], style.Tint[2]) : Color.white;
            if (!string.IsNullOrEmpty(style.Image))
            {
                var image = SovietUiStyle.NewRect("Art", parent).gameObject.AddComponent<RawImage>();
                SovietUiStyle.Stretch(image.rectTransform, 0f, 0f, 0f, 0f);
                image.raycastTarget = false;
                image.texture = Load(style.Image);
                // About three tiles of the hideout.
                var part = Mathf.Clamp(HideoutPlanCells * 64f / Mathf.Max(64f, style.Size), 0.2f, 1f);
                image.uvRect = new Rect(0f, 0f, part, part);
                image.color = tint;
                return;
            }
            var prefab = Resources.Load<GameObject>("Prefabs/" + PluginServices.Catalog?.HideoutVisuals?.FloorPrefab);
            var sprite = prefab != null ? prefab.GetComponent<tk2dBaseSprite>() : null;
            var definition = sprite != null && sprite.Collection != null ? sprite.Collection.spriteDefinitions[sprite.spriteId] : null;
            if (definition?.material == null || definition.uvs.Length != 4)
                return;
            var right = definition.uvs[1] - definition.uvs[0];
            var up = definition.uvs[2] - definition.uvs[0];
            Vector2 At(float a, float b) => definition.uvs[0] + right * a + up * b;
            var piece = SovietUiStyle.NewRect("Art", parent).gameObject.AddComponent<ArtPiece>();
            SovietUiStyle.Stretch(piece.rectTransform, 0f, 0f, 0f, 0f);
            piece.raycastTarget = false;
            piece.color = tint;
            piece.Set(definition.material.mainTexture, new[] { new Vector2(-1f, -1f), new Vector2(1f, -1f), new Vector2(-1f, 1f), new Vector2(1f, 1f) },
                new[] { At(0.4f, 0.4f), At(0.62f, 0.4f), At(0.4f, 0.62f), At(0.62f, 0.62f) }, Enumerable.Repeat(new Color32(255, 255, 255, 255), 4).ToArray(), new[] { 0, 2, 1, 1, 2, 3 }, Vector2.one);
        }

        /// <summary>A wall from above with floor in front of it, three times as large as in the hideout.</summary>
        internal static void AddFinish(Transform parent, WallFinish finish, FloorStyle floor, float width)
        {
            const float zoom = 3f;
            parent.gameObject.AddComponent<RectMask2D>();
            // Square, as the picture of the boards keeps its shape.
            var ground = SovietUiStyle.NewRect("Ground", parent);
            SovietUiStyle.TopLeft(ground, 0f, 0f, width, width);
            AddFloor(ground, floor);
            var wall = SovietUiStyle.CreatePanel("Wall", parent, Color.black, false);
            SovietUiStyle.TopLeft(wall.rectTransform, 0f, 0f, width, 26f);
            if (string.IsNullOrEmpty(finish.Image))
                return;
            var image = SovietUiStyle.NewRect("Strip", parent).gameObject.AddComponent<RawImage>();
            SovietUiStyle.TopLeft(image.rectTransform, 0f, 26f, width, finish.Depth * zoom);
            image.raycastTarget = false;
            image.texture = Load(finish.Image);
            image.uvRect = new Rect(0f, 0f, width / zoom / Mathf.Max(16f, finish.Length), 1f);
        }

        /// <summary>One of the mod's own pictures as a square.</summary>
        internal static RawImage AddImage(Transform parent, string file, float x, float y, float size)
        {
            var image = SovietUiStyle.NewRect("Picture", parent).gameObject.AddComponent<RawImage>();
            SovietUiStyle.TopLeft(image.rectTransform, x, y, size, size);
            image.raycastTarget = false;
            image.texture = Load(file);
            return image;
        }

        private const float HideoutPlanCells = 3f;

        private static Texture2D Load(string file)
        {
            if (Floors.TryGetValue(file, out var known) && known != null)
                return known;
            var path = Path.Combine(PluginServices.PluginDirectory, "content", "art", Path.GetFileName(file));
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Repeat, hideFlags = HideFlags.HideAndDontSave };
            if (File.Exists(path))
                texture.LoadImage(File.ReadAllBytes(path));
            return Floors[file] = texture;
        }
    }
}
