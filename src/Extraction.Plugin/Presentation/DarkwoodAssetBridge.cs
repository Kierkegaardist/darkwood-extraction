using System;
using System.Collections.Generic;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.Video;
using UObject = UnityEngine.Object;

namespace DarkwoodExtraction.Plugin.Presentation
{
    /// <summary>
    /// Lazily bridges Darkwood's native tk2d atlases, item icons, skill portraits, animated dialogue
    /// portrait videos, and UI audio clips into the plugin's uGUI surfaces.
    /// </summary>
    internal static class DarkwoodAssetBridge
    {
        private const float HoverCooldownSeconds = 0.04f;
        private const int MaxExtractedDimension = 1024;

        private static readonly Vector4 Border4 = new Vector4(4f, 4f, 4f, 4f);

        private static tk2dSpriteCollectionData _uiSprites;
        private static tk2dSpriteCollectionData _inventorySprites;
        private static tk2dSpriteCollectionData _workbenchSprites;
        private static tk2dSpriteCollectionData _skillIcons;

        private static readonly Dictionary<int, Texture2D> ReadableAtlases = new Dictionary<int, Texture2D>();
        private static readonly Dictionary<string, Sprite> SpriteCache = new Dictionary<string, Sprite>(StringComparer.Ordinal);
        private static readonly HashSet<string> MissingSpriteKeys = new HashSet<string>(StringComparer.Ordinal);
        private static readonly Dictionary<string, Sprite> ItemIconCache = new Dictionary<string, Sprite>(StringComparer.Ordinal);
        private static readonly HashSet<string> MissingItemIconIds = new HashSet<string>(StringComparer.Ordinal);
        private static readonly Dictionary<string, VideoClip> VideoCache = new Dictionary<string, VideoClip>(StringComparer.Ordinal);

        private static float _lastHoverSoundAt = -10f;
        private static int _lastItemDbId;
        private static int _lastInvColId;

        // ---- native UI sprites -----------------------------------------------------------

        internal static Sprite PanelBackground
        {
            get
            {
                return Extract(WorkbenchSprites, "workbench_background", Vector4.zero, true, 2.5f)
                    ?? Extract(UiSprites, "inventory_background", Vector4.zero, true, 2.5f);
            }
        }

        internal static Sprite HeaderBar
        {
            get { return Extract(UiSprites, "itemPopup_upperBar", Border4, true, 1.5f); }
        }

        internal static Sprite DividerLine
        {
            get { return Extract(UiSprites, "itemPopup_line_01", Vector4.zero, true); }
        }

        internal static Sprite SlotEmpty
        {
            get { return Extract(UiSprites, "emptyInv", Border4, true, 1.5f); }
        }

        internal static Sprite SlotFull
        {
            get { return Extract(UiSprites, "fullInv", Border4, true, 1.5f); }
        }

        internal static Sprite SlotSelected
        {
            get { return Extract(UiSprites, "itemSelected", Border4, true, 1.5f); }
        }

        internal static Sprite ButtonDark
        {
            get
            {
                return Extract(UiSprites, "dw_trade_ui_button", Border4, true, 1.5f)
                    ?? Extract(WorkbenchSprites, "workbench_button_2_normal", Border4, true, 1.5f);
            }
        }

        internal static Sprite ButtonCrimson
        {
            get
            {
                return Extract(UiSprites, "dw_trade_ui_button_red", Border4, true, 1.5f)
                    ?? Extract(WorkbenchSprites, "workbench_button_1_active", Border4, true, 1.5f);
            }
        }

        internal static Sprite ButtonDisabled
        {
            get { return Extract(WorkbenchSprites, "workbench_button_2_disabled", Border4, true, 1.5f); }
        }

        internal static Sprite InfoPopupBg
        {
            get { return Extract(UiSprites, "info_popup_background", Vector4.zero, true); }
        }

        private static Sprite _infoPopupBand;

        /// <summary>Only the panel of that picture, without the empty space below it.</summary>
        internal static Sprite InfoPopupBand
        {
            get
            {
                Sprite whole = _infoPopupBand == null ? Extract(UiSprites, "info_popup_background", Vector4.zero, false) : null;
                if (whole != null && whole.rect.width >= 167f && whole.rect.height >= 50f)
                    _infoPopupBand = Sprite.Create(whole.texture, new Rect(whole.rect.x, whole.rect.yMax - 50f, 167f, 46f), new Vector2(0.5f, 0.5f), 100f);
                return _infoPopupBand;
            }
        }

