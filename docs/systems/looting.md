# Looting and Inventory Filter

**What it does:** finds and takes the loot around the player, and hides items in the inventory. The API itself changes nothing
for the player: everything is off until a mod turns it on, and the option for it belongs in that mod.

Entry points: `AutoLoot`, `LootAccess` and `InventoryAccess`.

## Quick example

```csharp
using Drova_Modding_API.Access;
using Drova_Modding_API.Systems.Loot;
using Il2CppDrova.InteractionSystem;
using Il2CppDrova.Items;

// Pick up everything of at least uncommon rarity in passing.
AutoLoot.TakesPickups = true;
AutoLoot.LowestRarity = Item.ItemRarity.Uncommon;

// Never take arrows, whatever other mods turned on.
LootAccess.SetFilter("MyMod", (Item item, int amount) => item.ReadableId != "item_woodArrow");

// Take the nearest item lying around, for example on a key press.
if (LootAccess.TryFindNearest(LootKind.Pickup, out InteractableTrigger? loot))
{
    LootAccess.TryTake(loot);
}

// Show only what is worth something. Null shows everything again.
InventoryAccess.SetFilter("MyMod", item => item.SellValue >= 20);

// Give the inventory a search box, for example from an option of your mod.
InventoryAccess.IsSearchBoxShown = true;
```

## Key API

| Member                                     | Purpose                                                                                         |
|--------------------------------------------|-------------------------------------------------------------------------------------------------|
| `AutoLoot.IsQuickLootOn`                   | Empties a chest or body as soon as the player opens it. Off by default.                         |
| `AutoLoot.TakesPickups` / `LootsBodies`    | Picks up items / loots the dead in the player's reach. Off by default.                          |
| `AutoLoot.Range`                           | How far away loot may be. Null, the default, is the player's own reach.                         |
| `AutoLoot.LowestRarity`                    | The lowest rarity to take. Coins are always taken.                                              |
| `LootAccess.TryFindNearest(kind, out loot, range)` | The nearest pickup or body that may be taken. Without a range, the player's own reach counts. |
| `LootAccess.TryTake(loot, range)`          | Takes it without kneeling down. Pass the same range. False while the player fights, talks or does something else.    |
| `LootAccess.SetFilter(owner, accept)`      | Your mod's say in what is taken. An item needs the consent of every filter. Null removes yours. |
| `LootAccess.IsAccepted(item, amount)`      | What all filters say about an item.                                                             |
| `InventoryAccess.SetFilter(owner, isShown)` | Hides what your filter refuses. Call it again when the answer changes.                          |
| `InventoryAccess.IsSearchBoxShown`         | A text field next to the money that searches by name. Off by default, shows at the next opening. |
| `InventoryAccess.NameContains(item, text)` | Compares with the name the player reads. Fast enough to run for every item on every key press.  |

## Good to know

- `TryFindNearest` only returns pickups and the bodies of the dead. Chests, bags, people who are knocked out, everything the
  game counts as theft, quest items, loads for the back and pickups that are used at once are left out, and nothing
  changes that.
- It allocates nothing while no loot is in reach, so it can run several times per second. The Dev build measures it with the
  agent command `lootbench`.
- Items are taken through the game's own interaction. `GameEvents`, quests, the save and the hooks of other mods see an
  ordinary take. Do not copy items out of an inventory instead.
- Walls do not count for a range. With a large one the player also takes what lies behind them, and only what the game has
  loaded around the player can be found.
- `AutoLoot` takes one thing every 200 ms. For another pace, or your own rule for when to loot, call `LootAccess` yourself.
- The `AutoLoot` settings are shared: the last mod that sets one wins. A filter of your own is never overwritten.
- Filters run on the main thread. Keep them short, and return `true` for everything your mod does not care about.
- In co-op each machine loots for its own player only.
- The inventory filter only affects the player's own inventory, not the trade or loot window.
