using System;
using System.Collections.Generic;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Character = global::Character;

    /// <summary>
    /// The game's own wheelbarrow, with sacks on it while there is a load. Pushed by one man, or parked on the ground.
    /// Drawn with his material, so it is hidden whenever a man in its place would be.
    /// </summary>
    internal sealed class HaulBarrow : MonoBehaviour
    {
        private const string BarrowPrefab = "Prefabs/Objects/barrow_03";
        private const string SackPrefab = "Prefabs/Loot_Containers/sack_01";
        private const float Size = 0.85f;
        /// <summary>From the man's middle to the barrow's, so that the grips are in his hands.</summary>
        private const float Ahead = 66f;
        /// <summary>He lies flat in the world: his y points forward and his z down. Below his arms.</summary>
        private const float Below = 1f;

        private readonly List<Mesh> _meshes = new List<Mesh>();
        private readonly List<Renderer> _renderers = new List<Renderer>();
        private readonly List<GameObject> _sacks = new List<GameObject>();
        private Renderer _owner;

        public bool IsParked
        {
            get { return transform.parent == null; }
        }

        /// <summary>Where a man stands to take the grips.</summary>
        public Vector3 GripPosition
        {
            get { return transform.position - transform.up * Ahead; }
        }

        public float Yaw
        {
            get { return Mathf.Atan2(transform.up.x, transform.up.z) * Mathf.Rad2Deg; }
        }

        /// <summary>Null when it fails; the load is then carried without anything to see.</summary>
        public static HaulBarrow Create(Character character)
        {
            GameObject holder = null;
            try
            {
                Renderer owner = character.GetComponent<Renderer>();
                tk2dBaseSprite barrow = SpriteOf(BarrowPrefab);
                tk2dBaseSprite sack = SpriteOf(SackPrefab);
                if (owner == null || barrow == null || sack == null)
                {
                    PluginServices.Diagnostics?.LogWarning("Haulers: no art for the barrow.");
                    return null;
                }

                holder = new GameObject("ExtractionHaulBarrow") { layer = character.gameObject.layer };
                HaulBarrow result = holder.AddComponent<HaulBarrow>();
                result._owner = owner;
                // The picture has its wheel on the right.
                result.Draw(barrow, barrow.CurrentSprite, 90f, Size, Vector3.zero);
                result._sacks.Add(result.Draw(sack, sack.Collection.inst.GetSpriteDefinition("sack_01a"), 20f, 0.72f, new Vector3(-2f, 28f, -0.2f)));
                result._sacks.Add(result.Draw(sack, sack.Collection.inst.GetSpriteDefinition("sack_01b"), 75f, 0.68f, new Vector3(2f, 6f, -0.4f)));
                result.Take(character);
                return result;
            }
            catch (Exception ex)
            {
                PluginServices.Diagnostics?.LogWarning("Haulers: the barrow failed: " + ex.Message);
                if (holder != null)
                    Destroy(holder);
                return null;
            }
        }

        public void ShowLoad(bool loaded)
        {
            foreach (GameObject sack in _sacks)
                sack.SetActive(loaded);
        }

        public void Take(Character character)
        {
            transform.SetParent(character.transform, false);
            transform.localPosition = new Vector3(0f, Ahead, Below);
            transform.localRotation = Quaternion.identity;
            _owner = character.GetComponent<Renderer>();
        }

        public void Park()
        {
            transform.SetParent(null, true);
            foreach (Renderer part in _renderers)
                part.enabled = true;
        }

        private static tk2dBaseSprite SpriteOf(string prefabPath)
        {
            GameObject prefab = Resources.Load<GameObject>(prefabPath);
            return prefab != null ? prefab.GetComponentInChildren<tk2dBaseSprite>(true) : null;
        }

        private GameObject Draw(tk2dBaseSprite sprite, tk2dSpriteDefinition picture, float turn, float size, Vector3 offset)
        {
            Quaternion rotation = Quaternion.Euler(0f, 0f, turn);
            Vector3[] corners = new Vector3[picture.positions.Length];
            Color32[] colors = new Color32[corners.Length];
            Vector3[] normals = new Vector3[corners.Length];
            for (int i = 0; i < corners.Length; i++)
            {
                corners[i] = rotation * Vector3.Scale(picture.positions[i], sprite.scale) * size;
                colors[i] = new Color32(255, 255, 255, 255);
                normals[i] = Vector3.back;
            }

            Mesh mesh = new Mesh { name = "ExtractionHaulBarrow", vertices = corners, normals = normals, uv = picture.uvs, colors32 = colors, triangles = picture.indices };
            mesh.RecalculateBounds();
            _meshes.Add(mesh);

            GameObject part = new GameObject(picture.name) { layer = gameObject.layer };
            part.transform.SetParent(transform, false);
            part.transform.localPosition = offset;
            part.AddComponent<MeshFilter>().sharedMesh = mesh;
            MeshRenderer renderer = part.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = _owner.sharedMaterial;
            renderer.sortingLayerID = _owner.sortingLayerID;
            renderer.sortingOrder = _owner.sortingOrder;
            MaterialPropertyBlock block = new MaterialPropertyBlock();
            block.SetTexture("_MainTex", (picture.materialInst != null ? picture.materialInst : picture.material).mainTexture);
            renderer.SetPropertyBlock(block);
            _renderers.Add(renderer);
            return part;
        }

        private void LateUpdate()
        {
            if (IsParked || _owner == null)
                return;
            foreach (Renderer part in _renderers)
            {
                if (part.enabled != _owner.enabled)
                    part.enabled = _owner.enabled;
            }
        }

        private void OnDestroy()
        {
            foreach (Mesh mesh in _meshes)
                Destroy(mesh);
        }
    }
}
