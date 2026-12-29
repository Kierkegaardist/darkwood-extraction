using System;
using System.Collections.Generic;
using System.IO;
using DarkwoodExtraction.Plugin.Runtime;
using Newtonsoft.Json;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Character = global::Character;

    /// <summary>
    /// Sets a boss apart from the ordinary creature whose body he has: one thing on him and a little size
    /// (content/boss_looks.json). Bosses that Darkwood drew itself are not in there and stay as they are.
    /// </summary>
    internal sealed class BossLook : MonoBehaviour
    {
        internal sealed class Look
        {
            public string Prefab;
            public float Scale = 1f;
            /// <summary>Of his own pictures.</summary>
            public float[] Tint;
            public string File;
            /// <summary>Instead of a file: the player's own hat in this color, out of the installed game.</summary>
            public float[] Hat;
            /// <summary>The pixel of the thing that lies on the spot, from the upper left.</summary>
            public float[] Pivot;
            /// <summary>It lies beneath him.</summary>
            public bool Under;
            /// <summary>By picture of him: x to the right, y down, degrees clockwise, width and height.</summary>
            public Dictionary<string, float[]> Poses = new Dictionary<string, float[]>();

            internal Texture2D Picture;
        }

        private const float Lift = 0.2f;
        private static Dictionary<string, Look> _looks;

        private Look _look;
        private tk2dBaseSprite _sprite;
        private Renderer _body;
        private GameObject _holder;
        private MeshRenderer _renderer;
        private Mesh _mesh;

        internal static void Apply(Character boss, string prefab)
        {
            try
            {
                if (_looks == null)
                    _looks = JsonConvert.DeserializeObject<Dictionary<string, Look>>(File.ReadAllText(Path.Combine(PluginServices.PluginDirectory, "content", "boss_looks.json")));
                foreach (Look look in _looks.Values)
                {
                    if (look.Prefab != prefab)
                        continue;
                    boss.gameObject.AddComponent<BossLook>().Wear(look);
                    return;
                }
            }
            catch (Exception ex)
            {
                _looks = _looks ?? new Dictionary<string, Look>();
                PluginServices.Diagnostics?.LogWarning("Encounters: the look of " + prefab + " failed: " + ex.Message);
            }
        }

        private void Wear(Look look)
        {
            _look = look;
            _sprite = GetComponent<tk2dBaseSprite>();
            _body = GetComponent<Renderer>();
            foreach (tk2dBaseSprite sprite in GetComponentsInChildren<tk2dBaseSprite>(true))
                sprite.color = new Color(look.Tint[0], look.Tint[1], look.Tint[2], sprite.color.a);
            transform.localScale *= look.Scale;
            if (look.Hat != null)
            {
                Color color = new Color(look.Hat[0], look.Hat[1], look.Hat[2]);
                DyedCoat.PutHat(this, color);
                // His armed pictures have the hat on them. The others, dying among them, get it laid on.
                Vector2 pivot;
                if (look.Picture == null)
                {
                    look.Picture = MenArt.HatOf(color, out pivot);
                    look.Pivot = new[] { pivot.x, pivot.y };
                }

                if (look.Picture == null)
                    return;
            }

            Attach();
            _sprite.SpriteChanged += Follow;
            Follow(_sprite);
        }

        private void OnDestroy()
        {
            if (_sprite != null)
                _sprite.SpriteChanged -= Follow;
            if (_mesh != null)
                Destroy(_mesh);
            if (_renderer != null)
                Destroy(_renderer.sharedMaterial);
        }

        private void LateUpdate()
        {
            if (_renderer != null && _sprite != null)
                Follow(_sprite);
        }

        private void Follow(tk2dBaseSprite sprite)
        {
            tk2dSpriteDefinition picture = sprite.CurrentSprite;
            float[] pose = null;
            if (picture != null && !MenArt.Owns(sprite.Collection))
                _look.Poses.TryGetValue(picture.name, out pose);
            bool seen = pose != null && _body.enabled;
            if (_renderer.enabled != seen)
                _renderer.enabled = seen;
            if (!seen)
                return;
            Vector3 scale = sprite.scale;
            Transform place = _holder.transform;
            place.localPosition = new Vector3(pose[0] * scale.x, -pose[1] * scale.y, _look.Under ? Lift : -Lift);
            place.localRotation = Quaternion.Euler(0f, 0f, -pose[2]);
            place.localScale = new Vector3(pose[3] * scale.x, pose[4] * scale.y, 1f);
            _renderer.sortingOrder = _body.sortingOrder;
        }

        private void Attach()
        {
            if (_look.Picture == null)
            {
                _look.Picture = new Texture2D(2, 2, TextureFormat.RGBA32, false)
                {
                    name = "ExtractionBossPart", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave
                };
                _look.Picture.LoadImage(File.ReadAllBytes(Path.Combine(PluginServices.PluginDirectory, "content", "art", _look.File)));
            }

            _holder = new GameObject("ExtractionBossPart") { layer = gameObject.layer };
            _holder.transform.SetParent(transform, false);
            float left = -_look.Pivot[0], top = _look.Pivot[1], right = left + _look.Picture.width, low = top - _look.Picture.height;
            _mesh = new Mesh
            {
                name = "ExtractionBossPart", hideFlags = HideFlags.HideAndDontSave,
                vertices = new[] { new Vector3(left, low), new Vector3(right, low), new Vector3(left, top), new Vector3(right, top) },
                uv = new[] { new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f) },
                colors = new[] { Color.white, Color.white, Color.white, Color.white },
                triangles = new[] { 0, 3, 1, 2, 3, 0 }
            };
            _mesh.RecalculateBounds();
            _holder.AddComponent<MeshFilter>().sharedMesh = _mesh;
            _renderer = _holder.AddComponent<MeshRenderer>();
            // The same material, so the dark and the edge of the player's view hide it like the rest of him.
            _renderer.sharedMaterial = new Material(_body.sharedMaterial) { mainTexture = _look.Picture, hideFlags = HideFlags.HideAndDontSave };
            _renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        }
    }
}
