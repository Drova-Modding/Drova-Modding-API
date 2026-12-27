using System.Diagnostics.CodeAnalysis;
using Drova_Modding_API.Systems;
using Drova_Modding_API.Systems.Loot;
using Il2CppDrova;
using Il2CppDrova.InteractionSystem;
using Il2CppDrova.InventorySystem;
using Il2CppDrova.Items;
using Il2CppDrova.Saveables;
using MelonLoader;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Drova_Modding_API.Access
{
    /// <summary>
    /// Finds and takes the loot in the player's reach: items lying in the world and the bodies of the dead. Never a chest or
    /// another container, nothing the game counts as theft, no quest item, nothing that is used when picked up and no load for
    /// the back. The game itself carries out every take, so quests, saves and the loot hooks of other mods work as for a take
    /// by hand.
    /// </summary>
    public static class LootAccess
    {
        /// <summary>How long loot that could not be taken is left alone.</summary>
        private const int RetryMs = 2000;

        /// <summary>How far the player may walk on while a body is being looted.</summary>
        private const float Slack = 32f;

        private static readonly List<Loot> Known = [];
        private static readonly OwnedFilters<Func<Item, int, bool>> Filters = new();

        private static Actor? _player;
        private static Transform? _playerTransform;

        /// <summary>The body <see cref="TryTake"/> has just opened, until its window reports back.</summary>
        private static IntPtr _openedBody;

        internal static int KnownCount => Known.Count;

        /// <summary>
        /// Decides which items are taken, by <see cref="TryTake"/> and by <see cref="AutoLoot"/>. An item is taken only if
        /// the filters of all mods accept it.
        /// </summary>
        /// <param name="owner">Your mod's name. A second call with it replaces the filter.</param>
        /// <param name="accept">Gets the item and its amount. Null removes the filter.</param>
        public static void SetFilter(string owner, Func<Item, int, bool>? accept)
        {
            Filters.Set(owner, accept);
            foreach (Loot loot in Known) loot.IsDone = false;
        }

        /// <summary>Whether the filters of all mods accept this item.</summary>
        public static bool IsAccepted(Item item, int amount)
        {
            foreach (Func<Item, int, bool> accept in Filters.All)
            {
                if (!accept(item, amount)) return false;
            }
            return true;
        }

        /// <summary>
        /// The nearest loot of this kind the player can reach and may take. Allocates nothing while none is in reach, so it can
        /// run many times per second.
        /// </summary>
        /// <param name="kind">Pickups or bodies.</param>
        /// <param name="trigger">The loot, for <see cref="TryTake"/>.</param>
        /// <param name="range">
        /// How far away it may be. Null is the distance from which the player can use it by hand. Walls do not count.
        /// </param>
        public static bool TryFindNearest(LootKind kind, [NotNullWhen(true)] out InteractableTrigger? trigger, float? range = null)
        {
            trigger = null;
            if (!Exists(_playerTransform)) return false;

            _playerTransform!.get_position_Injected(out Vector3 player);
            long now = Environment.TickCount64;
            float nearestDistance = float.MaxValue;
            Loot? nearest = null;
            for (int index = Known.Count - 1; index >= 0; index--)
            {
                Loot loot = Known[index];
                if (!Exists(loot.Position))
                {
                    Known[index] = Known[^1];
                    Known.RemoveAt(Known.Count - 1);
                    continue;
                }
                if (loot.Kind != kind || loot.IsDone || loot.NextTry > now) continue;

                float distance = GetSquaredDistance(loot, player);
                float reach = range ?? loot.Radius;
                if (distance > reach * reach || distance >= nearestDistance) continue;

                nearestDistance = distance;
                nearest = loot;
            }

            if (nearest == null) return false;
            if (!IsAllowed(nearest))
            {
                nearest.NextTry = now + RetryMs;
                return false;
            }

            trigger = nearest.Trigger;
            return true;
        }

        /// <summary>
        /// Lets the player take this loot without kneeling down for it. What the filters refuse stays in a body. The items of a
        /// body arrive a few frames later.
        /// </summary>
        /// <param name="trigger">Loot from <see cref="TryFindNearest"/>.</param>
        /// <param name="range">The same range as in <see cref="TryFindNearest"/>.</param>
        /// <returns>False when it is not allowed, too far away, already gone, or the player is fighting, talking or busy.</returns>
        public static bool TryTake(InteractableTrigger trigger, float? range = null)
        {
            Loot? loot = Known.Find(known => known.Trigger.Pointer == trigger.Pointer);
            if (loot == null || !IsPlayerReady()) return false;

            _playerTransform!.get_position_Injected(out Vector3 player);
            float reach = range ?? loot.Radius;
            if (GetSquaredDistance(loot, player) > reach * reach || !IsAllowed(loot)) return false;

            // The game checks its own distance at the start and in every frame a body is open.
            loot.Trigger._interactRadius = reach + Slack;
            bool isTaken = loot.Kind == LootKind.Pickup ? TryPickUp(loot) : TryOpenBody(loot);
            if (loot.Kind == LootKind.Pickup || !isTaken) loot.Trigger._interactRadius = loot.Radius;
            if (!isTaken) loot.NextTry = Environment.TickCount64 + RetryMs;
            return isTaken;
        }

        internal static void Initialize(HarmonyLib.Harmony harmony)
        {
            Hooking.TryPostfix(harmony, typeof(Saveable_PickUp_Once), nameof(Saveable_PickUp_Once.Start),
                typeof(LootAccess), nameof(PickupStartedPostfix));
            Hooking.TryPostfix(harmony, typeof(Interact_Bhvr_LootInventory), nameof(Interact_Bhvr_LootInventory.Init),
                typeof(LootAccess), nameof(BodyCreatedPostfix));
            PlayerAccess.OnPlayerFound += player =>
            {
                _player = player;
                _playerTransform = player.transform;
            };
        }

        /// <summary>Whether this window belongs to a body <see cref="TryTake"/> opened. Answers true once per body.</summary>
        internal static bool IsOpenedByTake(Interact_Bhvr_LootInventory body)
        {
            if (_openedBody != body.Pointer) return false;

            _openedBody = IntPtr.Zero;
            return true;
        }

        /// <summary>Gives a body <see cref="TryTake"/> has opened its own reach back.</summary>
        internal static void EndTake(Interact_Bhvr_LootInventory body)
        {
            Loot? loot = Known.Find(known => known.Body is not null && known.Body.Pointer == body.Pointer);
            if (loot != null && Exists(loot.Trigger)) loot.Trigger._interactRadius = loot.Radius;
        }

        /// <summary>Quest items are for the player to take, also those in the quest tab that have a price.</summary>
        internal static bool IsQuestItem(Item item)
        {
            return item._isInQuestCategory || (item._sellValue == 0 && item._buyValue == 0);
        }

        private static bool IsPlayerReady()
        {
            if (!Exists(_player) || !PlayerAccess.IsFree(_player)) return false;

            Actor.InteractionModeModule mode = _player!.GetInteractionModule();
            return mode.CurrentMode == Actor.EInteractionMode.Normal && !mode.IsChangingMode && mode.GetActiveInteraction() == null;
        }

        private static float GetSquaredDistance(Loot loot, Vector3 player)
        {
            loot.Position.get_position_Injected(out Vector3 position);
            float x = position.x - player.x;
            float y = position.y - player.y;
            return x * x + y * y;
        }

        private static bool IsAllowed(Loot loot)
        {
            if (!loot.Trigger.isActiveAndEnabled || loot.Interaction._isCrime) return false;

            if (loot.Kind == LootKind.Pickup)
            {
                Inventory items = loot.Items!._loot;
                return !loot.Items._useItemOnEnd && items != null && HasAccepted(items.InventoryItems, isAllNeeded: true);
            }

            // Someone knocked out has the same kind of loot, but is alive.
            IInventoryContainer? carried = Exists(loot.Health) && loot.Health!._isDead ? loot.Body!.OwnerInventory : null;
            return carried != null && HasAccepted(carried.InventoryItems, isAllNeeded: false);
        }

        private static bool HasAccepted(Il2CppSystem.Collections.Generic.List<ItemStack> stacks, bool isAllNeeded)
        {
            bool isAnyAccepted = false;
            for (int index = 0; index < stacks.Count; index++)
            {
                ItemStack stack = stacks[index];
                Item item = stack.Item;
                if (item == null) continue;

                bool isAccepted = !IsQuestItem(item) && !item.IsKiepe() && IsAccepted(item, stack.Amount);
                if (!isAccepted && isAllNeeded) return false;
                isAnyAccepted |= isAccepted;
            }
            return isAnyAccepted;
        }

        private static bool TryPickUp(Loot loot)
        {
            // Without the kneeling the interaction ends in the same frame, so the items have to be taken at once.
            loot.Items!._delay = 0f;
            Il2CppSystem.Collections.Generic.List<AInteractBhvr> behaviours = loot.Interaction._interactionInterfaces.InteractBhvrs;
            for (int index = behaviours.Count - 1; index >= 0; index--)
            {
                if (behaviours[index].TryCast<Interact_Bhvr_PlayActorAnim>() != null) behaviours.RemoveAt(index);
            }
            return loot.Trigger.TryStartInteractAction(_player);
        }

        private static bool TryOpenBody(Loot loot)
        {
            _openedBody = loot.Body!.Pointer;
            loot.IsDone = loot.Trigger.TryStartInteractAction(_player);
            if (!loot.IsDone) _openedBody = IntPtr.Zero;
            return loot.IsDone;
        }

        /// <summary>A Unity null check allocates in the interop, reading this field does not.</summary>
        private static bool Exists(Object? unityObject)
        {
            return unityObject is not null && unityObject.m_CachedPtr != IntPtr.Zero;
        }

        private static void PickupStartedPostfix(Saveable_PickUp_Once __instance)
        {
            Interact_Bhvr_LootAll items = __instance._lootAll;
            if (items != null) Add(new Loot { Kind = LootKind.Pickup, Items = items }, items);
        }

        private static void BodyCreatedPostfix(Interact_Bhvr_LootInventory __instance, Actor entity)
        {
            if (entity != null) Add(new Loot { Kind = LootKind.Body, Body = __instance, Health = entity.GetHealth() }, __instance);
        }

        private static void Add(Loot loot, AInteractBhvr behaviour)
        {
            try
            {
                loot.Interaction = behaviour.GetComponentInParent<Interaction>(true);
                loot.Trigger = behaviour.GetComponentInParent<InteractableTrigger>(true);
                if (loot.Interaction == null || loot.Trigger == null) return;

                loot.Position = loot.Trigger._interactPosition != null ? loot.Trigger._interactPosition : loot.Trigger.transform;
                loot.Radius = loot.Trigger._interactRadius;
                Known.Add(loot);
            }
            catch (Exception e)
            {
                MelonLogger.Error("[LootAccess] adding loot failed: " + e);
            }
        }

        /// <summary>One pickup or body. The wrappers are kept, since every new one would be garbage.</summary>
        private sealed class Loot
        {
            public LootKind Kind { get; init; }
            public Interact_Bhvr_LootAll? Items { get; init; }
            public Interact_Bhvr_LootInventory? Body { get; init; }
            public Health? Health { get; init; }
            public InteractableTrigger Trigger { get; set; } = null!;
            public Interaction Interaction { get; set; } = null!;
            public Transform Position { get; set; } = null!;
            public float Radius { get; set; }
            public long NextTry { get; set; }

            /// <summary>A body is opened once. What is left in it was refused by a filter.</summary>
            public bool IsDone { get; set; }
        }
    }
}