        internal static Sprite InfoKeyIcon
        {
            get { return Extract(UiSprites, "info_popup_key", Vector4.zero, true); }
        }

        internal static Sprite InfoJournalIcon
        {
            get { return Extract(UiSprites, "info_popup_journal", Vector4.zero, true); }
        }

        internal static Sprite MedIcon
        {
            get
            {
                return Extract(UiSprites, "eff_bandages_1", Vector4.zero, true)
                    ?? Extract(UiSprites, "eff_heal_1", Vector4.zero, true);
            }
        }

        internal static Sprite HealthBarEmpty
        {
            get { return Extract(UiSprites, "healthBar_empty", Vector4.zero, true); }
        }

        internal static Sprite HealthBarFull
        {
            get { return Extract(UiSprites, "healthBar_full", Vector4.zero, true); }
        }

        internal static Sprite GenBarEmpty
        {
            get { return Extract(UiSprites, "bar_gen_empty", Vector4.zero, true); }
        }

        internal static Sprite GenBarFull
        {
            get { return Extract(UiSprites, "bar_gen_full", Vector4.zero, true); }
        }

        internal static Sprite ExpBarEmpty
        {
            get { return Extract(UiSprites, "expBar_empty", Vector4.zero, true); }
        }

        internal static Sprite ExpBarFull
        {
            get { return Extract(UiSprites, "expBar_full", Vector4.zero, true); }
        }

        internal static Sprite StaminaBarFull
        {
            get { return Extract(UiSprites, "staminaBar_full", Vector4.zero, true); }
        }

        internal static Sprite SkillFrame
        {
            get { return Extract(SkillIcons, "skill_background", Vector4.zero, true); }
        }

        internal static Sprite SkillChosenOverlay
        {
            get { return Extract(SkillIcons, "skill_chosenOverlay", Vector4.zero, true); }
        }

        // ---- item & perk icons -----------------------------------------------------------

        internal static Sprite GetItemIcon(string typeId)
        {
            if (string.IsNullOrEmpty(typeId))
                return null;

            var db = ItemsDatabase.Instance;
            var col = InventorySprites;
            int dbId = db != null ? db.GetInstanceID() : 0;
            int colId = col != null ? col.GetInstanceID() : 0;
            if (dbId != _lastItemDbId || colId != _lastInvColId)
            {
                if (dbId != 0 && colId != 0)
                {
                    MissingItemIconIds.Clear();
                    _lastItemDbId = dbId;
                    _lastInvColId = colId;
                }
            }

            Sprite cached;
            if (ItemIconCache.TryGetValue(typeId, out cached))
            {
                if (cached != null)
                    return cached;
                ItemIconCache.Remove(typeId);
            }
            if (MissingItemIconIds.Contains(typeId))
                return null;
            if (col == null)
                return null;

            Sprite found = null;
            try
            {
                InvItem def = db != null ? db.getItem(typeId, false) : null;
                if (def != null && !string.IsNullOrEmpty(def.iconType))
                    found = Extract(col, def.iconType, Vector4.zero, true);
                if (found == null)
                    found = Extract(col, typeId, Vector4.zero, true);
                if (found == null && def != null && !string.IsNullOrEmpty(def.useableIcon))
                    found = Extract(col, def.useableIcon, Vector4.zero, true);
            }
            catch (Exception ex)
            {
                PluginServices.Diagnostics?.LogWarning("[DarkwoodAssets] Item icon lookup failed for " + typeId + ": " + ex.Message);
            }

            if (found != null)
                ItemIconCache[typeId] = found;
            else if (db != null && col != null)
                MissingItemIconIds.Add(typeId);
            return found;
        }

        internal static Sprite GetSkillIcon(string spriteName)
        {
            if (string.IsNullOrEmpty(spriteName))
                return null;
            return Extract(SkillIcons, spriteName, Vector4.zero, true)
                ?? Extract(UiSprites, spriteName, Vector4.zero, true);
        }

        internal static Sprite GetPerkIcon(HideoutPerkBranch branch, int rank)
        {
            if (PluginServices.OvenPerks != null)
            {
                foreach (var p in PluginServices.OvenPerks.GetAllPerks())
                {
                    if (p.Branch == branch && p.Rank == rank && !string.IsNullOrEmpty(p.IconSpriteName))
                        return GetSkillIcon(p.IconSpriteName);
                }
            }
            string name = null;
            switch (branch)
            {
                case HideoutPerkBranch.Survivor:
                    name = rank == 1 ? "skill_moreStamina" : rank == 2 ? "skill_moreHealth" : rank == 3 ? "skill_mushroomHealing" : null;
                    break;
                case HideoutPerkBranch.Scavenger:
                    name = rank == 1 ? "skill_inventoryPlus" : rank == 2 ? "skill_navigator" : rank == 3 ? "skill_perception1" : null;
                    break;
                case HideoutPerkBranch.Engineer:
                    name = rank == 1 ? "skill_electrician" : rank == 2 ? "skill_narrowerFOV" : rank == 3 ? "skill_vigilant" : null;
                    break;
            }
            return string.IsNullOrEmpty(name) ? null : GetSkillIcon(name);
        }

