# Actor buffs and enemies

Make an actor tougher or stronger at runtime, and find the nearest enemy of a player. Use it for elite
enemies, boss phases or a temporary blessing on the player.

Entry points: `Drova_Modding_API.Access.ActorBuffAccess` and `Drova_Modding_API.Access.EnemyAccess` (static).

## Quick example

```csharp
using Drova_Modding_API.Access;
using Il2CppDrova;

if (PlayerAccess.TryGetPlayer(out Actor? player)
    && EnemyAccess.TryFindNearest(player, 400f, null, out Actor? enemy))
{
    // Double health and damage, plus 8 armor and 8 magic resistance, and 20% faster attacks.
    ActorBuffAccess.TryApply(enemy, new ActorBuff(2f, 2f, 8, 8) { AttackSpeedFactor = 1.2f });
}
```

## API

| Member                                                                          | What it does                                                                                                |
|---------------------------------------------------------------------------------|-------------------------------------------------------------------------------------------------------------|
| `ActorBuff(HealthFactor = 1, DamageFactor = 1, Armor = 0, MagicResistance = 0)` | The buff to apply.                                                                                          |
| `HealthFactor`                                                                  | Multiplies max health, then heals to full.                                                                  |
| `DamageFactor`                                                                  | Multiplies all damage the actor deals: melee, ranged and spells.                                            |
| `Armor` / `MagicResistance`                                                     | Flat points added to physical / magical resistance. 10 points block about a quarter of a hit, 25 about 40%. |
| `HealthPoints` / `DamagePoints`                                                 | Flat maximum health / flat damage per hit. All points are added before the factors multiply.                |
| `ArmorFactor` / `MagicResistanceFactor`                                         | Multiply the resistance, the flat points included. 0 stays 0.                                               |
| `MoveSpeedFactor` / `AttackSpeedFactor`                                         | Multiply the movement speed / the speed of all attacks.                                                     |
| `ExperiencePoints` / `ExperienceFactor`                                         | Raise the experience for killing the actor.                                                                 |
| `ActorBuffAccess.TryApply(actor, buff)`                                         | Applies the buff.                                                                                           |
| `EnemyAccess.TryFindNearest(player, radius, filter, out enemy)`                 | Closest hostile actor within `radius`. `filter` is an optional extra condition.                             |
| `EnemyAccess.MakeAggressive(actor, range)`                                      | The actor notices enemies from `range` away and chases them that far. Territorial and teasing actors attack at once. |
| `EnemyAccess.MakeAggressiveGroup(lazyActors, range)`                            | Once loaded, puts the actors in one AI group (the first to fight pulls in the rest) and makes each aggressive. |
| `EnemyAccess.MakeAggressiveGroup(lazyActors, range, target)`                    | Also sends the group at `target`, lifts the chase leash and keeps sending a member that drops out of the fight, until the group is dead. |

## Things to know

- Nothing is saved. After a save load, or when the actor's scene unloads, the actor is normal again.
- Applying twice stacks. Track which actors you buffed if that matters.
- Stats are capped by the game. When a damage factor hits the cap, a warning in the log names the stat.
- In co-op each machine has its own copy of an enemy. Apply the buff on every machine, the API does not
  sync it.
- `MakeAggressive` is not saved either. Call it where the actor's AI runs: in co-op that is the world authority.
- `TryFindNearest` skips brawl opponents and knocked out actors. A radius of 400 reaches past the screen edge
  at 720p.
