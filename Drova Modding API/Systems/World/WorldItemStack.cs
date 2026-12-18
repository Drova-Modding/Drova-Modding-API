namespace Drova_Modding_API.Systems.World
{
    /// <summary>
    /// An authored item stack of a pickup or container.
    /// </summary>
    public readonly struct WorldItemStack
    {
        /// <summary>The item's readable id, as used by the item database.</summary>
        public string ItemId { get; init; }

        /// <summary>Stack size.</summary>
        public int Amount { get; init; }

        /// <summary>The stack counts as garbage loot.</summary>
        public bool IsGarbage { get; init; }
    }
}