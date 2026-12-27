using Drova_Modding_API.Systems;
using Il2CppDrova.GUI;
using Il2CppDrova.InventorySystem;
using Il2CppDrova.Items;
using MelonLoader;

namespace Drova_Modding_API.Access
{
    /// <summary>
    /// Decides which items the player's inventory shows. Nothing changes until a mod asks for it. Sorting, the tabs and
    /// dragging keep working, since the game builds its slots from the filtered list as it does for a tab.
    /// </summary>
    public static class InventoryAccess
    {
        private static readonly OwnedFilters<Func<Item, bool>> Filters = new();

        /// <summary>Names read since the inventory was opened, since the game builds a new string for every call.</summary>
        private static readonly Dictionary<IntPtr, string> NameByItem = new();

        private static GUI_MainInventory? _shown;

        /// <summary>
        /// Whether the inventory has a search box that hides every item whose name does not contain the text. It is off until a
        /// mod turns it on, and a change shows the next time the inventory opens. It works together with the filters.
        /// </summary>
        public static bool IsSearchBoxShown { get; set; }

        /// <summary>
        /// Hides every item a filter refuses and refreshes an open inventory. Call it again whenever the answer of your filter
        /// changes.
        /// </summary>
        /// <param name="owner">Your mod's name. A second call with it replaces the filter.</param>
        /// <param name="isShown">Whether to show the item. Null removes the filter.</param>
        public static void SetFilter(string owner, Func<Item, bool>? isShown)
        {
            Filters.Set(owner, isShown);
            if (_shown != null && _shown.isActiveAndEnabled) _shown.SetCurrentCategory(resetScrollbar: true);
        }

        /// <summary>Whether the item's name, as the player reads it, contains this text. Upper and lower case are the same.</summary>
        public static bool NameContains(Item item, string text)
        {
            if (!NameByItem.TryGetValue(item.Pointer, out string? name))
            {
                NameByItem[item.Pointer] = name = item.GetName() ?? string.Empty;
            }
            return name.Contains(text, StringComparison.CurrentCultureIgnoreCase);
        }

        /// <summary>The player opened the inventory. Its slots are filled one frame later.</summary>
        internal static event Action<GUI_MainInventory>? OnShown;

        internal static void Initialize(HarmonyLib.Harmony harmony)
        {
            Hooking.TryPostfix(harmony, typeof(GUI_MainInventory), nameof(GUI_MainInventory.ShowWindow),
                typeof(InventoryAccess), nameof(ShowWindowPostfix));
            Hooking.TryPrefix(harmony, typeof(GUI_AInventory), nameof(GUI_AInventory.CreateItemSlotsFromItemList),
                typeof(InventoryAccess), nameof(CreateSlotsPrefix));
            Hooking.TryPostfix(harmony, typeof(GUI_AInventory), nameof(GUI_AInventory.ItemChangedListener),
                typeof(InventoryAccess), nameof(ItemChangedPostfix));
        }

        private static void ShowWindowPostfix(GUI_MainInventory __instance)
        {
            try
            {
                // The trade and item choice windows show the same component.
                if (__instance.GetComponentInParent<GUI_GameMenu_MainInventoryPanel>(true) == null) return;

                NameByItem.Clear();
                _shown = __instance;
                OnShown?.Invoke(__instance);
            }
            catch (Exception e)
            {
                MelonLogger.Error("[InventoryAccess] opening the inventory failed: " + e);
            }
        }

        private static void CreateSlotsPrefix(GUI_AInventory __instance, Il2CppSystem.Collections.Generic.List<ItemStack> items)
        {
            if (Filters.All.Length == 0 || !IsPlayerInventory(__instance)) return;

            try
            {
                for (int index = items.Count - 1; index >= 0; index--)
                {
                    Item item = items[index].Item;
                    if (item != null && !IsShown(item)) items.RemoveAt(index);
                }
            }
            catch (Exception e)
            {
                MelonLogger.Error("[InventoryAccess] a filter failed: " + e);
            }
        }

        /// <summary>The game adds a new item to the open window without asking the list.</summary>
        private static void ItemChangedPostfix(GUI_AInventory __instance)
        {
            if (Filters.All.Length > 0 && IsPlayerInventory(__instance)) __instance.SetCurrentCategory(resetScrollbar: false);
        }

        private static bool IsPlayerInventory(GUI_AInventory inventory)
        {
            return _shown is not null && _shown.Pointer == inventory.Pointer;
        }

        private static bool IsShown(Item item)
        {
            foreach (Func<Item, bool> isShown in Filters.All)
            {
                if (!isShown(item)) return false;
            }
            return true;
        }
    }
}