        internal static VideoClip LoadPortraitClip(string resourcePath)
        {
            if (string.IsNullOrEmpty(resourcePath))
                return null;
            VideoClip cached;
            if (VideoCache.TryGetValue(resourcePath, out cached) && cached != null)
                return cached;
            try
            {
                var clip = Resources.Load<VideoClip>(resourcePath);
                if (clip != null)
                    VideoCache[resourcePath] = clip;
                return clip;
            }
            catch (Exception ex)
            {
                PluginServices.Diagnostics?.LogWarning("[DarkwoodAssets] Portrait load failed for " + resourcePath + ": " + ex.Message);
                return null;
            }
        }

        // ---- native UI audio -------------------------------------------------------------

        internal static void PlayHover()
        {
            float now = Time.unscaledTime;
            if (now - _lastHoverSoundAt < HoverCooldownSeconds)
                return;
            _lastHoverSoundAt = now;
            PlayUiSound("UI_selectItem", 0.24f);
        }

        internal static void PlayClick()
        {
            PlayUiSound("UI_placeItem", 0.42f);
        }

        internal static void PlayTab()
        {
            PlayUiSound("journal_flipPage", 0.45f);
        }

        internal static void PlayConfirm()
        {
            PlayUiSound("UI_craftItem", 0.50f);
        }

        internal static void PlayCook()
        {
            PlayUiSound("UI_cooking", 0.50f);
        }

        private static void PlayUiSound(string audioId, float volume)
        {
            try
            {
                if (AudioController.DoesInstanceExist() == null)
                    return;
                if (!AudioController.IsValidAudioID(audioId))
                    return;
                AudioController.Play(audioId, volume, 0f, 0f);
            }
            catch (Exception)
            {
                // Audio is purely cosmetic and must never interrupt UI interaction.
            }
        }

        // ---- collection discovery --------------------------------------------------------

        private static tk2dSpriteCollectionData UiSprites
        {
            get
            {
                if (_uiSprites == null)
                {
                    var ic = InventoryController.Instance;
                    _uiSprites = ResolveInst(ic != null ? ic.UISprites : null)
                        ?? ResolveFromPrefab("Prefabs/UI/InvSlot")
                        ?? FindCollection("UISprites");
                }
                return ResolveInst(_uiSprites);
            }
        }

        private static tk2dSpriteCollectionData InventorySprites
        {
            get
            {
                if (_inventorySprites == null)
                {
                    var ic = InventoryController.Instance;
                    _inventorySprites = ResolveInst(ic != null ? ic.invSprites : null)
                        ?? ResolveFromPrefab("Prefabs/UI/InvItem")
                        ?? FindCollection("InventorySprites");
                }
                return ResolveInst(_inventorySprites);
            }
        }

        private static tk2dSpriteCollectionData WorkbenchSprites
        {
            get
            {
                if (_workbenchSprites == null)
                {
                    _workbenchSprites = ResolveFromPrefab("Prefabs/UI/WorkbenchBackground")
                        ?? FindCollection("workbenchSprites");
                }
                return ResolveInst(_workbenchSprites);
            }
        }

        private static tk2dSpriteCollectionData SkillIcons
        {
            get
            {
                if (_skillIcons == null)
                {
                    _skillIcons = ResolveFromPrefab("Prefabs/UI/UISkill")
                        ?? FindCollection("Skills_icons");
                }
                return ResolveInst(_skillIcons);
            }
        }

        private static tk2dSpriteCollectionData ResolveInst(tk2dSpriteCollectionData col)
        {
            if (col == null)
                return null;
            return col.inst != null ? col.inst : col;
        }

