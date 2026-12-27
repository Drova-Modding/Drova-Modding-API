namespace Drova_Modding_API.Access
{
    /// <summary>What <see cref="LootAccess"/> finds and takes.</summary>
    public enum LootKind : byte
    {
        /// <summary>An item lying in the world, plants included.</summary>
        Pickup,

        /// <summary>The body of someone who died.</summary>
        Body
    }
}
