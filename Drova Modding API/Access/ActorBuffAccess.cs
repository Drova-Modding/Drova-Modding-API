using Drova_Modding_API.GlobalFields;
using Il2Cpp;
using Il2CppDrova;
using MelonLoader;
using UnityEngine;

namespace Drova_Modding_API.Access
{
    /// <summary>
    /// A runtime buff for one actor. Points are added to the actor's own value first, then the factor multiplies the sum.
    /// </summary>
    /// <param name="HealthFactor">Multiplies the maximum health. 2 doubles it.</param>
    /// <param name="DamageFactor">Multiplies every physical, magical and pure hit the actor deals.</param>
    /// <param name="Armor">Flat physical resistance. Against a non-player 10 points block about a quarter of a hit.</param>
    /// <param name="MagicResistance">Flat magical resistance, on the same scale as <paramref name="Armor"/>.</param>
    public readonly record struct ActorBuff(float HealthFactor = 1f, float DamageFactor = 1f, int Armor = 0, int MagicResistance = 0)
    {
        // Properties rather than parameters: a longer constructor would break every mod compiled against the old one.

        /// <summary>A buff that changes nothing, to be filled by an object initialiser. Without it every factor would be 0.</summary>
        public ActorBuff() : this(1f)
        {
        }

        /// <summary>Flat maximum health.</summary>
        public int HealthPoints { get; init; }

        /// <summary>Flat damage added to every physical, magical and pure hit.</summary>
        public int DamagePoints { get; init; }

        /// <summary>Flat experience for killing the actor.</summary>
        public int ExperiencePoints { get; init; }

        /// <summary>Multiplies the experience for killing the actor.</summary>
        public float ExperienceFactor { get; init; } = 1f;

        /// <summary>Multiplies the physical resistance, <see cref="Armor"/> included. 0 stays 0.</summary>
        public float ArmorFactor { get; init; } = 1f;

        /// <summary>Multiplies the magical resistance, <see cref="MagicResistance"/> included. 0 stays 0.</summary>
        public float MagicResistanceFactor { get; init; } = 1f;

        /// <summary>Multiplies the walking and running speed.</summary>
        public float MoveSpeedFactor { get; init; } = 1f;

        /// <summary>Multiplies the speed of wind-up, hit and recovery of every attack.</summary>
        public float AttackSpeedFactor { get; init; } = 1f;
    }

    /// <summary>
    /// Buffs an actor's health, damage, resistances and speed through the game's own stat modifiers, the same ones
    /// equipment and abilities use, and raises the experience it pays. Nothing here is saved: the buff is gone after a
    /// save load or once the actor is unloaded, and a buff applied twice stacks.
    /// </summary>
    public static class ActorBuffAccess
    {
        private static GenericStatDesc? _attackSpeed;

        /// <summary>
        /// Applies <paramref name="buff"/> to <paramref name="actor"/> and refills its health to the new maximum.
        /// </summary>
        /// <returns>False when the actor is dead, not initialized yet, or the gameplay settings are not loaded.</returns>
        public static bool TryApply(Actor actor, ActorBuff buff)
        {
            if (actor == null || !actor.IsInitialized)
            {
                return false;
            }

            Health health = actor.GetHealth();
            AttributeStats stats = actor.GetStats();
            if (health == null || stats == null || health.IsDead
                || !DamageAccess.TryGetPhysicalDamageType(out DamageStatDesc? physical)
                || !DamageAccess.TryGetMagicalDamageType(out DamageStatDesc? magical))
            {
                return false;
            }

            try
            {
                // Runtime max health is the unsaved part, so the authored base value stays untouched.
                int maxHealth = Mathf.RoundToInt((health.MaxHealth + buff.HealthPoints) * buff.HealthFactor);
                health.AddRuntimeMaxHealth(Math.Max(maxHealth, 1) - health.MaxHealth);
                health.SetHealthPercent(1f);

                stats.SetExpOnDead(Mathf.RoundToInt((stats.ExpOnDead + buff.ExperiencePoints) * buff.ExperienceFactor));

                BuffDamage(stats, physical, buff);
                BuffDamage(stats, magical, buff);
                if (DamageAccess.TryGetPureDamageType(out DamageStatDesc? pure))
                {
                    BuffDamage(stats, pure, buff);
                }

                Scale(stats, physical.RelatedResistanceType, buff.ArmorFactor);
                AddPoints(stats, physical.RelatedResistanceType, buff.Armor);
                Scale(stats, magical.RelatedResistanceType, buff.MagicResistanceFactor);
                AddPoints(stats, magical.RelatedResistanceType, buff.MagicResistance);

                Actor.MovementModule movement = actor.GetMovementModule();
                if (movement != null)
                {
                    Scale(stats, movement.GetMovementSpeedStat(), buff.MoveSpeedFactor);
                }
                Scale(stats, GetAttackSpeedStat(), buff.AttackSpeedFactor);
                return true;
            }
            catch (Exception e)
            {
                // Part of it is on the actor, and a caller that tries again would stack it.
                MelonLogger.Error("[ActorBuffAccess] applying a buff failed: " + e);
                return true;
            }
        }

        private static void BuffDamage(AttributeStats stats, DamageStatDesc damageType, ActorBuff buff)
        {
            // The game adds the damage type's own stat to a hit, then multiplies the sum by the factor stat.
            AddPoints(stats, damageType, buff.DamagePoints);
            Scale(stats, damageType.RelatedDamageFactor, buff.DamageFactor);
        }

        private static void Scale(AttributeStats stats, GenericStatDesc? type, float factor)
        {
            if (Mathf.Approximately(factor, 1f) || type == null)
            {
                return;
            }

            GenericStat stat = stats.GetGenericStat(type);
            float before = stat.GetFloatValue();
            stat.CreateModifier(factor, ModifiableFloat.Mode.Mult);

            // The stat clamps to its descriptor's range, which would cap a large factor silently.
            float after = stat.GetFloatValue();
            if (!Mathf.Approximately(after, before * factor))
            {
                MelonLogger.Warning($"[ActorBuffAccess] {type.name} is capped at {after}, wanted {before * factor}.");
            }
        }

        private static void AddPoints(AttributeStats stats, GenericStatDesc? type, int points)
        {
            if (points != 0 && type != null)
            {
                stats.GetGenericStat(type).CreateModifier(points, ModifiableFloat.Mode.Add);
            }
        }

        /// <summary>No container lists this stat. It is in memory once an actor with attacks is.</summary>
        private static GenericStatDesc? GetAttackSpeedStat()
        {
            if (_attackSpeed == null)
            {
                _attackSpeed = Resources.FindObjectsOfTypeAll<GenericStatDesc>()
                    .FirstOrDefault(stat => stat.name == StatReadableIds.Combat.ActionSpeed);
            }
            return _attackSpeed;
        }
    }
}
