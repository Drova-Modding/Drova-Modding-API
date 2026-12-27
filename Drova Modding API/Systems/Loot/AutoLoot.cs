using System.Collections;
using Drova_Modding_API.Access;
using Il2CppDrova.GUI;
using Il2CppDrova.InteractionSystem;
using Il2CppDrova.InventorySystem;
using Il2CppDrova.Items;
using MelonLoader;
using UnityEngine;

namespace Drova_Modding_API.Systems.Loot
{
    /// <summary>
    /// Quick loot, automatic pickup and looting bodies in passing, for mods that want to offer them. Everything is off until a
    /// mod turns it on, and all mods share these settings. Automatic looting never opens a chest and never takes anything the
    /// game counts as theft.
    /// </summary>
    public static class AutoLoot
    {
        private const string FilterOwner = "Drova Modding API";
        private const int TickMs = 200;

        private static Item.ItemRarity _lowestRarity;
        private static long _nextTick;

        /// <summary>Whether a chest or body the player opens is emptied at once. What a filter refuses stays in the window.</summary>
        public static bool IsQuickLootOn { get; set; }

        /// <summary>Whether items lying in the player's reach are picked up.</summary>
        public static bool TakesPickups { get; set; }

        /// <summary>Whether the dead in the player's reach are looted.</summary>
        public static bool LootsBodies { get; set; }

        /// <summary>
        /// How far away loot may be. Null, the default, is the distance from which the player can use it by hand. Walls do not
        /// count, so a large range also takes what lies behind them.
        /// </summary>
        public static float? Range { get; set; }

        /// <summary>The lowest rarity to take. Coins are always taken. It is a filter like those of <see cref="LootAccess"/>.</summary>
        public static Item.ItemRarity LowestRarity
        {
            get => _lowestRarity;
            set
            {
                _lowestRarity = value;
                LootAccess.SetFilter(FilterOwner, value == Item.ItemRarity.Common ? null : IsRareEnough);
            }
        }

        internal static void Initialize()
        {
            GameEvents.OnLootInventoryOpened += OnOpened;
        }

        internal static void Tick()
        {
            if (!TakesPickups && !LootsBodies) return;

            long now = Environment.TickCount64;
            if (now < _nextTick) return;
            _nextTick = now + TickMs;

            if ((TakesPickups && LootAccess.TryFindNearest(LootKind.Pickup, out InteractableTrigger? loot, Range))
                || (LootsBodies && LootAccess.TryFindNearest(LootKind.Body, out loot, Range)))
            {
                LootAccess.TryTake(loot, Range);
            }
        }

        /// <summary>Money has no rarity worth speaking of, but nobody wants to leave it.</summary>
        private static bool IsRareEnough(Item item, int amount)
        {
            return item._rarity >= _lowestRarity || item._readableId == Item.READABLEID_CURRENCY;
        }

        private static void OnOpened(Interact_Bhvr_LootInventory container, bool isOpenedByNpc)
        {
            if (isOpenedByNpc) return;

            bool isAutomatic = LootAccess.IsOpenedByTake(container);
            if (!isAutomatic)
            {
                if (!IsQuickLootOn) return;

                Interaction interaction = container.GetComponentInParent<Interaction>(true);
                if (interaction == null || interaction._isCrime) return;
            }

            MelonCoroutines.Start(TakeAccepted(container, container._inventoryGUI, isAutomatic));
        }

        /// <summary>
        /// Takes what the filters accept out of an open loot window. A window the player opened stays open if something is left.
        /// </summary>
        private static IEnumerator TakeAccepted(Interact_Bhvr_LootInventory container, GUI_Window_LootInventory window, bool isAutomatic)
        {
            CanvasGroup? canvas = isAutomatic && window != null ? Hide(window) : null;
            try
            {
                // The window fills its list one frame late.
                yield return null;
                yield return null;
                if (window != null && window.IsWindowOpen)
                {
                    TakeAccepted(window.LootInventory, isAutomatic);
                    if (isAutomatic && window.IsWindowOpen) window.CloseWindow();
                }
                yield return null;
            }
            finally
            {
                if (canvas != null) canvas.alpha = 1f;
                if (isAutomatic) LootAccess.EndTake(container);
            }
        }

        private static void TakeAccepted(GUI_LootInventory list, bool isAutomatic)
        {
            Il2CppSystem.Collections.Generic.List<ItemStack> stacks = list._filteredItemStack;
            List<ItemStack> accepted = [];
            for (int index = 0; index < stacks.Count; index++)
            {
                ItemStack stack = stacks[index];
                bool isQuestItem = LootAccess.IsQuestItem(stack.Item);
                if (isQuestItem ? !isAutomatic : LootAccess.IsAccepted(stack.Item, stack.Amount)) accepted.Add(stack);
            }

            if (accepted.Count == stacks.Count)
            {
                list.TakeAll();
                return;
            }

            foreach (ItemStack stack in accepted) list.RemoveItem(stack.Item, stack.Amount);
            if (!isAutomatic && accepted.Count > 0) list.InitInventory(list._inventory, list._owner);
        }

        private static CanvasGroup Hide(GUI_Window_LootInventory window)
        {
            CanvasGroup canvas = window.GetComponent<CanvasGroup>();
            if (canvas == null) canvas = window.gameObject.AddComponent<CanvasGroup>();
            canvas.alpha = 0f;
            return canvas;
        }
    }
}
