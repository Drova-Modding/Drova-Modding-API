using System.Collections;
using Drova_Modding_API.Access;
using Il2CppDrova;
using Il2CppDrova.Utilities.LazyLoading;
using MelonLoader;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Drova_Modding_API.Systems.Spawning
{
    /// <summary>
    /// Keeps a group of spawned enemies together, creatures as well as lazy actors: buffs them once they are loaded,
    /// tells when all of them were killed, and removes them.
    /// </summary>
    public sealed class SpawnTracker
    {
        /// <summary>How long released bodies stay to be looted.</summary>
        private const float BodySeconds = 240f;

        /// <summary>The pause between two calls of <see cref="Refresh"/> in a coroutine.</summary>
        public static readonly WaitForSeconds RefreshWait = new(0.5f);

        private readonly List<Spawn> _spawns = [];

        /// <summary>
        /// Raised on the main thread whenever a body got its buff, so a co-op mod can give it to the copies on other machines.
        /// </summary>
        public static event Action<Actor, ActorBuff>? OnBuffed;

        /// <summary>How many were added, the killed ones included.</summary>
        public int Count => _spawns.Count;

        /// <summary>
        /// Adds a spawned creature. Null is ignored.
        /// </summary>
        /// <param name="creature">The instance, with its <see cref="Actor"/> on the same object.</param>
        /// <param name="buff">Applied once by <see cref="Refresh"/>, as soon as the creature is initialised.</param>
        public void Add(GameObject? creature, ActorBuff? buff = null)
        {
            if (creature != null) _spawns.Add(new Spawn { Creature = creature, Buff = buff });
        }

        /// <summary>
        /// Adds a lazy actor, loaded or not. Null is ignored.
        /// </summary>
        /// <param name="lazyActor">The handle of the actor.</param>
        /// <param name="buff">Applied by <see cref="Refresh"/> to every body the actor loads, since a new body has lost it.</param>
        public void Add(LazyActor? lazyActor, ActorBuff? buff = null)
        {
            if (lazyActor != null) _spawns.Add(new Spawn { LazyActor = lazyActor, Buff = buff });
        }

        /// <summary>
        /// Whether at least one still exists, bodies included. Forgets the ones that are gone.
        /// </summary>
        public bool HasAny()
        {
            _spawns.RemoveAll(spawn => spawn.IsGone);
            return _spawns.Count > 0;
        }

        /// <summary>
        /// Buffs what has loaded since the last call and notes who was killed. Call it every <see cref="RefreshWait"/>.
        /// </summary>
        /// <returns>True once every one was killed. One that vanished with its world was not.</returns>
        public bool Refresh()
        {
            bool allKilled = _spawns.Count > 0;
            foreach (Spawn spawn in _spawns)
            {
                spawn.Refresh();
                allKilled &= spawn.IsKilled;
            }
            return allKilled;
        }

        /// <summary>Starts empty again. The bodies stay for four minutes to be looted.</summary>
        public void ReleaseBodies()
        {
            MelonCoroutines.Start(RemoveLater(_spawns.ToList()));
            _spawns.Clear();
        }

        /// <summary>Removes everything at once, alive or dead, and starts empty again.</summary>
        public void DespawnAll()
        {
            Remove(_spawns);
            _spawns.Clear();
        }

        private static IEnumerator RemoveLater(List<Spawn> spawns)
        {
            float deadline = Time.time + BodySeconds;
            while (Time.time < deadline)
            {
                yield return RefreshWait;
                foreach (Spawn spawn in spawns) spawn.Refresh();
            }
            Remove(spawns);
        }

        private static void Remove(List<Spawn> spawns)
        {
            foreach (Spawn spawn in spawns)
            {
                if (spawn.Creature != null) Object.Destroy(spawn.Creature);
                ActorSpawnAccess.TryDespawn(spawn.LazyActor);
            }
        }

        /// <summary>One enemy, either a <see cref="Creature"/> or a <see cref="LazyActor"/>.</summary>
        private sealed class Spawn
        {
            private Actor? _body;

            /// <summary>Kept while the body is loaded, so a refresh costs one null check and one field read.</summary>
            private Health? _health;

            private bool _isBuffed;

            public GameObject? Creature { get; init; }
            public LazyActor? LazyActor { get; init; }
            public ActorBuff? Buff { get; init; }
            public bool IsKilled { get; private set; }

            public bool IsGone => Creature == null && (LazyActor == null || LazyActor.IsDestroyed);

            public void Refresh()
            {
                if (IsKilled)
                {
                    // The death of an unsaved actor is recorded nowhere, so its handle would load it alive again.
                    if (LazyActor != null && LazyActor.Actor == null) ActorSpawnAccess.TryDespawn(LazyActor);
                    return;
                }

                if (_health == null && !TryFindBody())
                {
                    // An unloaded actor's death is only in the save data.
                    IsKilled = LazyActor != null && !LazyActor.IsDestroyed && LazyActor.IsDead();
                    return;
                }

                if (!_isBuffed) ApplyBuff(_body!, Buff!.Value);

                IsKilled = _health!._isDead;
            }

            private void ApplyBuff(Actor body, ActorBuff buff)
            {
                _isBuffed = ActorBuffAccess.TryApply(body, buff);
                if (!_isBuffed) return;

                try
                {
                    OnBuffed?.Invoke(body, buff);
                }
                catch (Exception e)
                {
                    MelonLogger.Error("[SpawnTracker] a subscriber to OnBuffed failed: " + e);
                }
            }

            private bool TryFindBody()
            {
                _body = Creature != null ? Creature.GetComponent<Actor>() : LazyActor != null ? LazyActor.Actor : null;
                _health = _body != null ? _body.GetHealth() : null;
                _isBuffed = !Buff.HasValue;
                return _health != null;
            }
        }
    }
}
