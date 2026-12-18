using Drova_Modding_API.Access;
using UnityEngine;

namespace Drova_Modding_API.Systems.World
{
    /// <summary>
    /// One authored world object from <see cref="WorldIndexAccess"/>. Fields that do not apply to its <see cref="Kind"/>
    /// are empty or zero.
    /// </summary>
    public readonly struct WorldObject
    {
        /// <summary>Pack key or GameObject name, for example <c>PickUp_Cons_Earthroot</c>.</summary>
        public string Name { get; init; }

        /// <summary>The scene that holds it.</summary>
        public string Scene { get; init; }

        /// <summary>Interaction category for interactables, actor prefab name for NPC spawns, otherwise empty.</summary>
        public string Detail { get; init; }

        /// <summary>Raw pack conditions besides the pickup state, joined by <c>|</c>. Usually empty.</summary>
        public string Condition { get; init; }

        /// <summary>
        /// The save guid: the saved object is <c>GO#&lt;guid&gt;</c> in the "D" format. <see cref="System.Guid.Empty"/> for
        /// teleporters and interactables.
        /// </summary>
        public Guid Guid { get; init; }

        /// <summary>World position.</summary>
        public Vector2 Position { get; init; }

        /// <summary>Arrival position of a teleporter.</summary>
        public Vector2 Target { get; init; }

        /// <summary>Position in <see cref="WorldIndexAccess.All"/> for its kind, as taken by <c>IsPicked</c> and <c>Get</c>.</summary>
        public int Index { get; init; }

        internal int ItemStart { get; init; }

        internal int ItemCount { get; init; }

        /// <summary>What this object is.</summary>
        public WorldObjectKind Kind { get; init; }

        /// <summary>The object is a pack entry spawned by the game's pool handler, not a scene GameObject.</summary>
        public bool IsPacked { get; init; }

        /// <summary>The spawner's <c>_isNpc</c> flag. NPC spawns only.</summary>
        public bool IsNpc { get; init; }

        /// <summary>The 1600-unit streaming chunk of <see cref="Position"/>.</summary>
        public Vector2Int Chunk => WorldIndexAccess.ChunkOf(Position);
    }
}