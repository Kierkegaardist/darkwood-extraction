using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Hideout;
using DarkwoodExtraction.Plugin.Runtime;
using HarmonyLib;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Darkwood.Inventory
{
    using Inventory = global::Inventory;

    /// <summary>The small calibre round, which the game only has in magazines. Made from its medium calibre round.</summary>
    internal static class SmallRound
    {
        internal const string TypeId = "ammo_single_smallCal";
        internal const string Name = "Small caliber bullet";
        private const string Like = "ammo_single_mediumCal";
        private const int Stack = 20;
        private const int Value = 10;
        /// <summary>The same picture as the medium one, but smaller and in brass.</summary>
        internal const float IconScale = 0.7f;
        internal static readonly Color IconColor = new Color(0.92f, 0.79f, 0.55f, 1f);

        private static InvItem _template;

        internal static void Register(ItemsDatabase database)
        {
            if (database.itemsDict.TryGetValue(Like, out var path) && !database.itemsDict.ContainsKey(TypeId))
                database.itemsDict.Add(TypeId, path);
        }

        internal static InvItem Get(ItemsDatabase database, bool instantiate)
        {
            if (_template == null)
            {
                var copy = UnityEngine.Object.Instantiate(database.getItem(Like, false).gameObject);
                copy.name = TypeId;
                copy.SetActive(false);
                UnityEngine.Object.DontDestroyOnLoad(copy);
                _template = copy.GetComponent<InvItem>();
                _template.type = TypeId;
                _template.maxAmount = Stack;
                _template.value = Value;
            }
            if (!instantiate)
                return _template;
            var item = UnityEngine.Object.Instantiate(_template.gameObject);
            item.SetActive(true);
            return item.GetComponent<InvItem>();
        }

        internal static void Draw(UIInvItem icon, InvItemClass item)
        {
            if (icon.sprite == null || InvItemClass.isNull(item) || item.type != TypeId)
                return;
            if (icon.GetComponent<SmallRoundIcon>() == null)
            {
                icon.gameObject.AddComponent<SmallRoundIcon>();
                icon.sprite.scale = Vector3.Scale(icon.sprite.scale, new Vector3(IconScale, IconScale, 1f));
            }
            if (icon.sprite.color == Color.white)
                icon.sprite.color = IconColor;
        }
    }

    [HarmonyPatch(typeof(ItemsDatabase), "populateDict", new Type[0])]
    internal static class SmallRoundRegisterPatch
    {
        private static void Postfix(ItemsDatabase __instance)
        {
            SmallRound.Register(__instance);
        }
    }

    [HarmonyPatch(typeof(ItemsDatabase), "getItem", new[] { typeof(string), typeof(bool) })]
    internal static class SmallRoundGetPatch
    {
        private static bool Prefix(ItemsDatabase __instance, string type, bool instantiate, ref InvItem __result)
        {
            if (type != SmallRound.TypeId)
                return true;
            __result = SmallRound.Get(__instance, instantiate);
            return false;
        }
    }

    /// <summary>Marks an icon that is already scaled down.</summary>
    internal sealed class SmallRoundIcon : MonoBehaviour
    {
    }

    [HarmonyPatch(typeof(UIInvItem), "refresh", new[] { typeof(InvItemClass) })]
    internal static class SmallRoundIconPatch
    {
        private static void Postfix(UIInvItem __instance, InvItemClass item)
        {
            SmallRound.Draw(__instance, item);
        }
    }

    /// <summary>Loose rounds in live inventories.</summary>
    internal static class LiveAmmo
    {
        internal static ItemCatalogEntry Magazine(string typeId)
        {
            return PluginServices.IsInExtractionMode ? AmmoPolicy.FindMagazine(PluginServices.Catalog, typeId) : null;
        }

        internal static int Carried(string typeId)
        {
            return Player.Instance.Inventory.getAllItemsInPlayer(typeId).Sum(item => item.amount);
        }

        /// <summary>Takes rounds from the player, loose ones first. What is left of an opened magazine stays with the player.</summary>
        internal static int Draw(ItemCatalogEntry magazine, int wanted)
        {
            var player = Player.Instance;
            var draw = AmmoPolicy.Take(wanted, Carried(magazine.LooseTypeId), Carried(magazine.TypeId), magazine.MagazineRounds);
            if (draw.Loose > 0)
                player.Inventory.removeItemAmountFromPlayer(magazine.LooseTypeId, draw.Loose, false);
            InvItemClass opened = null;
            for (var i = 0; i < draw.Magazines; i++)
            {
                opened = player.Inventory.getItemInPlayer(magazine.TypeId);
                opened.removeAmount(1);
            }
            if (draw.Left > 0)
                Return(magazine.LooseTypeId, draw.Left, ProvenanceTracker.IssuedKit(opened));
            return draw.Rounds;
        }

        /// <summary>To the player, or on the ground.</summary>
        internal static void Return(string typeId, int rounds, string kit)
        {
            var player = Player.Instance;
            rounds = Put(PlayerInventories(), typeId, rounds, kit);
            while (rounds > 0)
            {
                var item = Create(typeId, rounds, kit);
                rounds -= item.amount;
                var dropped = player.spawnDroppedInvItem(item);
                var inside = dropped != null ? dropped.GetComponent<Inventory>().slots[0].invItem : null;
                if (inside != null)
                    ProvenanceTracker.Copy(item, inside);
            }
        }

        internal static List<Inventory> PlayerInventories()
        {
            return new List<Inventory> { Player.Instance.Inventory, Player.Instance.Hotbar };
        }

        internal static int Space(List<Inventory> inventories, string typeId, string kit)
        {
            var stack = Stack(typeId);
            var item = Create(typeId, 1, kit);
            return inventories.Where(one => !Refuses(one, item)).SelectMany(one => one.slots)
                .Sum(slot => InvItemClass.isNull(slot.invItem) ? stack : Fits(slot.invItem, typeId, kit) ? Math.Max(0, stack - slot.invItem.amount) : 0);
        }

        /// <summary>Returns what found no room.</summary>
        internal static int Put(List<Inventory> inventories, string typeId, int rounds, string kit)
        {
            var stack = Stack(typeId);
            var like = Create(typeId, 1, kit);
            inventories = inventories.Where(one => !Refuses(one, like)).ToList();
            foreach (var item in inventories.SelectMany(one => one.slots).Select(slot => slot.invItem).Where(one => !InvItemClass.isNull(one) && Fits(one, typeId, kit)).ToList())
            {
                var more = Mathf.Clamp(stack - item.amount, 0, rounds);
                if (more == 0)
                    continue;
                item.amount += more;
                item.refresh();
                rounds -= more;
            }
            foreach (var slot in inventories.SelectMany(one => one.slots).Where(one => InvItemClass.isNull(one.invItem)).ToList())
            {
                if (rounds <= 0)
                    break;
                var created = slot.createItem(Create(typeId, rounds, kit));
                ProvenanceTracker.Set(created, null, Origin(kit), kit);
                rounds -= created.amount;
            }
            return rounds;
        }

        private static InvItemClass Create(string typeId, int rounds, string kit)
        {
            var item = new InvItemClass(typeId, 1f, Math.Min(rounds, Stack(typeId)));
            ProvenanceTracker.Set(item, null, Origin(kit), kit);
            return item;
        }

        private static ItemOrigin Origin(string kit)
        {
            return kit != null ? ItemOrigin.IssuedRecovery : PluginServices.IsInExtractionRun ? ItemOrigin.FoundInRaid : ItemOrigin.Standard;
        }

        private static bool Fits(InvItemClass item, string typeId, string kit)
        {
            return item.type == typeId && string.Equals(ProvenanceTracker.IssuedKit(item), kit, StringComparison.Ordinal);
        }

        private static bool Refuses(Inventory inventory, InvItemClass item)
        {
            return PluginServices.IsInExtractionHideout && PluginServices.Furniture != null && PluginServices.Furniture.Refuses(inventory, item);
        }

        private static int Stack(string typeId)
        {
            var native = ItemsDatabase.Instance.getItem(typeId, false);
            return native.stackable ? Math.Max(1, native.maxAmount) : 1;
        }
    }

    // ---- reloading -------------------------------------------------------------------------

    /// <summary>Natively every reload costs a whole magazine, and what was left in the gun is gone.</summary>
    [HarmonyPatch(typeof(InvItemClass), "reload", new Type[0])]
    internal static class ReloadKeepsRoundsPatch
    {
        private static bool Prefix(InvItemClass __instance)
        {
            var gun = __instance.baseClass;
            if (GunJams.IsClearing(__instance) || !gun.hasAmmo || gun.ammoReloadType != InvItem.AmmoReloadType.magazine)
                return true;
            var magazine = LiveAmmo.Magazine(gun.ammoType);
            if (magazine == null)
                return true;
            __instance.ammo += LiveAmmo.Draw(magazine, gun.clipSize - __instance.ammo);
            __instance.refresh();
            return false;
        }
    }

    /// <summary>Loose rounds are enough to reload with.</summary>
    [HarmonyPatch(typeof(Player), "canReload", new Type[0])]
    internal static class ReloadWithLooseRoundsPatch
    {
        internal static bool Asking;

        private static void Prefix()
        {
            Asking = true;
        }

        private static void Finalizer()
        {
            Asking = false;
        }
    }

    [HarmonyPatch(typeof(Inventory), "getItemInPlayer", new[] { typeof(string), typeof(float), typeof(bool) })]
    internal static class LooseRoundsCountPatch
    {
        private static void Postfix(Inventory __instance, string type, ref InvItemClass __result)
        {
            if (!ReloadWithLooseRoundsPatch.Asking || __result != null)
                return;
            var magazine = LiveAmmo.Magazine(type);
            if (magazine != null)
                __result = __instance.getItemInPlayer(magazine.LooseTypeId);
        }
    }

    // ---- unloading -------------------------------------------------------------------------

    /// <summary>The reload button, with the cursor on a gun or a magazine in an open inventory.</summary>
    internal static class Unloading
    {
        private static readonly AccessTools.FieldRef<ItemPopup, InvSlot> CurrentSlot = AccessTools.FieldRefAccess<ItemPopup, InvSlot>("currentSlot");

        /// <summary>What comes out. Null when there is nothing to take out.</summary>
        private static string RoundsIn(InvSlot slot, out int rounds)
        {
            rounds = 0;
            if (!PluginServices.IsInExtractionMode || PluginServices.Catalog == null || slot == null || slot.inventory == null || InvItemClass.isNull(slot.invItem) || slot.invItem.isRecipe)
                return null;
            var place = slot.inventory.invType;
            if (place != Inventory.InvType.playerInv && place != Inventory.InvType.hotbar && place != Inventory.InvType.itemInv)
                return null;
            var player = Player.Instance;
            var controller = InventoryController.Instance;
            if (player == null || player.inShop || player.inLevelingMenu || player.inItemMenu || player.reloading || controller.RepairMode || controller.UpgradeMode)
                return null;

            var item = slot.invItem;
            var magazine = LiveAmmo.Magazine(item.type);
            if (magazine != null)
            {
                rounds = magazine.MagazineRounds;
                return magazine.LooseTypeId;
            }
            if (!item.baseClass.hasAmmo || item.ammo <= 0)
                return null;
            var type = LiveAmmo.Magazine(item.baseClass.ammoType)?.LooseTypeId ?? item.baseClass.ammoType;
            if (PluginServices.Catalog.FindItem(type) == null)
                return null;
            rounds = item.ammo;
            return type;
        }

        internal static string Hint(InvSlot slot)
        {
            if (RoundsIn(slot, out _) == null)
                return string.Empty;
            return "[" + MainMenu.Instance.ControlsMenu.getButtonName("Reload").ToUpperInvariant() + "] " + (slot.invItem.baseClass.hasAmmo ? "UNLOAD" : "OPEN");
        }

        internal static void Try()
        {
            var popup = InventoryController.Instance.itemPopup;
            if (popup == null || !popup.gameObject.activeInHierarchy || !InvItemClass.isNull(Controller.Instance.pickedUpItem))
                return;
            var slot = CurrentSlot(popup);
            var type = RoundsIn(slot, out var rounds);
            if (type == null)
                return;

            var item = slot.invItem;
            var kit = ProvenanceTracker.IssuedKit(item);
            var places = LiveAmmo.PlayerInventories();
            if (!places.Contains(slot.inventory))
                places.Add(slot.inventory);
            var space = LiveAmmo.Space(places, type, kit);
            if (item.baseClass.hasAmmo)
            {
                rounds = Math.Min(rounds, space);
                item.ammo -= rounds;
                item.refresh();
            }
            else
            {
                // The last magazine of a stack leaves its slot to the rounds.
                var native = ItemsDatabase.Instance.getItem(type, false);
                if (item.amount == 1)
                    space += native.stackable ? Math.Max(1, native.maxAmount) : 1;
                if (space < rounds)
                    rounds = 0;
                else
                    item.removeAmount(1);
            }
            if (rounds <= 0)
            {
                Player.Instance.displayMessage("NO SPACE");
                return;
            }
            LiveAmmo.Put(places, type, rounds, kit);
            AudioController.Play("UI_placeItem");
            Player.Instance.refreshRecipes();
            if (InvItemClass.isNull(slot.invItem))
                popup.hide();
            else
                popup.showIfSlotExists(slot);
        }
    }

    [HarmonyPatch(typeof(Player), "reload", new Type[0])]
    internal static class UnloadButtonPatch
    {
        private static bool Prefix(Player __instance)
        {
            if (!PluginServices.IsInExtractionMode || !__instance.Inventory.open)
                return true;
            Unloading.Try();
            return false;
        }
    }

    [HarmonyPatch(typeof(ItemPopup), "show", new[] { typeof(InvSlot), typeof(Inventory.InvType) })]
    internal static class UnloadHintPatch
    {
        private static void Postfix(InvSlot slot, tk2dTextMesh ___valueText)
        {
            if (___valueText == null || !___valueText.gameObject.activeSelf)
                return;
            var hint = Unloading.Hint(slot);
            if (hint.Length == 0)
                return;
            ___valueText.text = ___valueText.text.TrimEnd() + "  " + hint;
            ___valueText.Commit();
        }
    }
}
