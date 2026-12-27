using System;
using System.Collections.Generic;

namespace DarkwoodExtraction.Domain.Inventory
{
    public enum ItemOrigin
    {
        Standard = 0,
        FoundInRaid = 1,
        IssuedRecovery = 2,
        Starter = 3
    }

    public sealed class SerializedModifier
    {
        public int Type { get; set; }
        public float Strength { get; set; }
        public bool IsAttachment { get; set; }
        public int StrengthType { get; set; }

        public SerializedModifier Clone()
        {
            return new SerializedModifier
            {
                Type = Type,
                Strength = Strength,
                IsAttachment = IsAttachment,
                StrengthType = StrengthType
            };
        }
    }

    public sealed class SerializedItem
    {
        public string InstanceId { get; set; } = Guid.NewGuid().ToString("N");
        public string TypeId { get; set; } = string.Empty;

        public int Amount { get; set; } = 1;
        public int Ammo { get; set; }
        public float Durability { get; set; } = -1f;

        public bool IsRecipe { get; set; }
        public string RecipeFor { get; set; } = string.Empty;
        public int UsedRecipe { get; set; }

        public int ModifierQuality { get; set; }
        public List<SerializedModifier> Modifiers { get; set; } = new List<SerializedModifier>();
        public List<string> UpgradeIds { get; set; } = new List<string>();

        public bool ShouldBeActive { get; set; }
        public int TimeSeen { get; set; }
        public float TimeDeactivatedElapsed { get; set; }

        public ItemOrigin Origin { get; set; } = ItemOrigin.Standard;
        public string IssuedKitId { get; set; } = string.Empty;

        public SerializedItem Clone()
        {
            var copy = new SerializedItem
            {
                InstanceId = InstanceId,
                TypeId = TypeId,
                Amount = Amount,
                Ammo = Ammo,
                Durability = Durability,
                IsRecipe = IsRecipe,
                RecipeFor = RecipeFor,
                UsedRecipe = UsedRecipe,
                ModifierQuality = ModifierQuality,
                ShouldBeActive = ShouldBeActive,
                TimeSeen = TimeSeen,
                TimeDeactivatedElapsed = TimeDeactivatedElapsed,
                Origin = Origin,
                IssuedKitId = IssuedKitId,
                Modifiers = new List<SerializedModifier>(),
                UpgradeIds = new List<string>()
            };

            if (Modifiers != null)
            {
                foreach (var mod in Modifiers)
                {
                    if (mod != null)
                        copy.Modifiers.Add(mod.Clone());
                }
            }

            if (UpgradeIds != null)
            {
                copy.UpgradeIds.AddRange(UpgradeIds);
            }

            return copy;
        }
    }

    public sealed class SerializedSlot
    {
        public int Index { get; set; }
        public SerializedItem Item { get; set; }

        public SerializedSlot Clone()
        {
            return new SerializedSlot
            {
                Index = Index,
                Item = Item?.Clone()
            };
        }
    }

    public sealed class SerializedInventory
    {
        public int Capacity { get; set; }
        public List<SerializedSlot> Slots { get; set; } = new List<SerializedSlot>();

        public SerializedInventory Clone()
        {
            var copy = new SerializedInventory
            {
                Capacity = Capacity,
                Slots = new List<SerializedSlot>()
            };

            if (Slots != null)
            {
                foreach (var slot in Slots)
                {
                    if (slot != null)
                        copy.Slots.Add(slot.Clone());
                }
            }

            return copy;
        }

        public static SerializedInventory Empty(int capacity)
        {
            return new SerializedInventory
            {
                Capacity = Math.Max(0, capacity),
                Slots = new List<SerializedSlot>()
            };
        }
    }

    public sealed class LoadoutSnapshot
    {
        public SerializedInventory PlayerInventory { get; set; } = SerializedInventory.Empty(12);
        public SerializedInventory Hotbar { get; set; } = SerializedInventory.Empty(6);
        public int SelectedHotbarIndex { get; set; }

        public LoadoutSnapshot Clone()
        {
            return new LoadoutSnapshot
            {
                PlayerInventory = PlayerInventory?.Clone() ?? SerializedInventory.Empty(12),
                Hotbar = Hotbar?.Clone() ?? SerializedInventory.Empty(6),
                SelectedHotbarIndex = SelectedHotbarIndex
            };
        }
    }

    public sealed class HideoutContainerSnapshot
    {
        public string ContainerId { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public SerializedInventory Inventory { get; set; } = SerializedInventory.Empty(0);

        public HideoutContainerSnapshot Clone()
        {
            return new HideoutContainerSnapshot
            {
                ContainerId = ContainerId ?? string.Empty,
                DisplayName = DisplayName ?? string.Empty,
                Inventory = Inventory?.Clone() ?? SerializedInventory.Empty(0)
            };
        }
    }

    public sealed class HomeInventorySnapshot
    {
        public SerializedInventory Stash { get; set; } = SerializedInventory.Empty(44);
        public SerializedInventory PlayerInventory { get; set; } = SerializedInventory.Empty(12);
        public SerializedInventory Hotbar { get; set; } = SerializedInventory.Empty(6);
        public int SelectedHotbarIndex { get; set; }
        public List<HideoutContainerSnapshot> FurnitureContainers { get; set; } = new List<HideoutContainerSnapshot>();

        public HomeInventorySnapshot Clone()
        {
            var copy = new HomeInventorySnapshot
            {
                Stash = Stash?.Clone() ?? SerializedInventory.Empty(44),
                PlayerInventory = PlayerInventory?.Clone() ?? SerializedInventory.Empty(12),
                Hotbar = Hotbar?.Clone() ?? SerializedInventory.Empty(6),
                SelectedHotbarIndex = SelectedHotbarIndex
            };
            if (FurnitureContainers != null)
            {
                foreach (var container in FurnitureContainers)
                {
                    if (container != null)
                        copy.FurnitureContainers.Add(container.Clone());
                }
            }
            return copy;
        }

        public LoadoutSnapshot ToLoadout()
        {
            return new LoadoutSnapshot
            {
                PlayerInventory = PlayerInventory?.Clone() ?? SerializedInventory.Empty(12),
                Hotbar = Hotbar?.Clone() ?? SerializedInventory.Empty(6),
                SelectedHotbarIndex = SelectedHotbarIndex
            };
        }
    }
}
