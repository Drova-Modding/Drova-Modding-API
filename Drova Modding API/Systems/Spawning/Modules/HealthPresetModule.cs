using Drova_Modding_API.Access;
using Il2CppDrova;
using Il2CppDrova.InventorySystem;

namespace Drova_Modding_API.Systems.Spawning.Modules
{
    /// <summary>
    /// Applies MaxHealth to an NPC's Health component. Also sets MaxHealthInsane to 1.5x the set health for a more reasonable insane mode scaling.
    /// </summary>
    public class HealthPresetModule : INpcModule
    {
        /// <summary>
        /// Runs after the other NPC modules so health adjustments are applied last.
        /// </summary>
        public int Priority => 1000;

        private int _health = 100;

        /// <summary>
        /// Sets the health for the NPC.
        /// </summary>
        /// <returns>This preset for chaining</returns>
        public HealthPresetModule With(int health)
        {
            _health = health;
            return this;
        }

        /// <inheritdoc />
        public void Apply(ModuleContext context)
        {
            var health = context.GetComponentInChildren<Health>();
            if (health == null) return;

            int insaneHealth = (int)MathF.Round(_health * 1.5f);
            health._maxHealth = _health;
            health._maxHealthInsane = insaneHealth;
            
            var inventory = context.GetComponentInChildren<Inventory_StartupEquipSettings>();
            if (inventory == null) return;

            var equipPreset = EquipPresetHelper.GetOrCreatePreset(inventory);

            // The game sets the maximum health from the preset last, in every mode.
            equipPreset._health = DifficultyAccess.IsInsaneMode() ? insaneHealth : _health;
        }
    }
}