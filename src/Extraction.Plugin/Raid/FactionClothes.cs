using System;
using System.Collections.Generic;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Runtime;
using DarkwoodExtraction.Plugin.Presentation;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    /// <summary>
    /// Dresses faction members: a copy of the model's sprite sheet with the faction's color on the clothes only.
    /// Each villager model keeps all its pictures on one sheet, so swapping the renderer's texture is enough.
    /// </summary>
    internal static class FactionClothes
    {
        /// <summary>The only model without a coat. One of the player's men can put another on with a gun.</summary>
        private const string BareArmedSprites = "VillagerPitchfork";

        private static readonly int MainTexture = Shader.PropertyToID("_MainTex");
        // Few and small: one per model and faction met. Kept for the session.
        private static readonly Dictionary<string, Texture2D> Sheets = new Dictionary<string, Texture2D>();
        private static readonly Dictionary<int, byte[]> Cloth = new Dictionary<int, byte[]>();

        public static void Dress(Component character, string factionId, Color color)
        {
            try
            {
                Renderer renderer = character.GetComponent<Renderer>();
                Material material = renderer != null ? renderer.sharedMaterial : null;
                Texture source = material != null ? material.mainTexture : null;
                if (source == null)
                {
                    PluginServices.Diagnostics?.LogWarning("Encounters: '" + character.name + "' has no sprite sheet to dye.");
                    return;
                }

                tk2dBaseSprite sprite = character.GetComponent<tk2dBaseSprite>();
                bool bareArms = sprite != null && sprite.Collection != null && sprite.Collection.name.StartsWith(BareArmedSprites, StringComparison.OrdinalIgnoreCase);
                Texture2D sheet = SheetFor(source, factionId, color, bareArms);
                if (sheet == null)
                    return;

                MaterialPropertyBlock block = new MaterialPropertyBlock();
                renderer.GetPropertyBlock(block);
                block.SetTexture(MainTexture, sheet);
                renderer.SetPropertyBlock(block);
            }
            catch (Exception ex)
            {
                // Only looks: he stays in his own clothes.
                PluginServices.Diagnostics?.LogWarning("Encounters: dressing '" + character.name + "' failed: " + ex.Message);
            }
        }

        private static Texture2D SheetFor(Texture source, string factionId, Color color, bool bareArms)
        {
            string key = source.GetInstanceID() + "/" + factionId;
            Texture2D sheet;
            if (Sheets.TryGetValue(key, out sheet) && sheet != null)
                return sheet;

            Texture2D readable = DarkwoodAssetBridge.GetReadableAtlas(source);
            if (readable == null)
                return null;

            byte[] pixels = readable.GetRawTextureData();
            byte[] cloth;
            if (!Cloth.TryGetValue(source.GetInstanceID(), out cloth))
                Cloth[source.GetInstanceID()] = cloth = ClothTint.FindCloth(pixels, readable.width, readable.height, bareArms);

            sheet = new Texture2D(readable.width, readable.height, TextureFormat.RGBA32, false)
            {
                name = "ExtractionFactionClothes",
                filterMode = source.filterMode,
                wrapMode = source.wrapMode,
                hideFlags = HideFlags.HideAndDontSave
            };
            sheet.LoadRawTextureData(ClothTint.Paint(pixels, cloth, color.r, color.g, color.b, bareArms));
            sheet.Apply(false, true);
            Sheets[key] = sheet;
            return sheet;
        }
    }
}
