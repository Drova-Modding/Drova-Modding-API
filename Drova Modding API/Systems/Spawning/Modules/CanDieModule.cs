using Il2Cpp;
using Il2CppDrova;
using Il2CppDrova.DeathBehaviours;
using Il2CppDrova.HealthComponents;

namespace Drova_Modding_API.Systems.Spawning.Modules
{
    /// <summary>
    /// Whether an NPC can die or only gets knocked out, independent of its alignment. A knocked-out NPC outside a brawl
    /// cannot be looted, so an NPC that should yield its loot to the player needs to die.
    /// </summary>
    public class CanDieModule : INpcModule
    {
        private readonly bool _canDie;

        /// <summary>
        /// Creates the module.
        /// </summary>
        /// <param name="canDie">True to let the NPC die, false to knock it out at the end of its health.</param>
        public CanDieModule(bool canDie)
        {
            _canDie = canDie;
        }

        /// <inheritdoc />
        public void Apply(ModuleContext context) => Apply(context, _canDie);

        /// <summary>Applies <paramref name="canDie"/> to the NPC's health and death behaviours.</summary>
        internal static void Apply(ModuleContext context, bool canDie)
        {
            Health? health = context.GetComponentInChildren<Health>();
            DeathBhvr_SetActive? deathBhvrSetActive = context.GetComponentInChildren<DeathBhvr_SetActive>();
            HealthBhvr_ReviveBhvr? healthBhvrReviveBhvr = context.GetComponentInChildren<HealthBhvr_ReviveBhvr>();
            if (health == null) return;

            health.SetCanDie(canDie);
            health.ChangedCanDieInCombatEvent.InvokeEvent(canDie);
            if (healthBhvrReviveBhvr != null && deathBhvrSetActive != null)
            {
                deathBhvrSetActive._activation = canDie ? EGameObjectActivation.Activate : EGameObjectActivation.Deactivate;
                healthBhvrReviveBhvr._healAfter = !canDie;
                healthBhvrReviveBhvr._isActive = !canDie;
                healthBhvrReviveBhvr.enabled = !canDie;
            }
        }
    }
}