        private static tk2dSpriteCollectionData ResolveFromPrefab(string resourcePath)
        {
            try
            {
                var prefab = Resources.Load<GameObject>(resourcePath);
                if (prefab == null)
                    return null;
                var sprite = prefab.GetComponent<tk2dBaseSprite>();
                if (sprite != null && sprite.Collection != null)
                    return ResolveInst(sprite.Collection);
                sprite = prefab.GetComponentInChildren<tk2dBaseSprite>(true);
                return sprite != null ? ResolveInst(sprite.Collection) : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static tk2dSpriteCollectionData FindCollection(string targetName)
        {
            try
            {
                var all = Resources.FindObjectsOfTypeAll<tk2dSpriteCollectionData>();
                foreach (var col in all)
                {
                    if (col == null)
                        continue;
                    if (string.Equals(col.spriteCollectionName, targetName, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(col.name, targetName, StringComparison.OrdinalIgnoreCase))
                    {
                        return ResolveInst(col);
                    }
                }
            }
            catch (Exception)
            {
                // Fallback procedural styles remain active if the collection cannot be discovered.
            }
            return null;
        }

        /// <summary>A picture of the map or the journal, by name, from whichever collection has it.</summary>
        internal static Sprite FindMapSprite(string name)
        {
            Sprite sprite;
            if (MapSprites.TryGetValue(name, out sprite) && sprite != null)
                return sprite;
            // The pictures of the map are not loaded at home.
            if (_mapElement == null)
            {
                _mapElement = Resources.Load("Prefabs/UI/UIMapElement") as GameObject;
                var part = _mapElement != null ? _mapElement.GetComponent<tk2dSprite>() : null;
                var pictures = part != null ? ResolveInst(part.Collection) : null;
                if (pictures != null && !MapCollections.Contains(pictures))
                    MapCollections.Add(pictures);
            }
            // What has been found before comes first: looking through everything takes long.
            for (int i = MapCollections.Count - 1; i >= 0; i--)
            {
                if (MapCollections[i] == null)
                    MapCollections.RemoveAt(i);
                else if (HasSprite(MapCollections[i], name))
                    return MapSprites[name] = ExtractWhole(MapCollections[i], name);
            }
            foreach (var col in Resources.FindObjectsOfTypeAll<tk2dSpriteCollectionData>())
            {
                var inst = ResolveInst(col);
                if (!HasSprite(inst, name))
                    continue;
                if (!MapCollections.Contains(inst))
                    MapCollections.Add(inst);
                return MapSprites[name] = ExtractWhole(inst, name);
            }
            return null;
        }

        /// <summary>Large pictures are cut into tiles that share the atlas with others.</summary>
        private static Sprite ExtractWhole(tk2dSpriteCollectionData inst, string name)
        {
            var def = inst.GetSpriteDefinition(name);
            if (def == null || def.positions == null || def.uvs == null || def.positions.Length <= 4)
                return Extract(inst, name, Vector4.zero, false);
            var source = (def.materialInst ?? def.material)?.mainTexture;
            var atlas = source != null ? GetReadableAtlas(source) : null;
            if (atlas == null)
                return null;
            Vector3 least = def.positions[0], most = least;
            foreach (var corner in def.positions)
            {
                least = Vector3.Min(least, corner);
                most = Vector3.Max(most, corner);
            }

            int width = Mathf.RoundToInt(most.x - least.x), height = Mathf.RoundToInt(most.y - least.y);
            if (width < 1 || height < 1 || width > 4096 || height > 4096)
                return null;
            var from = atlas.GetPixels32();
            var to = new Color32[width * height];
            for (int tile = 0; tile + 3 < def.positions.Length && tile + 3 < def.uvs.Length; tile += 4)
            {
                // The first corner and its two neighbours, whichever way the tile lies in the atlas.
                Vector3 origin = def.positions[tile], across = Vector3.zero, up = Vector3.zero;
                Vector2 start = def.uvs[tile], alongX = Vector2.zero, alongY = Vector2.zero;
                for (int k = 1; k < 4; k++)
                {
                    var way = def.positions[tile + k] - origin;
                    if (Mathf.Abs(way.y) < 0.01f && Mathf.Abs(way.x) > 0.01f)
                    {
                        across = way;
                        alongX = (def.uvs[tile + k] - start) / way.x;
                    }
                    else if (Mathf.Abs(way.x) < 0.01f && Mathf.Abs(way.y) > 0.01f)
                    {
                        up = way;
                        alongY = (def.uvs[tile + k] - start) / way.y;
                    }
                }

                float left = Mathf.Min(origin.x, origin.x + across.x) - least.x, right = Mathf.Max(origin.x, origin.x + across.x) - least.x;
                float bottom = Mathf.Min(origin.y, origin.y + up.y) - least.y, top = Mathf.Max(origin.y, origin.y + up.y) - least.y;
                for (int y = Mathf.Max(0, Mathf.RoundToInt(bottom)); y < Mathf.Min(height, Mathf.RoundToInt(top)); y++)
                {
                    for (int x = Mathf.Max(0, Mathf.RoundToInt(left)); x < Mathf.Min(width, Mathf.RoundToInt(right)); x++)
                    {
                        var at = start + alongX * (x + 0.5f + least.x - origin.x) + alongY * (y + 0.5f + least.y - origin.y);
                        int column = Mathf.Clamp((int)(at.x * atlas.width), 0, atlas.width - 1), row = Mathf.Clamp((int)(at.y * atlas.height), 0, atlas.height - 1);
                        to[y * width + x] = from[row * atlas.width + column];
                    }
                }
            }

            var texture = new Texture2D(width, height, TextureFormat.RGBA32, false) { name = name, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
            texture.SetPixels32(to);
            texture.Apply(false, false);
            var sprite = Sprite.Create(texture, new Rect(0f, 0f, width, height), new Vector2(0.5f, 0.5f), 100f);
            sprite.hideFlags = HideFlags.HideAndDontSave;
            return sprite;
        }

        private static GameObject _mapElement;
        private static readonly Dictionary<string, Sprite> MapSprites = new Dictionary<string, Sprite>(StringComparer.Ordinal);
        private static readonly List<tk2dSpriteCollectionData> MapCollections = new List<tk2dSpriteCollectionData>();

        private static bool HasSprite(tk2dSpriteCollectionData inst, string name)
        {
            return inst != null && inst.spriteDefinitions != null && Array.Exists(inst.spriteDefinitions, one => one != null && one.name == name);
        }

        /// <summary>The picture of an item with hard pixels, to be enlarged by whole steps.</summary>
        internal static Sprite GetItemPixels(string typeId)
        {
            if (string.IsNullOrEmpty(typeId))
                return null;
            Sprite part = Darkwood.Inventory.WeaponPartArt.SpriteOf(typeId, new string[0]);
            if (part != null)
                return part;
            InvItem def = ItemsDatabase.Instance != null ? ItemsDatabase.Instance.getItem(typeId, false) : null;
            Sprite found = def != null && !string.IsNullOrEmpty(def.iconType) ? Extract(InventorySprites, def.iconType, Vector4.zero, false) : null;
            found = found ?? Extract(InventorySprites, typeId, Vector4.zero, false);
            return found ?? (def != null && !string.IsNullOrEmpty(def.useableIcon) ? Extract(InventorySprites, def.useableIcon, Vector4.zero, false) : null);
        }

        /// <summary>One pixel of a button of the main menu, as the player sees it, from the top left. Clear without that picture.</summary>
        internal static Color MenuPixel(string name, int column, int row)
        {
            if (_menuButtons == null)
                _menuButtons = Resources.Load("MainMenuButtonsEN", typeof(tk2dSpriteCollectionData)) as tk2dSpriteCollectionData;
            var inst = ResolveInst(_menuButtons);
            var def = inst != null ? inst.GetSpriteDefinition(name) : null;
            var texture = def != null && def.Valid ? (def.materialInst ?? def.material)?.mainTexture : null;
            var atlas = texture != null ? GetReadableAtlas(texture) : null;
            if (atlas == null)
                return Color.clear;
            var middle = (def.positions[0] + def.positions[1] + def.positions[2] + def.positions[3]) * 0.25f;
            Vector2 low = Vector2.zero, right = Vector2.zero, high = Vector2.zero;
            for (int i = 0; i < 4; i++)
            {
                bool isRight = def.positions[i].x > middle.x, isHigh = def.positions[i].y > middle.y;
                if (!isRight && !isHigh)
                    low = def.uvs[i];
                else if (isRight && !isHigh)
                    right = def.uvs[i];
                else if (!isRight)
                    high = def.uvs[i];
            }
            var size = new Vector2(atlas.width, atlas.height);
            float width = Vector2.Scale(right - low, size).magnitude, height = Vector2.Scale(high - low, size).magnitude;
            var at = low + (right - low) * ((column + 0.5f) / width) + (high - low) * (1f - (row + 0.5f) / height);
            return atlas.GetPixel(Mathf.FloorToInt(at.x * atlas.width), Mathf.FloorToInt(at.y * atlas.height));
        }

        private static tk2dSpriteCollectionData _menuButtons;

        // ---- tk2d atlas extraction -------------------------------------------------------

        private static Sprite Extract(tk2dSpriteCollectionData col, string spriteName, Vector4 border, bool bilinear, float insetTexels = 0.5f)
        {
            if (col == null || string.IsNullOrEmpty(spriteName))
                return null;
            var inst = ResolveInst(col);
            if (inst == null)
                return null;

            string key = inst.GetInstanceID() + "|" + spriteName + "|" + border.x + "," + border.y + "," + border.z + "," + border.w + "|" + (bilinear ? "B" : "P") + "|" + insetTexels;
            Sprite cached;
            if (SpriteCache.TryGetValue(key, out cached))
            {
                if (cached != null)
                    return cached;
                SpriteCache.Remove(key);
            }
            if (MissingSpriteKeys.Contains(key))
                return null;

            try
            {
                var def = inst.GetSpriteDefinition(spriteName);
                if (def == null || !def.Valid || def.positions == null || def.positions.Length < 4 || def.uvs == null || def.uvs.Length < 4)
                {
                    MissingSpriteKeys.Add(key);
                    return null;
                }

                Material mat = def.materialInst ?? def.material;
                if (mat == null && inst.materials != null && def.materialId >= 0 && def.materialId < inst.materials.Length)
                    mat = inst.materials[def.materialId];
                if (mat == null)
                    mat = inst.material;

                Texture srcTex = mat != null ? mat.mainTexture : null;
                if (srcTex == null && inst.textures != null && def.materialId >= 0 && def.materialId < inst.textures.Length)
                    srcTex = inst.textures[def.materialId];
                if (srcTex == null)
                {
                    MissingSpriteKeys.Add(key);
                    return null;
                }

                var atlas = GetReadableAtlas(srcTex);
                if (atlas == null)
                {
                    MissingSpriteKeys.Add(key);
                    return null;
                }

                // Map the 4 quad corners in local sprite space to BL/BR/TL/TR so FlipMode rotations un-rotate cleanly.
                float midX = 0f;
                float midY = 0f;
                for (int i = 0; i < 4; i++)
                {
                    midX += def.positions[i].x;
                    midY += def.positions[i].y;
                }
                midX *= 0.25f;
                midY *= 0.25f;

                int iBl = -1, iBr = -1, iTl = -1, iTr = -1;
                for (int i = 0; i < 4; i++)
                {
                    bool right = def.positions[i].x >= midX;
                    bool top = def.positions[i].y >= midY;
                    if (!right && !top) iBl = i;
                    else if (right && !top) iBr = i;
                    else if (!right && top) iTl = i;
                    else iTr = i;
                }
                if (iBl < 0 || iBr < 0 || iTl < 0 || iTr < 0)
                {
                    iBl = 0;
                    iBr = 1;
                    iTl = 2;
                    iTr = 3;
                }

                Vector2 uvBl = def.uvs[iBl];
                Vector2 uvBr = def.uvs[iBr];
                Vector2 uvTl = def.uvs[iTl];
                Vector2 uvTr = def.uvs[iTr];

                int atlasW = atlas.width;
                int atlasH = atlas.height;
                float widthPx = new Vector2((uvBr.x - uvBl.x) * atlasW, (uvBr.y - uvBl.y) * atlasH).magnitude;
                float heightPx = new Vector2((uvTl.x - uvBl.x) * atlasW, (uvTl.y - uvBl.y) * atlasH).magnitude;
                int dstW = Mathf.Clamp(Mathf.RoundToInt(widthPx), 1, MaxExtractedDimension);
                int dstH = Mathf.Clamp(Mathf.RoundToInt(heightPx), 1, MaxExtractedDimension);

                float minU = Mathf.Min(Mathf.Min(uvBl.x, uvBr.x), Mathf.Min(uvTl.x, uvTr.x));
                float maxU = Mathf.Max(Mathf.Max(uvBl.x, uvBr.x), Mathf.Max(uvTl.x, uvTr.x));
                float minV = Mathf.Min(Mathf.Min(uvBl.y, uvBr.y), Mathf.Min(uvTl.y, uvTr.y));
                float maxV = Mathf.Max(Mathf.Max(uvBl.y, uvBr.y), Mathf.Max(uvTl.y, uvTr.y));

                float insetU = insetTexels / atlasW;
                float insetV = insetTexels / atlasH;
                if (maxU - minU > 2f * insetU)
                {
                    minU += insetU;
                    maxU -= insetU;
                }
                if (maxV - minV > 2f * insetV)
                {
                    minV += insetV;
                    maxV -= insetV;
                }

                bool premul = inst.premultipliedAlpha;
                var pixels = new Color32[dstW * dstH];
                for (int py = 0; py < dstH; py++)
                {
                    float ny = (py + 0.5f) / dstH;
                    for (int px = 0; px < dstW; px++)
                    {
                        float nx = (px + 0.5f) / dstW;
                        Vector2 bottom = Vector2.Lerp(uvBl, uvBr, nx);
                        Vector2 top = Vector2.Lerp(uvTl, uvTr, nx);
                        Vector2 uv = Vector2.Lerp(bottom, top, ny);
                        float u = Mathf.Clamp(uv.x, minU, maxU);
                        float v = Mathf.Clamp(uv.y, minV, maxV);
                        // GetPixelBilinear mixes in the next pixel, at the edge that of another picture.
                        Color c = bilinear ? atlas.GetPixelBilinear(u, v) : atlas.GetPixel(Mathf.FloorToInt(u * atlasW), Mathf.FloorToInt(v * atlasH));
                        if (premul && c.a > 0.004f)
                        {
                            c.r = Mathf.Clamp01(c.r / c.a);
                            c.g = Mathf.Clamp01(c.g / c.a);
                            c.b = Mathf.Clamp01(c.b / c.a);
                        }
                        pixels[py * dstW + px] = c;
                    }
                }

                var tex = new Texture2D(dstW, dstH, TextureFormat.RGBA32, false);
                tex.SetPixels32(pixels);
                tex.Apply(false, true);
                tex.wrapMode = TextureWrapMode.Clamp;
                tex.filterMode = bilinear ? FilterMode.Bilinear : FilterMode.Point;
                tex.hideFlags = HideFlags.HideAndDontSave;

                Vector4 clampedBorder = new Vector4(
                    Mathf.Clamp(border.x, 0f, Mathf.Max(0f, dstW * 0.45f)),
                    Mathf.Clamp(border.y, 0f, Mathf.Max(0f, dstH * 0.45f)),
                    Mathf.Clamp(border.z, 0f, Mathf.Max(0f, dstW * 0.45f)),
                    Mathf.Clamp(border.w, 0f, Mathf.Max(0f, dstH * 0.45f)));

                var sprite = Sprite.Create(
                    tex,
                    new Rect(0f, 0f, dstW, dstH),
                    new Vector2(0.5f, 0.5f),
                    100f,
                    0,
                    SpriteMeshType.FullRect,
                    clampedBorder);
                sprite.hideFlags = HideFlags.HideAndDontSave;
                SpriteCache[key] = sprite;
                return sprite;
            }
            catch (Exception ex)
            {
                MissingSpriteKeys.Add(key);
                PluginServices.Diagnostics?.LogWarning("[DarkwoodAssets] Extracting " + spriteName + " failed: " + ex.Message);
                return null;
            }
        }

        internal static Texture2D GetReadableAtlas(Texture srcTex)
        {
            int id = srcTex.GetInstanceID();
            Texture2D cached;
            if (ReadableAtlases.TryGetValue(id, out cached) && cached != null)
                return cached;

            int w = srcTex.width;
            int h = srcTex.height;
            if (w <= 0 || h <= 0)
                return null;

            RenderTexture prev = RenderTexture.active;
            RenderTexture rt = null;
            try
            {
                rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                Graphics.Blit(srcTex, rt);
                RenderTexture.active = rt;
                var copy = new Texture2D(w, h, TextureFormat.RGBA32, false);
                copy.ReadPixels(new Rect(0f, 0f, w, h), 0, 0);
                copy.Apply(false, false);
                copy.wrapMode = TextureWrapMode.Clamp;
                copy.hideFlags = HideFlags.HideAndDontSave;
                ReadableAtlases[id] = copy;
                return copy;
            }
            catch (Exception ex)
            {
                PluginServices.Diagnostics?.LogWarning("[DarkwoodAssets] Failed to read atlas " + srcTex.name + ": " + ex.Message);
                return null;
            }
            finally
            {
                RenderTexture.active = prev;
                if (rt != null)
                    RenderTexture.ReleaseTemporary(rt);
            }
        }
    }

    /// <summary>
    /// Framed looping B&amp;W film-noir portrait rendered from Darkwood's native DialoguePortraits VideoClips.
    /// </summary>
    internal sealed class DarkwoodPortraitView : MonoBehaviour
    {
        private static readonly Color VoidColor = new Color(0.039f, 0.039f, 0.043f, 1f);

        private VideoPlayer _player;
        private RawImage _rawImage;
        private RenderTexture _rt;
        private string _currentPath;

        internal static DarkwoodPortraitView Create(Transform parent, string name, float x, float y, float width, float height, bool framed = true)
        {
            float inset = framed ? 2f : 0f;
            var container = SovietUiStyle.CreatePanel(name, parent, new Color(0.039f, 0.039f, 0.043f, 1f), false);
            SovietUiStyle.TopLeft(container.rectTransform, x, y, width, height);

            var rawRect = SovietUiStyle.NewRect("Video", container.transform);
            SovietUiStyle.Stretch(rawRect, inset, inset, inset, inset);
            var rawImage = rawRect.gameObject.AddComponent<RawImage>();
            rawImage.color = Color.white;
            rawImage.raycastTarget = false;
            rawImage.enabled = false;

            var vignette = SovietUiStyle.CreatePanel("Vignette", container.transform, new Color(1f, 1f, 1f, 0.65f), false);
            vignette.sprite = SovietUiStyle.GrimeSprite;
            SovietUiStyle.Stretch(vignette.rectTransform, inset, inset, inset, inset);

            if (framed)
            {
                var inner = SovietUiStyle.CreateFrame("InnerHairline", container.transform, SovietUiStyle.Alpha(SovietUiStyle.BorderMid, 0.65f));
                SovietUiStyle.Stretch(inner.rectTransform, 1f, 1f, 1f, 1f);
                SovietUiStyle.CreateFrame("OuterRule", container.transform, SovietUiStyle.BorderDim);
            }

            var view = container.gameObject.AddComponent<DarkwoodPortraitView>();
            view._rawImage = rawImage;
            var player = container.gameObject.AddComponent<VideoPlayer>();
            player.playOnAwake = false;
            player.isLooping = true;
            player.audioOutputMode = VideoAudioOutputMode.None;
            player.renderMode = VideoRenderMode.RenderTexture;
            player.aspectRatio = VideoAspectRatio.FitOutside;
            player.skipOnDrop = true;
            player.waitForFirstFrame = true;
            view._player = player;
            return view;
        }

        internal void ShowPortrait(string clipResourcePath)
        {
            if (_player == null || _rawImage == null)
                return;
            if (string.IsNullOrEmpty(clipResourcePath))
            {
                StopPortrait();
                return;
            }
            if (string.Equals(_currentPath, clipResourcePath, StringComparison.Ordinal) && _player.isPlaying)
                return;

            try
            {
                EnsureRenderTexture();
                bool switching = !string.Equals(_currentPath, clipResourcePath, StringComparison.Ordinal);
                _currentPath = clipResourcePath;

                var clip = DarkwoodAssetBridge.LoadPortraitClip(clipResourcePath);
                if (clip == null)
                {
                    _rawImage.enabled = false;
                    if (_player.isPlaying)
                        _player.Stop();
                    return;
                }

                if (switching)
                {
                    _player.Stop();
                    ClearRenderTexture();
                }

                _player.clip = clip;
                _player.targetTexture = _rt;
                _rawImage.texture = _rt;
                _rawImage.enabled = true;
                _player.Play();
            }
            catch (Exception ex)
            {
                _rawImage.enabled = false;
                PluginServices.Diagnostics?.LogWarning("[DarkwoodPortrait] Playing " + clipResourcePath + " failed: " + ex.Message);
            }
        }

        internal void StopPortrait()
        {
            _currentPath = null;
            try
            {
                if (_player != null && _player.isPlaying)
                    _player.Stop();
            }
            catch (Exception)
            {
                // Ignore teardown failures while closing a panel.
            }
        }

        private void EnsureRenderTexture()
        {
            if (_rt != null && _rt.IsCreated())
                return;
            if (_rt != null)
            {
                _rt.Release();
                UObject.Destroy(_rt);
            }
            _rt = new RenderTexture(256, 192, 0, RenderTextureFormat.ARGB32);
            _rt.hideFlags = HideFlags.HideAndDontSave;
            _rt.Create();
            ClearRenderTexture();
        }

        private void ClearRenderTexture()
        {
            if (_rt == null)
                return;
            RenderTexture prev = RenderTexture.active;
            try
            {
                RenderTexture.active = _rt;
                GL.Clear(false, true, VoidColor);
            }
            finally
            {
                RenderTexture.active = prev;
            }
        }

        private void OnDestroy()
        {
            try
            {
                if (_player != null)
                {
                    _player.Stop();
                    _player.targetTexture = null;
                }
            }
            catch (Exception)
            {
                // Safe teardown on scene/app exit.
            }
            if (_rt != null)
            {
                _rt.Release();
                UObject.Destroy(_rt);
                _rt = null;
            }
        }
    }
}
