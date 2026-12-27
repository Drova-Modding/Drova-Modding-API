using System.Collections;
using System.Globalization;
using System.Text;
using Drova_Modding_API.Access;
using Drova_Modding_API.Systems.Loot;
using Drova_Modding_API.Systems.Morphing;
using Drova_Modding_API.Systems.Spawning;
using Drova_Modding_API.Systems.Spawning.Templates;
using Drova_Modding_API.GlobalFields;
using Il2CppCustomFramework.InputHandling;
using Il2CppDrova;
using Il2CppDrova.ABI;
using Il2CppDrova.ActorActions;
using Il2CppDrova.GUI;
using Il2CppDrova.InteractionSystem;
using Il2CppDrova.Items;
using Il2CppDrova.Utilities.LazyLoading;
using Il2CppInterop.Runtime;
using Il2CppTMPro;
using MelonLoader;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Drova_Modding_API.Systems.Testing
{
    /// <summary>
    /// Combat and action commands: press what the player presses, and record what a body - this player, or a
    /// teammate's copy of theirs - actually plays, so a scenario can compare the two.
    /// </summary>
    public static partial class TestAgent
    {
        /// <summary>Binds held by a <c>press</c>, released when their time runs out.</summary>
        private static readonly List<(Actor.ActionModule.EActionBind Bind, float At)> _releases = new();

        /// <summary>Presses waiting for their start time: a burst of swings is spaced by the game's clock, not the socket's.</summary>
        private static readonly List<(Actor.ActionModule.EActionBind Bind, float Hold, float At)> _presses = new();

        /// <summary>Item uses held by a <c>useitem</c>, ended when their time runs out.</summary>
        private static readonly List<(Il2CppDrova.Items.Item Item, float At)> _itemEnds = new();

        private static Actor? _logged;

        /// <summary>The health <c>health &lt;target&gt; mark</c> remembered, by target as written.</summary>
        private static readonly Dictionary<string, int> HealthMarks = new();

        /// <summary>The experience <c>xp mark</c> remembered.</summary>
        private static int _experienceMark;
        private static LazyActor? _lastBandit;

        private static readonly List<string> ActionLog = new();
        private static (IntPtr Instance, int Usage, int Combo) _loggedInstance;
        private static string? _loggedToken;
        private static bool _loggedCharged;
        private static string _loggedPhases = string.Empty;
        private static float _loggedHold;
        private static string? _loggedMode;

        /// <summary>
        /// <c>press &lt;bind&gt; [hold] [delay]</c>: starts an action bind the way the input does and lets go after
        /// <c>hold</c> seconds (default 0.05, a tap). With a <c>delay</c> the press waits that long first, so a
        /// burst of lines queues swings at exact spacing. Answers with the game's start result, or "queued".
        /// </summary>
        private static string Press(string bindName, float hold, float delay)
        {
            if (!PlayerAccess.TryGetPlayer(out Actor? player)) throw new InvalidOperationException("no player yet");
            if (!Enum.TryParse(bindName, true, out Actor.ActionModule.EActionBind bind) || bind == Actor.ActionModule.EActionBind.None)
                throw new InvalidOperationException("no bind " + bindName + "; one of " + string.Join(",", Enum.GetNames<Actor.ActionModule.EActionBind>()));

            if (delay > 0f)
            {
                _presses.Add((bind, hold, Time.unscaledTime + delay));
                return "queued";
            }

            return StartPress(player, bind, hold).ToString();
        }

        private static Actor.ActionModule.EStartResult StartPress(Actor player, Actor.ActionModule.EActionBind bind, float hold)
        {
            Actor.ActionModule.EStartResult result = player.GetActionModule().TryStartAction(bind);
            _releases.Add((bind, Time.unscaledTime + hold));
            return result;
        }

        /// <summary><c>stance &lt;mode&gt;</c>: asks for an interaction mode - Combat draws the weapon, Squat crouches.</summary>
        private static string Stance(string modeName)
        {
            if (!PlayerAccess.TryGetPlayer(out Actor? player)) throw new InvalidOperationException("no player yet");
            if (!Enum.TryParse(modeName, true, out Actor.EInteractionMode mode))
                throw new InvalidOperationException("no mode " + modeName + "; one of " + string.Join(",", Enum.GetNames<Actor.EInteractionMode>()));

            player.GetInteractionModule().RequestMode(mode);
            return "requested " + mode;
        }

        /// <summary>
        /// <c>useitem &lt;item&gt; [hold] [idle]</c>: uses a carried item the way the quick slots do - a spell, a potion,
        /// food - and ends the use after <c>hold</c> seconds. A spell must be one of this player's abilities. With
        /// <c>idle</c> it answers <c>busy</c> while an action or stance change runs, so <c>expect ... contains "used"</c>
        /// waits for the moment the use can really start.
        /// </summary>
        private static string UseItem(string id, float hold, bool idle)
        {
            if (!PlayerAccess.TryGetPlayer(out Actor? player)) throw new InvalidOperationException("no player yet");

            Il2CppDrova.Items.Item item = ResolveItem(id);

            // A spell is cast from an ability slot: put it on one and select it, as the quick slots do.
            Inventory_Ability? abilities = player.GetInventory().GetAbilityModule();
            if (abilities != null && abilities.CanPlaceAbility(item))
            {
                bool placed = false;
                foreach (Inventory_Ability.Entry entry in abilities.GetAbilitiesEntries())
                {
                    if (entry?.Item != null && entry.Item.Pointer == item.Pointer) { placed = true; break; }
                }

                if (!placed) abilities.PlaceAbilityOnFreeSlot(item, 1);
                abilities.SetSelectedAbility(item);
            }

            if (idle && (player.GetActionModule().HasCurrentAction || player.GetInteractionModule().IsChangingMode || player.GetInteractionModule().HasQueuedChangeMode)) return "busy";

            if (!item.CanBeUsedBy(player, false))
            {
                StringBuilder why = new("refused:");
                if (item._conditions != null)
                {
                    foreach (Il2CppDrova.Items.ItemBhvr_IUseCondition condition in item._conditions)
                    {
                        if (condition != null && !condition.CanBeUsedBy(player, true)) why.Append(' ').Append(condition.Cast<Il2CppSystem.Object>().GetIl2CppType().Name);
                    }
                }

                if (player.GetActionModule().HasCurrentAction) why.Append(" busy");
                return why.ToString();
            }

            item.StartUseItem(player);
            if (idle && !player.GetActionModule().HasCurrentAction) return "dropped";
            _itemEnds.Add((item, Time.unscaledTime + hold));
            return "used " + item.ReadableId;
        }

        /// <summary>
        /// <c>spawn &lt;creature&gt; [dx dy]</c>: a creature (an <see cref="AddressableAccess.Creatures"/> field name or a guid) that far from
        /// the player, 80 east by default. It loads in the background: wait for it with <c>actors</c>.
        /// </summary>
        private static string Spawn(string creature, float dx, float dy)
        {
            if (!PlayerAccess.TryGetPlayer(out Actor? player)) throw new InvalidOperationException("no player yet");
            if (!ExternalCreaturePlacementSystem.TryResolveAsset(creature, out string? guid, typeof(AddressableAccess.Creatures), typeof(AddressableAccess.Bandits)))
            {
                throw new InvalidOperationException("no creature " + creature);
            }

            MelonCoroutines.Start(SpawnWhenLoaded(guid, player.GetFeetPosition() + new Vector2(dx, dy)));
            return "spawning " + creature;
        }

        /// <summary>
        /// <c>bandit &lt;loadout&gt; [dx dy [boost]]</c>: a Normal <see cref="BanditCreator"/> bandit with that loadout (its enum name, such as
        /// <c>SpearNet</c>) that far from the player, 200 east by default, sent at the player. Answers its guid.
        /// </summary>
        private static string SpawnBandit(string loadout, float dx, float dy, bool isBuffed)
        {
            if (!PlayerAccess.TryGetPlayer(out Actor? player)) throw new InvalidOperationException("no player yet");

            LazyActor bandit = BanditCreator.CreateLazy(loadout, player.GetFeetPosition() + new Vector2(dx, dy), BanditDifficulty.Normal);
            EnemyAccess.MakeAggressiveGroup([bandit], 1600f, player);
            _lastBandit = bandit;
            if (isBuffed) MelonCoroutines.Start(BuffWhenLoaded(bandit));
            return bandit.GUID;
        }

        private static IEnumerator BuffWhenLoaded(LazyActor bandit)
        {
            SpawnTracker tracker = new();
            tracker.Add(bandit, new ActorBuff(HealthFactor: 1.5f, DamageFactor: 2f, Armor: 40, MagicResistance: 30) { ExperienceFactor = 3f });
            while (!bandit.IsDestroyed && !tracker.Refresh()) yield return SpawnTracker.RefreshWait;
        }

        private static IEnumerator SpawnWhenLoaded(string guid, Vector2 position)
        {
            float deadline = Time.time + 30f;
            Actor? prefab;
            while (!MorphManager.TryGetCreature(guid, out prefab) && Time.time < deadline)
            {
                yield return null;
            }

            if (prefab != null)
            {
                UnityEngine.Object.Instantiate(prefab.gameObject, position, Quaternion.identity);
            }
        }

        /// <summary>
        /// <c>xp [mark|gained]</c>: the player's <c>level= exp= lp=</c>, the hidden player's while morphed. <c>mark</c> remembers the
        /// experience, <c>gained</c> is the experience earned since, for <c>expect xp gained &gt;= n</c>.
        /// </summary>
        private static string Experience(string verb)
        {
            PlayerAttributeStats stats = PlayerAccess.GetPlayerAttributeStats() ?? throw new InvalidOperationException("no player stats");
            if (verb == "mark") _experienceMark = stats.ExperiencePoints;
            if (verb == "gained") return Format(stats.ExperiencePoints - _experienceMark);
            return $"level={stats.Level} exp={stats.ExperiencePoints} lp={stats.LearningPoints}";
        }

        /// <summary><c>morph [end|trail|swap]</c>: the creature, the hidden player's health and the weapon set.</summary>
        private static string Morph(string verb)
        {
            if (verb == "end") return MorphManager.EndMorph() ? "ended" : "not morphed";

            if (verb == "swap" && MorphManager.Body != null) MorphManager.CycleWeaponSet(MorphManager.Body);
            Actor? body = MorphManager.Body;
            Actor? caster = MorphManager.Caster;
            if (!MorphManager.IsMorphed || body == null || caster == null) return "morphed=0";
            float trail = Vector2.Distance(body.GetFeetPosition(), caster.GetFeetPosition());
            bool isPlayer = PlayerAccess.TryGetPlayer(out Actor? player) && player.Pointer == body.Pointer;
            Health health = caster.GetHealth();
            return verb == "trail" ? Format(trail) : $"morphed=1 body={body.name} player={(isPlayer ? 1 : 0)} caster={health.CurHealth}/{health.MaxHealth} set={MorphManager.WeaponSet}";
        }

        /// <summary><c>equip &lt;item&gt;</c>: gives the item if it is not carried and wears it in the active set, replacing what is there.</summary>
        private static string Equip(string id)
        {
            if (!PlayerAccess.TryGetPlayer(out Actor? player)) throw new InvalidOperationException("no player yet");

            Il2CppDrova.Items.Item item = ResolveItem(id);
            if (player.GetInventory().GetAmount(item) <= 0) player.GetInventory().AddItem(new Il2CppDrova.Items.ItemStack(item, 1));

            Actor.EquipmentModule equipment = player.GetEquipmentModule();
            if (equipment.EquipOnFirstEmptySlotInActiveSet(item, true)) return "equipped " + item.ReadableId;

            // Both hands full - a sword and a shield leave no slot a dagger takes. Empty the hands and ask again.
            EmptyHands(equipment);

            return equipment.EquipOnFirstEmptySlotInActiveSet(item, true) ? "equipped " + item.ReadableId + " (hands emptied)" : "refused";
        }

        /// <summary><c>unequip</c>: takes weapons, shields and tools out of the active set - bare hands.</summary>
        private static string Unequip()
        {
            if (!PlayerAccess.TryGetPlayer(out Actor? player)) throw new InvalidOperationException("no player yet");

            EmptyHands(player.GetEquipmentModule());
            return "hands empty";
        }

        private static void EmptyHands(Actor.EquipmentModule equipment)
        {
            foreach (ActorEquipSlot slot in equipment.AllItemSlotsRef)
            {
                Il2CppDrova.Items.Item? worn = slot?.GetItemOnSlot();
                string? wornId = worn?.ReadableId;
                if (worn == null || wornId == null || !(wornId.StartsWith("weapon_") || wornId.StartsWith("tool_"))) continue;
                equipment.TryUnequipInActiveSet(worn);
            }
        }

        /// <summary><c>itemsearch &lt;fragment&gt;</c>: readable ids containing the fragment, at most 60.</summary>
        private static string ItemSearch(string fragment)
        {
            StringBuilder text = new();
            int found = 0;
            foreach (Il2CppDrova.Items.Item item in Resources.FindObjectsOfTypeAll<Il2CppDrova.Items.Item>())
            {
                string? id = item?.ReadableId;
                if (id == null || id.IndexOf(fragment, StringComparison.OrdinalIgnoreCase) < 0) continue;

                text.Append(id).Append(';');
                if (++found >= 60) break;
            }

            return found == 0 ? "none" : text.ToString();
        }

        /// <summary>
        /// <c>actlog start &lt;me|name fragment&gt;</c> records what that body plays. <c>actlog read</c> answers it as tokens
        /// joined by " > ": per action its bind and combo step ("PrimaryAttack.1:prefab"), "!charged" when the heavy override
        /// fired, or the prefab name for one no button started, plus "mode:X" per stance change. No "#", which scenarios read
        /// as a comment.
        /// </summary>
        private static string ActLog(string verb, string target)
        {
            if (verb == "read") return ActionLog.Count == 0 ? "none" : string.Join(" > ", ActionLog);
            if (verb == "brief") return ActLogBrief();
            if (verb != "start") throw new InvalidOperationException("actlog start <me|name> | actlog read | actlog brief");

            Actor? body = null;
            if (target == "me")
            {
                PlayerAccess.TryGetPlayer(out body);
            }
            else
            {
                foreach (Actor candidate in Resources.FindObjectsOfTypeAll<Actor>())
                {
                    if (candidate != null && candidate.gameObject.activeInHierarchy && candidate.name.Contains(target)) { body = candidate; break; }
                }
            }

            _logged = body ?? throw new InvalidOperationException("no body " + target);
            ActionLog.Clear();
            _loggedInstance = default;
            _loggedToken = null;
            _loggedCharged = false;
            _loggedMode = null;
            return "logging " + body.name;
        }

        /// <summary>
        /// The log without phases and hold times, compared across machines: hold times differ by a frame or two between a
        /// body and its copy, the sequence of actions must not.
        /// </summary>
        private static string ActLogBrief()
        {
            if (ActionLog.Count == 0) return "none";

            StringBuilder text = new();
            foreach (string entry in ActionLog)
            {
                int phases = entry.IndexOf('[');
                string brief = phases < 0 ? entry : entry.Substring(0, phases) + entry.Substring(entry.IndexOf(']') + 1);
                if (text.Length > 0) text.Append('>');
                text.Append(brief);
            }

            return text.ToString();
        }

        /// <summary>Where the player aims while set: facing, and the mouse point spells and shots are aimed at.</summary>
        private static Vector2? _aimAt;
        private static bool _lookHeld;

        /// <summary>How far a by-name target is looked for, short of the next Red Tower floor (about 3000 up).</summary>
        private const float ByNameRange = 2500f;

        /// <summary>An actor by "me", guid, or the start of an active object's name (a teammate's copy: DrovaCoop.Remote).</summary>
        private static Actor ResolveActor(string target)
        {
            if (target == "me") return PlayerAccess.TryGetPlayer(out Actor? player) ? player : throw new InvalidOperationException("no player yet");

            Actor? byGuid = Entities().GetActorFromGuid(target);
            if (byGuid != null) return byGuid;

            // By name: the nearest living match within ByNameRange, and the nearest dead one only when none lives.
            Vector2 origin = PlayerAccess.TryGetPlayer(out Actor? self) ? self.GetFeetPosition() : Vector2.zero;
            Actor? alive = null, dead = null;
            float aliveBest = float.MaxValue, deadBest = float.MaxValue;
            foreach (Actor candidate in Resources.FindObjectsOfTypeAll<Actor>())
            {
                // By its own name's start, or by its parent's exact name - dummies share one name ("FakeActor") and are
                // told apart only by the object they sit in (the Red Tower's tesla storages).
                if (candidate == null || !candidate.gameObject.activeInHierarchy) continue;
                if (!candidate.name.StartsWith(target, StringComparison.Ordinal)
                    && candidate.transform.parent?.name != target) continue;

                float distance = (candidate.GetFeetPosition() - origin).sqrMagnitude;
                if (distance > ByNameRange * ByNameRange) continue;
                bool isDead = candidate.GetHealth() != null && candidate.GetHealth().IsDead;
                if (!isDead && distance < aliveBest) { alive = candidate; aliveBest = distance; }
                if (isDead && distance < deadBest) { dead = candidate; deadBest = distance; }
            }

            return alive ?? dead ?? throw new InvalidOperationException($"no actor {target} within {ByNameRange}");
        }

        /// <summary>
        /// <c>health &lt;me|guid|name&gt; [cur|max|mark|lost]</c>: "current/max", and "dead" when it is. With "cur" or "max" that number alone,
        /// for >= checks. "lost" is the health lost since "mark" on the same target.
        /// </summary>
        private static string ActorHealth(string target, string part)
        {
            Health health = ResolveActor(target).GetHealth() ?? throw new InvalidOperationException("no health: " + target);
            if (part == "mark") HealthMarks[target] = health.CurHealth;
            if (part == "lost") return Format(HealthMarks.TryGetValue(target, out int marked) ? marked - health.CurHealth : 0);
            if (part == "cur") return Format(health.CurHealth);
            if (part == "max") return Format(health.MaxHealth);
            return Format(health.CurHealth) + "/" + Format(health.MaxHealth) + (health.IsDead ? " dead" : string.Empty);
        }

        /// <summary>
        /// <c>stats &lt;me|guid|name&gt;</c>: maximum health, resistances, damage bonus (points and factor), speeds and the damage of
        /// each attack of its items as "name=amount+type". The attack damage is before the actor's own bonus. An attack that grows with
        /// strength or mind ends in "*strength" or "*mind" and how strongly it does.
        /// </summary>
        private static string ActorStats(string target)
        {
            Actor actor = ResolveActor(target);
            AttributeStats stats = actor.GetStats();
            if (!DamageAccess.TryGetPhysicalDamageType(out DamageStatDesc? physical) || !DamageAccess.TryGetMagicalDamageType(out DamageStatDesc? magical))
            {
                throw new InvalidOperationException("no damage types yet");
            }

            string Value(GenericStatDesc? type) => type != null ? Format(stats.GetGenericStat(type).GetFloatValue()) : "-";
            GenericStatDesc? attackSpeed = Resources.FindObjectsOfTypeAll<GenericStatDesc>().FirstOrDefault(stat => stat.name == StatReadableIds.Combat.ActionSpeed);
            ActorSpeedData speed = actor.GetMovementModule()._speedData;

            string Amplifier(DamageStatDesc type) => Value(type.RelatedDamageFactor != null ? type.RelatedDamageFactor.RelatedAmplifier : null);
            DifficultyAccess.TryGetGameMode(out GameMode mode);
            Il2CppDrova.Items.Stats.StatContainer container = GlobalStatsSettings.GetStatContainer();

            SortedSet<string> hits = new(StringComparer.Ordinal);
            foreach (Actor.ActionModule.ActionDefinition action in actor.GetActionModule()._defaultActions)
            {
                AddActionHits(action.ActionPrefab, hits, new HashSet<IntPtr>());
            }
            foreach (ActorEquipSlot slot in actor.GetEquipmentModule().AllItemSlotsRef)
            {
                AddItemHits(slot.GetItemOnSlot(), hits);
            }
            foreach (Il2CppDrova.Items.ItemStack stack in actor.GetInventory().InventoryItems)
            {
                AddItemHits(stack.Item, hits);
            }

            return $"name={actor.name.Replace(" ", "_")} health={Format(actor.GetHealth().MaxHealth)} armor={Value(physical.RelatedResistanceType)} magicres={Value(magical.RelatedResistanceType)}"
                + $" physical={Value(physical)}x{Value(physical.RelatedDamageFactor)} magical={Value(magical)}x{Value(magical.RelatedDamageFactor)}"
                + $" move={Value(actor.GetMovementModule().GetMovementSpeedStat())} attack={Value(attackSpeed)} run={Format(speed.NormalRunSpeed)} combat={Format(speed.CombatSpeedFactor)}"
                + $" calc={physical.GetDmgCalc()},{magical.GetDmgCalc()} amplifier={Amplifier(physical)},{Amplifier(magical)} mode={mode} strength={Value(container.StrengthStat)}*{Format(container.StrengthGlobalScalingMultiplyer)} mind={Value(container.MindStat)}*{Format(container.MindGlobalScalingMultiplyer)}"
                + $" dex={Value(container.DexStat)} crit={Value(container.CritChanceStat)} exp={stats.ExpOnDead} hits={(hits.Count == 0 ? "none" : string.Join(";", hits))}";
        }

        private static void AddItemHits(Il2CppDrova.Items.Item? item, SortedSet<string> hits)
        {
            if (item == null) return;

            foreach (Il2CppDrova.Items.ItemBhvr_ABase behaviour in item.ItemBehaviours)
            {
                if (behaviour == null) continue;

                AddActionHits(behaviour.TryCast<Il2CppDrova.Items.ItemBhvr_ActorAction_FromPrefab>()?.ActionPrefab, hits, new HashSet<IntPtr>());

                Il2CppDrova.Items.ItemBhvr_EquipEffect_ActionBinding? binding = behaviour.TryCast<Il2CppDrova.Items.ItemBhvr_EquipEffect_ActionBinding>();
                if (binding == null) continue;
                foreach (Il2CppDrova.Items.ItemBhvr_EquipEffect_ActionBinding.ActionDefinition action in binding._actions) AddActionHits(action.ActionPrefab, hits, new HashSet<IntPtr>());
            }
        }

        /// <summary>The attack's own hits and those of its combo steps, which are separate actions and can lead back to the first.</summary>
        private static void AddActionHits(AA_ABase? action, SortedSet<string> hits, HashSet<IntPtr> seen)
        {
            if (action == null || !seen.Add(action.Pointer)) return;

            foreach (MonoBehaviour part in action.GetComponentsInChildren<MonoBehaviour>(true))
            {
                AddActionHits(part.TryCast<AA_Atk_BhvrChanges>()?._comboPrefab, hits, seen);

                AA_Trigger_Ability? charged = part.TryCast<AA_Trigger_Ability>();
                if (charged != null)
                {
                    // Its GetAbilities throws on an empty charge level.
                    foreach (ABI_Ability level in charged._chargeLevels) AddHit(level, hits);
                    continue;
                }

                Il2CppSystem.Collections.Generic.IEnumerable<ABI_Ability>? abilities = part.TryCast<IActorAbility>()?.GetAbilities();
                if (abilities == null) continue;
                foreach (ABI_Ability ability in new Il2CppSystem.Collections.Generic.List<ABI_Ability>(abilities)) AddHit(ability, hits);
            }
        }

        private static void AddHit(ABI_Ability? ability, SortedSet<string> hits)
        {
            string damage = ability != null ? Damage(ability) : string.Empty;
            if (damage.Length > 0) hits.Add(ability!.name.Replace(" ", "_") + "=" + damage);
        }

        /// <summary>
        /// <c>gamemode &lt;Default|Insane_Classic|...&gt;</c>: puts the loaded savegame into that mode. Bodies that spawn afterwards use its values.
        /// </summary>
        private static string SetGameMode(string name)
        {
            if (!Enum.TryParse(name, true, out GameMode mode)) throw new InvalidOperationException("no game mode " + name);

            Il2Cpp.SavegameDataExtensions.SetGameMode(Il2CppDrova.Saveables.Savegame.Current.Data, mode);
            DifficultyAccess.TryGetGameMode(out GameMode current);
            return "mode=" + current;
        }

        /// <summary>What an ability deals to the player: its own list for that when it has one, the general one otherwise.</summary>
        private static string Damage(ABI_Ability ability)
        {
            foreach (string key in new[] { "Dmg_Properties_NPCs", "Dmg_Properties" })
            {
                if (!AbilityDataAccess.TryGet(ability, key, out ABIBaseData? data)) continue;

                Il2CppSystem.Collections.Generic.List<ABI_Ability.DamageInfo>? list = data.GetValue()?.TryCast<Il2CppSystem.Collections.Generic.List<ABI_Ability.DamageInfo>>();
                if (list == null || list.Count == 0) continue;

                List<string> parts = new();
                foreach (ABI_Ability.DamageInfo damage in list)
                {
                    parts.Add(Format(damage.Value) + (damage.DamageStat != null ? damage.DamageStat.name : "?"));
                }
                return string.Join("+", parts) + Scaling(ability, "Dmg_ScaleWithStrength", "*strength") + Scaling(ability, "Dmg_ScaleWithMind", "*mind");
            }
            return string.Empty;
        }

        private static string Scaling(ABI_Ability ability, string key, string label)
        {
            if (!AbilityDataAccess.TryGet(ability, key, out ABIBaseData? data) || !AbilityDataAccess.TryGetBool(data, out bool isScaled) || !isScaled) return string.Empty;

            float strength = 1f;
            if (AbilityDataAccess.TryGet(ability, key + "_Mult", out ABIBaseData? multiplier)) AbilityDataAccess.TryGetFloat(multiplier, out strength);
            return label + Format(strength);
        }

        /// <summary><c>effects &lt;me|guid|name&gt;</c>: the status effects on that body, by name, or "none".</summary>
        private static string Effects(string target)
        {
            Il2CppDrova.StatusEffects.StatusEffectHandler? handler = ResolveActor(target).GetStatusEffectHandler();
            if (handler == null || handler.SourceToEffectMap == null) return "none";

            List<string> names = new();
            foreach (Il2CppSystem.Collections.Generic.KeyValuePair<Il2CppDrova.StatusEffects.IStatusEffectSource, Il2CppSystem.Collections.Generic.List<Il2CppDrova.StatusEffects.StatusEffect>> pair in handler.SourceToEffectMap)
            {
                if (pair.Value == null) continue;
                foreach (Il2CppDrova.StatusEffects.StatusEffect effect in pair.Value)
                {
                    if (effect != null) names.Add(effect.name.Replace("(Clone)", string.Empty).Replace(" ", "_"));
                }
            }

            return names.Count == 0 ? "none" : string.Join(";", names);
        }

        /// <summary><c>actors [range]</c>: the living bodies near the player, nearest first, as "name@distance:health" - to find what a
        /// summon or a spawn is called before asserting on it. <c>actors range name</c> counts the bodies whose name contains it.</summary>
        private static string Actors(float range, string? countFragment)
        {
            if (!PlayerAccess.TryGetPlayer(out Actor? player)) throw new InvalidOperationException("no player yet");

            List<(float Distance, string Text)> found = new();
            foreach (Actor actor in UnityEngine.Object.FindObjectsOfType<Actor>())
            {
                if (actor == null || actor.Pointer == player.Pointer || !actor.IsInitialized) continue;

                float distance = (actor.GetFeetPosition() - player.GetFeetPosition()).magnitude;
                if (distance > range) continue;

                Health? health = actor.GetHealth();
                found.Add((distance, actor.name.Replace(" ", "_") + "@" + Format(distance) + ":" + (health == null ? "-" : Format(health.CurHealth))));
            }

            if (countFragment != null)
            {
                return found.Count(entry => entry.Text.Contains(countFragment, StringComparison.OrdinalIgnoreCase)).ToString();
            }

            found.Sort((x, y) => x.Distance.CompareTo(y.Distance));
            return found.Count == 0 ? "none" : string.Join(";", found.Take(40).Select(entry => entry.Text));
        }

        /// <summary>
        /// <c>effect list &lt;fragment&gt;</c> names the status effects the game knows that contain it; <c>effect add
        /// &lt;name&gt; [target]</c> puts one on this player or another body as if something had just applied it.
        /// </summary>
        private static string Effect(string verb, string name, string target)
        {
            if (verb == "list")
            {
                List<string> names = new();
                foreach (Il2CppDrova.StatusEffects.StatusEffect effect in Resources.FindObjectsOfTypeAll<Il2CppDrova.StatusEffects.StatusEffect>())
                {
                    if (effect != null && effect.name.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0 && !names.Contains(effect.name)) names.Add(effect.name);
                    if (names.Count >= 40) break;
                }

                return names.Count == 0 ? "none" : string.Join(";", names);
            }

            if (verb != "add" && verb != "remove") throw new InvalidOperationException("effect list <fragment> | effect add|remove <name> [target]");
            Actor actor = ResolveActor(target);

            foreach (Il2CppDrova.StatusEffects.StatusEffect effect in Resources.FindObjectsOfTypeAll<Il2CppDrova.StatusEffects.StatusEffect>())
            {
                if (effect == null || effect.name != name) continue;

                // The way the game's own cures take one off: every stack, through RemoveAllEffects.
                if (verb == "remove")
                {
                    Il2CppSystem.Collections.Generic.List<Il2CppDrova.StatusEffects.StatusEffect> one = new();
                    one.Add(effect);
                    actor.GetStatusEffectHandler().RemoveAllEffects(one);
                    return "removed " + name;
                }

                actor.GetStatusEffectHandler().AddEffectFromSource(effect);
                return "added " + name;
            }

            throw new InvalidOperationException("no status effect " + name);
        }

        /// <summary>
        /// <c>talents &lt;me|guid|name&gt; [fragment]</c>: the talents that body has learned, by asset name (count first).
        /// <c>talent learn &lt;name&gt;</c> and <c>talent list &lt;fragment&gt;</c> for this player.
        /// </summary>
        private static string Talents(string target, string fragment)
        {
            Actor actor = ResolveActor(target);
            if (actor.TalentActorModule is not { } module) return "no talent module";

            Il2CppDrova.Talent.TalentActorModule? talents = module.TryCast<Il2CppDrova.Talent.TalentActorModule>();
            if (talents == null || talents._learnedTalents == null) return "0";

            List<string> names = new();
            foreach (string guid in talents._learnedTalents)
            {
                string name = TalentName(guid) ?? guid;
                if (fragment.Length == 0 || name.IndexOf(fragment, StringComparison.OrdinalIgnoreCase) >= 0) names.Add(name);
            }

            names.Sort(StringComparer.Ordinal);
            return names.Count + (names.Count == 0 ? string.Empty : " " + string.Join(";", names));
        }

        private static string Talent(string verb, string name)
        {
            if (verb == "list")
            {
                List<string> names = new();
                foreach (Il2CppDrova.Talent.TalentContainer container in Resources.FindObjectsOfTypeAll<Il2CppDrova.Talent.TalentContainer>())
                {
                    if (container != null && container.name.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0 && !names.Contains(container.name)) names.Add(container.name);
                    if (names.Count >= 60) break;
                }

                return names.Count == 0 ? "none" : string.Join(";", names);
            }

            // The talent the game asks for before a guard may open its perfect-block window.
            if (verb == "perfect")
            {
                Il2CppDrova.Talent.TalentContainer? perfect = Il2CppDrova.GlobalAssetsGameHandler.TryGet()?.PerfectBlockTalent;
                return perfect == null ? "none" : perfect.name;
            }

            if (verb != "learn" && verb != "canlearn") throw new InvalidOperationException("talent list <fragment> | talent learn <name> | talent canlearn <name> | talent perfect");
            if (!PlayerAccess.TryGetPlayer(out Actor? player)) throw new InvalidOperationException("no player yet");

            foreach (Il2CppDrova.Talent.TalentContainer container in Resources.FindObjectsOfTypeAll<Il2CppDrova.Talent.TalentContainer>())
            {
                if (container == null || container.name != name) continue;

                Il2CppDrova.Talent.TalentActorModule module = player.TalentActorModule.TryCast<Il2CppDrova.Talent.TalentActorModule>()!;

                // The game's own check, prerequisites in the talent graph included. learn below skips it.
                if (verb == "canlearn") return module.CanLearnTalent(container.GUID) ? "yes" : "no";

                module.LearnTalentIntern(container.GUID, false);
                return "learned " + name;
            }

            throw new InvalidOperationException("no talent " + name);
        }

        private static string? TalentName(string guid)
        {
            foreach (Il2CppDrova.Talent.TalentContainer container in Resources.FindObjectsOfTypeAll<Il2CppDrova.Talent.TalentContainer>())
            {
                if (container != null && container.GUID == guid) return container.name;
            }

            return null;
        }

        /// <summary>
        /// <c>objects &lt;fragment&gt; [list]</c>: how many active objects have that in their name - a spell's effects,
        /// summons. With <c>list</c>: every loaded match, inactive ones too, as <c>parent/name=1|0</c> (active in the
        /// hierarchy) - scenery and routine containers switched by gvars.
        /// </summary>
        private static string Objects(string fragment, bool list)
        {
            int count = 0;
            List<string> found = new();
            foreach (Transform transform in UnityEngine.Object.FindObjectsOfType<Transform>(list))
            {
                if (transform == null || transform.name.IndexOf(fragment, StringComparison.OrdinalIgnoreCase) < 0) continue;

                count++;
                if (found.Count < 40) found.Add((transform.parent != null ? transform.parent.name + "/" : "") + transform.name + "=" + (transform.gameObject.activeInHierarchy ? 1 : 0));
            }

            return list ? count + " " + string.Join(";", found) : count.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// <c>look &lt;x,y|me|guid|name|off&gt;</c>: faces the player that way and aims there - spells and shots aim at
        /// the mouse, so the mouse point is held there too - until <c>look off</c>.
        /// </summary>
        private static string Look(string target)
        {
            _lookHeld = target != "off";
            if (target == "off")
            {
                _aimAt = null;
                return "aim released";
            }

            string[] xy = target.Split(',');
            _aimAt = xy.Length == 2 && float.TryParse(xy[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float x)
                && float.TryParse(xy[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float y)
                ? new Vector2(x, y)
                : ResolveActor(target).GetFeetPosition();

            if (PlayerAccess.TryGetPlayer(out Actor? player)) player.GetLookModule().LookAtPosInstant(_aimAt.Value);
            return "aiming at " + Format(_aimAt.Value.x) + "," + Format(_aimAt.Value.y);
        }

        /// <summary>Holds the facing while aimed: the look input would turn the player back to the mouse every frame.</summary>
        private static bool LookInputPrefix()
        {
            if (_aimAt is not { } aim) return true;
            if (PlayerAccess.TryGetPlayer(out Actor? player)) player.GetLookModule().LookAtPosInstant(aim);
            return false;
        }

        /// <summary>Holds the mouse point on the aim after the camera handler read the real mouse.</summary>
        private static void MousePointPostfix()
        {
            if (_aimAt is { } aim) CameraGameHandler._mouseWorldPos2D = aim;
        }

        private static bool _agentReleasing;

        /// <summary>
        /// Keeps a held button held. The combat input lets go of every button not physically down each frame, and the
        /// desktop's keyboard is off. While the agent holds anything, only its own release reaches the player's actions.
        /// </summary>
        private static bool HeldReleasePrefix(AA_ABase __instance)
        {
            if (_agentReleasing || _releases.Count == 0) return true;
            if (!PlayerAccess.TryGetPlayer(out Actor? player) || __instance == null) return true;

            Actor? owner = __instance.GetActor();
            return owner == null || owner.Pointer != player.Pointer;
        }

        private static void TickActions()
        {
            float now = Time.unscaledTime;

            if ((_releases.Count > 0 || _presses.Count > 0 || _itemEnds.Count > 0) && PlayerAccess.TryGetPlayer(out Actor? player))
            {
                for (int i = 0; i < _presses.Count; i++)
                {
                    if (_presses[i].At > now) continue;
                    StartPress(player, _presses[i].Bind, _presses[i].Hold);
                    _presses.RemoveAt(i--);
                }

                for (int i = _releases.Count - 1; i >= 0; i--)
                {
                    if (_releases[i].At > now) continue;

                    _agentReleasing = true;
                    try
                    {
                        player.GetActionModule().TryReleaseAction(_releases[i].Bind);
                    }
                    finally
                    {
                        _agentReleasing = false;
                    }

                    _releases.RemoveAt(i);
                }

                for (int i = _itemEnds.Count - 1; i >= 0; i--)
                {
                    if (_itemEnds[i].At > now) continue;
                    _itemEnds[i].Item.EndUseItem(player);
                    _itemEnds.RemoveAt(i);
                }
            }

            RecordAction();
        }

        private static void RecordAction()
        {
            if (_logged == null) return;
            if (_logged.WasCollected || _logged.gameObject == null) { _logged = null; return; }

            string mode = _logged.GetInteractionModule()?.CurrentMode.ToString() ?? "-";
            if (mode != _loggedMode)
            {
                if (_loggedMode != null) ActionLog.Add("mode:" + mode);
                _loggedMode = mode;
            }

            Actor.ActionModule module = _logged.GetActionModule();
            AA_ABase? current = module != null && module.HasCurrentAction ? module.CurrentAction : null;
            // A pooled instance is reused: a second swing can be the same object started again, told apart
            // only by its use counter.
            (IntPtr, int, int) instance = current == null ? default : (current.Pointer, current.UsageCounter, current.ComboCount);

            if (instance != _loggedInstance)
            {
                FlushAction();
                _loggedInstance = instance;
                _loggedToken = current == null ? null : Describe(module!, current);
                _loggedCharged = false;
                _loggedPhases = string.Empty;
                _loggedHold = 0f;
            }

            AA_AttackAction? attack = current?.TryCast<AA_AttackAction>();
            if (attack != null)
            {
                if (attack.IsAttackOverriden) _loggedCharged = true;
                if (attack.CurrentPhase == AA_AttackAction.Phase.Hold) _loggedHold += Time.unscaledDeltaTime;

                // One letter per phase entered: a tap runs A-S-K-L-R, a hold waits in H.
                char phase = attack.CurrentPhase == AA_AttackAction.Phase.None ? '-' : attack.CurrentPhase.ToString()[0];
                if (_loggedPhases.Length == 0 || _loggedPhases[^1] != phase) _loggedPhases += phase;
            }
        }

        private static void FlushAction()
        {
            if (_loggedToken == null) return;
            // How long the swing was held, to a tenth: a tap and a charge are the same action and differ only here.
            string token = _loggedPhases.Length > 0
                ? _loggedToken + "[" + _loggedPhases + " hold=" + _loggedHold.ToString("0.0", CultureInfo.InvariantCulture) + "]"
                : _loggedToken;
            ActionLog.Add(_loggedCharged ? token + "!charged" : token);
            _loggedToken = null;
        }

        /// <summary>The bind an action came from - through its combo root, as the co-op mod matches it - and its combo step; else its item or its name.</summary>
        private static string Describe(Actor.ActionModule module, AA_ABase current)
        {
            AA_ABase root = current.RootActionInstance;
            foreach (Actor.ActionModule.EActionBind bind in Enum.GetValues<Actor.ActionModule.EActionBind>())
            {
                if (bind == Actor.ActionModule.EActionBind.None) continue;
                AA_ABase bound = module.GetBindedPrefabAction(bind);
                if (bound == null) continue;

                if (bound.Pointer == current.Prefab?.Pointer || bound.Pointer == current.Pointer
                    || (root != null && (bound.Pointer == root.Prefab?.Pointer || bound.Pointer == root.Pointer)))
                {
                    // The prefab too: a charged swing is its own action, told apart from a tap only by name.
                    return bind + "." + current.ComboCount.ToString(CultureInfo.InvariantCulture) + ":" + Name(current.Prefab ?? current);
                }
            }

            // By prefab, not by the item it came from: a teammate's copy starts some of these (a sling's load)
            // from the prefab alone, and the two must read the same.
            return Name(current.Prefab ?? current);
        }

        /// <summary>
        /// The weather as the game holds it: the five levels (0-3), whether the updater runs and lerps, how many things
        /// lock it, and the fog effect's live percentage.
        /// </summary>
        private static string Weather()
        {
            if (!Il2CppDrova.Weather.WeatherGameHandler.TryGet(out Il2CppDrova.Weather.WeatherGameHandler handler) || handler == null) return "no weather handler";

            Il2CppDrova.Weather.WeatherStateUpdater updater = handler.StateUpdater;
            Il2Cpp.WeatherState? state = updater?.CurState;
            if (updater == null || state == null) return "no weather state";

            string[] names = ["cloud", "wind", "rain", "thunder", "fog"];
            StringBuilder text = new();
            for (int index = 0; index < names.Length && index < state.ParamCount; index++)
            {
                // One decimal: the levels are whole steps, and a transition settles a hair short of one (1.99 for 2).
                text.Append(names[index]).Append('=').Append(state.GetParamValue(index).ToString("0.#", CultureInfo.InvariantCulture)).Append(' ');
            }

            float fogPercent = handler.TryGetWeatherEffect(out Il2CppDrova.Weather.WeatherEffect_Fog fog) && fog != null ? fog.CurPercent : -1f;
            text.Append("enabled=").Append(updater._isEnabled ? 1 : 0)
                .Append(" lerping=").Append(updater.Lerper != null && updater.Lerper.IsLerping ? 1 : 0)
                .Append(" locks=").Append(updater._weatherLocks?.Count ?? 0)
                .Append(" fogpct=").Append(Format(fogPercent));
            return text.ToString();
        }

        /// <summary>
        /// <c>worldevent</c>: the running global and regional events and the registered global ones. <c>worldevent start &lt;name&gt;</c>:
        /// starts the global event named like that, ending a running one. <c>worldevent stop</c>: ends it. <c>worldevent region &lt;Region,Region,...&gt;</c>: starts the
        /// first of those regions' events that survives its start (a pool's skip roll ends it at once).
        /// </summary>
        private static string WorldEvent(string[] parts)
        {
            WorldEvents.WorldEventSystemManager manager = WorldEvents.WorldEventSystemManager.Instance
                ?? throw new InvalidOperationException("no world event system yet");
            string op = parts.Length > 1 ? parts[1] : string.Empty;

            if (op == "start")
            {
                string name = Arg(parts, 2);
                WorldEvents.IWorldEvent picked = WorldEvents.WorldEventSystemManager.WorldEvents.FirstOrDefault(e => e.ToString()!.Contains(name, StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidOperationException("no global event named like " + name);
                if (manager.CurrentEvent != null) manager.EndEvent();
                manager.StartEvent(picked);

                // StartEvent declines quietly (player dead or teleporting); a scenario must not read that as a start.
                return manager.CurrentEvent == picked ? "started " + picked : throw new InvalidOperationException(picked + " did not start");
            }

            if (op == "stop")
            {
                manager.EndEvent();
                return "stopped";
            }

            if (op == "region")
            {
                foreach (string name in Arg(parts, 2).Split(','))
                {
                    if (!Enum.TryParse(name, out Region region) || !WorldEvents.RegionalEventRegistry.TryGetEvents(region, out List<WorldEvents.Regional.ARegionalEvent>? events)) continue;
                    foreach (WorldEvents.Regional.ARegionalEvent regional in events)
                    {
                        // Started again it would spawn a second time over a coroutine nothing can stop.
                        if (regional.IsRunning) continue;
                        regional.StartEvent();
                        if (regional.IsRunning) return "started " + region;
                    }
                }

                return "none started";
            }

            List<Region> here = new();
            RegionAccess.GetCurrentRegions(here);
            return "here=" + string.Join(",", here) + " current=" + (manager.CurrentEvent?.ToString() ?? "none") + " global=" + string.Join(",", WorldEvents.WorldEventSystemManager.WorldEvents)
                + " regional=" + string.Join(",", manager.RegionalEvents.Where(e => e.IsRunning).Select(e => e.Region));
        }

        /// <summary>
        /// <c>loot &lt;quick 0|1&gt; &lt;pickups 0|1&gt; &lt;bodies 0|1&gt; [rarity] [range]</c>: sets <see cref="AutoLoot"/>.
        /// Without arguments: the nearest loot the player may take.
        /// </summary>
        private static string LootOptions(string[] parts)
        {
            if (parts.Length > 3)
            {
                Item.ItemRarity rarity = parts.Length > 4 ? (Item.ItemRarity)Int(parts, 4) : Item.ItemRarity.Common;
                AutoLoot.IsQuickLootOn = parts[1] == "1";
                AutoLoot.TakesPickups = parts[2] == "1";
                AutoLoot.LootsBodies = parts[3] == "1";
                AutoLoot.LowestRarity = rarity;
                AutoLoot.Range = parts.Length > 5 ? Float(parts, 5) : null;
                return "set";
            }

            string pickup = LootAccess.TryFindNearest(LootKind.Pickup, out InteractableTrigger? near, AutoLoot.Range) ? near.transform.parent.name : "none";
            string body = LootAccess.TryFindNearest(LootKind.Body, out near, AutoLoot.Range) ? near.transform.parent.name : "none";
            return $"pickup={pickup} body={body} known={LootAccess.KnownCount} " +
                $"quick={AutoLoot.IsQuickLootOn} pickups={AutoLoot.TakesPickups} bodies={AutoLoot.LootsBodies} rarity={AutoLoot.LowestRarity} range={AutoLoot.Range}";
        }

        /// <summary><c>gamemenu [Inventory|Journal|Talents|Abilities|Map]</c>: opens the game menu there, or closes it.</summary>
        private static string GameMenu(string? category)
        {
            GUI_Window_GameMenu menu = GUIGameHandler.TryGet().GetPlayerGamePanel();
            if (category == null)
            {
                menu.CloseWindow();
                return "closed";
            }

            if (!menu.IsWindowOpen) menu.ShowWindow();
            menu.ChangePanel((int)Enum.Parse<GUI_Window_GameMenu.ECategories>(category, ignoreCase: true));
            return "open " + category;
        }

        /// <summary><c>scroll &lt;0..1&gt;</c>: scrolls every visible list, 1 is the top.</summary>
        private static string Scroll(float position)
        {
            // A list scrolls back to its selected row.
            EventSystem.current.SetSelectedGameObject(null);
            int count = 0;
            foreach (ScrollRect list in UnityEngine.Object.FindObjectsOfType<ScrollRect>())
            {
                list.verticalNormalizedPosition = position;
                count++;
            }
            return count.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// <c>pad &lt;up|down|left|right|submit|cancel|next|prev|look&gt;</c>: sends the selected UI element what the game's input
        /// module sends it for a gamepad. <c>next</c> and <c>prev</c> are the shoulder buttons, which change the tab.
        /// Answers what is selected afterwards. <c>pad connect</c> adds a gamepad for the actions of mods, <c>pad press
        /// &lt;control&gt;</c> presses and releases a button of it, <c>pad rows</c> lists what each row of the open tab selects.
        /// </summary>
        private static string Pad(string button, string control)
        {
            if (button == "connect")
            {
                UnityEngine.InputSystem.InputSystem.AddDevice("Gamepad");
                return "gamepad=" + (UnityEngine.InputSystem.Gamepad.current != null ? 1 : 0);
            }
            if (button == "press")
            {
                UnityEngine.InputSystem.InputControl pressed = UnityEngine.InputSystem.Gamepad.current[control];
                UnityEngine.InputSystem.InputControlExtensions.QueueValueChange(pressed.Cast<UnityEngine.InputSystem.InputControl<float>>(), 1f);
                UnityEngine.InputSystem.InputControlExtensions.QueueValueChange(pressed.Cast<UnityEngine.InputSystem.InputControl<float>>(), 0f, Time.realtimeSinceStartupAsDouble + 0.1);
                return "pressed " + pressed.path;
            }
            if (button == "rows")
            {
                return string.Join(";", UnityEngine.Object.FindObjectsOfType<Il2CppDrova.GUI.Options.GUI_OptionsRow>().Select(row =>
                {
                    Selectable selectable = row.GetSelectable();
                    string title = row._optionsName != null ? row._optionsName.text : "-";
                    return selectable == null ? $"{title}=none"
                        : $"{title}={selectable.transform.parent.name}/{selectable.name},active={(selectable.isActiveAndEnabled ? 1 : 0)},interactable={(selectable.interactable ? 1 : 0)}";
                }));
            }

            EventSystem events = EventSystem.current;
            GameObject selected = events.currentSelectedGameObject;
            if (button is "next" or "prev")
            {
                Il2CppDrova.GUI.GUI_Window_ATabManager tabs = UnityEngine.Object.FindObjectsOfType<Il2CppDrova.GUI.GUI_Window_ATabManager>()
                    .FirstOrDefault(window => window.IsWindowOpen) ?? throw new InvalidOperationException("no window with tabs is open");
                tabs.ChangeSelectedPanel(tabs._currentPanelIndex, button == "next" ? 1 : -1);
                return "tab " + tabs._currentPanelIndex;
            }
            if (button != "look" && selected == null) throw new InvalidOperationException("nothing is selected");

            if (button == "submit") ExecuteEvents.Execute(selected, new BaseEventData(events), ExecuteEvents.submitHandler);
            else if (button == "cancel") ExecuteEvents.Execute(selected, new BaseEventData(events), ExecuteEvents.cancelHandler);
            else if (button != "look")
            {
                MoveDirection direction = Enum.Parse<MoveDirection>(button, true);
                Vector2 vector = direction switch
                {
                    MoveDirection.Up => Vector2.up,
                    MoveDirection.Down => Vector2.down,
                    MoveDirection.Left => Vector2.left,
                    _ => Vector2.right
                };
                ExecuteEvents.Execute(selected, new AxisEventData(events) { moveDir = direction, moveVector = vector }, ExecuteEvents.moveHandler);
            }
            return DescribeSelected(events.currentSelectedGameObject);
        }

        private static string DescribeSelected(GameObject? selected)
        {
            if (selected == null) return "selected=none";

            Il2CppDrova.GUI.Options.GUI_OptionsRow row = selected.GetComponentInParent<Il2CppDrova.GUI.Options.GUI_OptionsRow>(true);
            string title = row != null && row._optionsName != null ? row._optionsName.text : "-";
            string value = selected.TryGetComponent(out Slider slider) ? Format(slider.value)
                : selected.TryGetComponent(out TMP_Dropdown dropdown) ? dropdown.captionText.text
                : selected.TryGetComponent(out Toggle toggle) ? toggle.isOn.ToString()
                : selected.GetComponentInChildren<TextMeshProUGUI>() is { } label && label != null ? label.text : "-";

            ScrollRect list = selected.GetComponentInParent<ScrollRect>();
            string visible = "-";
            if (list != null && list.viewport != null)
            {
                Vector3 local = list.viewport.InverseTransformPoint(selected.transform.position);
                visible = list.viewport.rect.yMin <= local.y && local.y <= list.viewport.rect.yMax ? "1" : "0";
            }
            return $"selected={selected.transform.parent.name}/{selected.name} row=[{title}] value=[{value}] visible={visible}";
        }

        /// <summary>
        /// <c>explorer on|off</c>: shows or hides UnityExplorer. While it is shown the game cannot select any UI element.
        /// </summary>
        private static string ShowExplorer(bool isShown)
        {
            // Reflection, since the API must not depend on a developer tool.
            Type manager = Type.GetType("UnityExplorer.UI.UIManager, UnityExplorer.ML.IL2CPP.CoreCLR")
                ?? throw new InvalidOperationException("UnityExplorer is not installed");
            manager.GetProperty("ShowMenu")!.SetValue(null, isShown);
            return isShown ? "shown" : "hidden";
        }

        /// <summary>
        /// <c>typein &lt;name frag&gt; [text]</c>: selects an active text field and replaces its text, as typing would. Without a
        /// text it only tells the state of the field and whether the game listens to its keys.
        /// </summary>
        private static string TypeIn(string fragment, string text)
        {
            TMP_InputField field = UnityEngine.Object.FindObjectsOfType<TMP_InputField>()
                .FirstOrDefault(found => found.name.Contains(fragment, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException("no active text field named like " + fragment);
            if (text.Length > 0)
            {
                field.Select();
                field.ActivateInputField();
                field.text = text;
            }
            GameObject selected = EventSystem.current.currentSelectedGameObject;
            return $"text={field.text} focused={(field.isFocused ? 1 : 0)} gamekeys={(InputSystem.CanHandleButtons() ? 1 : 0)} " +
                $"selected={(selected != null ? selected.name : "none")}";
        }

        /// <summary><c>uitree &lt;name frag&gt; [depth]</c>: an active UI object with its children, their sizes and positions.</summary>
        private static string UiTree(string fragment, int depth)
        {
            RectTransform root = UnityEngine.Object.FindObjectsOfType<RectTransform>()
                .FirstOrDefault(rect => rect.name.Contains(fragment, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException("no active UI object named like " + fragment);
            StringBuilder text = new();
            Append(root, 0);
            return text.ToString();

            void Append(RectTransform rect, int level)
            {
                Vector2 size = rect.rect.size;
                Vector3 position = rect.position;
                text.Append(level).Append(' ').Append(rect.name).Append($" {size.x:0}x{size.y:0}@{position.x:0},{position.y:0};");
                for (int index = 0; level < depth && index < rect.childCount && text.Length < 8000; index++)
                {
                    RectTransform? child = rect.GetChild(index).TryCast<RectTransform>();
                    if (child != null && child.gameObject.activeInHierarchy) Append(child, level + 1);
                }
            }
        }

        /// <summary>What 1000 searches for loot allocate, on the heap of .NET and on that of the game. Stand where no loot is in reach.</summary>
        private static string LootBench()
        {
            LootAccess.TryFindNearest(LootKind.Pickup, out _);
            LootAccess.TryFindNearest(LootKind.Body, out _);
            System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
            long managed = GC.GetAllocatedBytesForCurrentThread();
            long game = IL2CPP.il2cpp_gc_get_used_size();
            bool isFound = false;
            for (int run = 0; run < 1000; run++)
            {
                isFound |= LootAccess.TryFindNearest(LootKind.Pickup, out _) | LootAccess.TryFindNearest(LootKind.Body, out _);
            }
            watch.Stop();
            managed = GC.GetAllocatedBytesForCurrentThread() - managed;
            game = IL2CPP.il2cpp_gc_get_used_size() - game;
            return $"net={managed} game={game} us={watch.Elapsed.TotalMilliseconds:0.0} known={LootAccess.KnownCount} found={(isFound ? 1 : 0)}";
        }

        /// <summary>
        /// Foglet fog patches within range of the player: mode, defeated, whether the player is inside, and how many of its
        /// foglets are spawned, active and alive.
        /// </summary>
        private static string Foglets(float range)
        {
            if (!PlayerAccess.TryGetPlayer(out Actor? player)) return "no player";

            Vector3 at = player.transform.position;
            StringBuilder text = new();
            int found = 0;

            foreach (Il2CppDrova.Weather.Fog.FogletFogBhvr patch in UnityEngine.Object.FindObjectsOfType<Il2CppDrova.Weather.Fog.FogletFogBhvr>())
            {
                if (patch == null || Vector2.Distance(patch.transform.position, at) > range) continue;

                int spawned = 0, active = 0, alive = 0;
                foreach (Actor foglet in patch._fogletInstances)
                {
                    if (foglet == null) continue;
                    spawned++;
                    if (foglet.IsActiveInGame) active++;
                    if (!foglet.IsDead()) alive++;
                }

                found++;
                text.Append(patch.name).Append(" mode=").Append(patch._mode).Append(" defeated=").Append(patch._defeated ? 1 : 0)
                    .Append(" inside=").Append(patch._isPlayerInside ? 1 : 0).Append(" spawned=").Append(spawned)
                    .Append(" active=").Append(active).Append(" alive=").Append(alive)                    .Append(" dist=").Append(Format(Vector2.Distance(patch.transform.position, at)))
                    .Append(" at=").Append(Format(patch.transform.position.x)).Append(',').Append(Format(patch.transform.position.y)).Append("; ");
            }

            return found + " patch(es) " + text;
        }

        /// <summary>
        /// The merchant window, driven as a player would: <c>merchant</c> describes it, <c>merchant take|give &lt;item&gt; [n]</c>
        /// puts n of an item from the trader's side (take) or the player's side (give) on the table, <c>merchant accept</c>
        /// presses Trade, <c>merchant close</c> closes the window.
        /// </summary>
        private static string Merchant(string verb, string readableId, int amount)
        {
            // Found, not asked for: the handler's getter builds a window when there is none.
            Il2CppDrova.GUI.GUI_Window_Merchant? window = UnityEngine.Object.FindObjectOfType<Il2CppDrova.GUI.GUI_Window_Merchant>();
            if (window == null || !window.IsWindowOpen || window._marketPlace == null) return "open=0";

            Il2CppTradingSystem.MarketPlace market = window._marketPlace;
            switch (verb)
            {
                case "":
                    return "open=1 trader=" + DescribeTrader(market.GetTraderLeft()) + " player=" + DescribeTrader(market.GetTraderRight())
                        + " table=" + Format(market.GetGrabTableBoardValueLeft()) + "/" + Format(market.GetGrabTableBoardValueRight());

                case "take":
                case "give":
                    Il2CppTradingSystem.Services.ITrader side = verb == "take" ? market.GetTraderLeft() : market.GetTraderRight();
                    string wanted = ResolveItem(readableId).ReadableId;
                    foreach (Il2CppTradingSystem.ItemContainers.IItemContainer container in side.GetAllItems())
                    {
                        if (container?.GetItem()?.ReadableId != wanted) continue;

                        Il2CppTradingSystem.ItemContainers.ItemTraderStack stack = new(container, amount);
                        Il2CppTradingSystem.ResultState result = verb == "take" ? market.AddItemToGrabTableFromLeft(stack) : market.AddItemToGrabTableFromRight(stack);
                        window.RefreshGUI();
                        return verb + " " + readableId + ": " + result.ResultType;
                    }

                    return "no " + readableId + " on that side";

                case "accept":
                    window.Accept();
                    return "accepted";

                case "close":
                    window.CloseWindow();
                    return "closed";
            }

            return "unknown merchant verb " + verb;

            static string DescribeTrader(Il2CppTradingSystem.Services.ITrader trader)
            {
                StringBuilder text = new();
                foreach (Il2CppTradingSystem.ItemContainers.IItemContainer container in trader.GetAllItems())
                {
                    string? id = container?.GetItem()?.ReadableId;
                    if (id != null) text.Append(id).Append(':').Append(container!.GetAmount()).Append(';');
                }

                return text.Length == 0 ? "none" : text.ToString();
            }
        }

        private static string Opened(GUIGameHandler gui)
        {
            gui.ShowPauseMenu();
            return "pause menu open";
        }

        /// <summary>Presses an active UI button by its GameObject name - a menu button a mod added, say.</summary>
        private static string Click(string name)
        {
            GameObject found = GameObject.Find(name);
            UnityEngine.UI.Button? button = found != null ? found.GetComponent<UnityEngine.UI.Button>() : null;
            if (button == null) return "no active button " + name;
            if (!button.interactable) return "not interactable " + name;

            button.onClick.Invoke();
            return "clicked " + name;
        }

        /// <summary>
        /// <c>popup [yes|no]</c>: the open confirm popup's text, or presses its button. Some dialogues wait on one
        /// (the Red Tower's "no going back").
        /// </summary>
        private static string Popup(string answer)
        {
            foreach (Il2CppDrova.GUI.GUI_Window_ConfirmPopUp popup in UnityEngine.Object.FindObjectsOfType<Il2CppDrova.GUI.GUI_Window_ConfirmPopUp>())
            {
                if (popup == null || !popup.gameObject.activeInHierarchy) continue;

                string text = popup._descriptionText != null ? popup._descriptionText.text : "-";
                if (answer.Length == 0) return text.Replace(' ', '_');

                UnityEngine.UI.Button? button = answer == "no" ? popup._noButton : popup._yesButton;
                if (button == null) throw new InvalidOperationException("this popup has no " + answer + " button");

                button.onClick.Invoke();
                return "pressed " + answer;
            }

            if (answer.Length == 0) return "none";
            throw new InvalidOperationException("no popup open");
        }

        private static string Name(AA_ABase action) => action.name.Replace(" ", "_").Replace("(Clone)", string.Empty);
    }
}
