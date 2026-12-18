namespace Drova_Modding_API.Systems.World
{
    /// <summary>
    /// The kinds of world objects in <see cref="Access.WorldIndexAccess"/>.
    /// </summary>
    public enum WorldObjectKind : byte
    {
        /// <summary>A pick-once item on the ground, packed or scene-placed.</summary>
        Pickup,

        /// <summary>A chest or other inventory container. Its items are the fixed loot only.</summary>
        Container,

        /// <summary>An area transition gate, with its arrival position as <see cref="WorldObject.Target"/>.</summary>
        Teleporter,

        /// <summary>Any other interaction (doors, beds, stations, levers), with its interaction category as detail.</summary>
        Interactable,

        /// <summary>A lazy actor spawner, with the actor prefab name as detail and the spawned actor's save guid.</summary>
        NpcSpawn,
    }
}