using Drova_Modding_API.Access;
using Il2CppDrova;
using Il2CppDrova.InventorySystem;
using Il2CppDrova.Items;
using MelonLoader;

namespace Drova_Modding_API.Systems.Spawning.Modules
{
    /// <summary>
    /// Gives an NPC items to carry, which its body yields when looted. Unlike <see cref="EquipmentPresetModule"/> it
    /// keeps the amount and equips nothing.
    /// </summary>
    public class LootModule : INpcModule
    {
        private readonly List<(string ReadableId, int Amount)> _items = [];

        /// <summary>
        /// Adds a stack of the item with this readable id.
        /// </summary>
        /// <returns>This module for chaining.</returns>
        public LootModule With(string readableId, int amount)
        {
            if (!string.IsNullOrWhiteSpace(readableId) && amount > 0) _items.Add((readableId, amount));
            return this;
        }

        /// <inheritdoc />
        public void Apply(ModuleContext context)
        {
            Actor? actor = context.GetComponent<Actor>();
            Inventory_StartupEquipSettings? settings = context.GetComponentInChildren<Inventory_StartupEquipSettings>();
            SubDatabase_Item? database = ProviderAccess.ItemDatabase;
            if (actor == null || settings == null || database == null) return;

            foreach ((string readableId, int amount) in _items)
            {
                Item item = database.GetItemByReadableId(readableId);
                if (item == null)
                {
                    MelonLogger.Warning($"Could not resolve loot readable id '{readableId}'.");
                    continue;
                }

                // A lazy body puts its fixed loot into the inventory when it starts. A body from NpcCreator.Create
                // starts initialised and skips that, so it gets the items directly.
                if (context.LazyActor != null) settings._lootBhvr._fixLoot.Add(new ItemStack(item, amount));
                else actor.GetInventory().AddItem(new ItemStack(item, amount));
            }
        }
    }
}
