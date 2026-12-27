using System.Collections;
using Drova_Modding_API.Access;
using Drova_Modding_API.Extensions;
using Drova_Modding_API.Systems.Spawning;
using Il2CppDrova;
using MelonLoader;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;
using Object = UnityEngine.Object;

namespace Drova_Modding_API.Systems.WorldEvents
{
    /// <summary>
    /// An event that spawns encounters.
    /// </summary>
    /// <param name="encountersToSpawn"><see cref="AddressableAccess"/>For possible AssetReferenceGameObjects and the int is for the amount to spawn</param>
    /// <param name="selfEndInSecond">A safety mechanism to end the event itself after a certain amount of time</param>
    public class EncounterEvent(Dictionary<AssetReferenceGameObject, int> encountersToSpawn, int selfEndInSecond = 180) : IWorldEvent
    {
        /// <summary>
        /// The locator to get a random position to spawn
        /// </summary>
        protected readonly ActorWorldLocator WorldLocator = new();

        /// <summary>
        /// The spawned creatures. What a derived event adds itself counts and leaves with them.
        /// </summary>
        protected readonly SpawnTracker Tracker = new();

        /// <summary>
        /// For possible AssetReferenceGameObjects and the int is for the amount to spawn
        /// </summary>
        protected readonly Dictionary<AssetReferenceGameObject, int> EncountersToSpawn = encountersToSpawn;
        /// <summary>
        /// A safety mechanism to end the event itself after a certain amount of time
        /// </summary>
        protected readonly int SelfEndInSecond = selfEndInSecond;
        private object? _melonCoroutineToken;
        private bool _isRunning;
        private bool _isBeaten;
        private int _run;

        /// <summary>
        /// Whether the event ends as soon as everything in <see cref="Tracker"/> was killed. The bodies then stay to be looted.
        /// Off by default: the event runs until its time is up, and the bodies leave with it.
        /// </summary>
        protected virtual bool EndsWhenBeaten => false;

        /// <summary>
        /// Called when the event starts. Checks if the player is alive and not teleporting.
        /// </summary>
        public bool CanStartEvent()
        {
            if (PlayerAccess.TryGetPlayer(out Actor? player))
            {
                return player.IsAlive() && !player.IsPlayerTeleporting();
            }
            return false;
        }

        /// <summary>
        /// Starts the event and spawns <see cref="EncountersToSpawn"/> around the player, one at a time and asynchronously.
        /// <see cref="OnEncounterSpawned"/> runs for each after this returns. <see cref="SelfEnd"/> starts once all are in.
        /// </summary>
        public virtual void StartEvent()
        {
            _isRunning = true;

            // Forgets what vanished with the last world, which would never count as killed.
            Tracker.HasAny();
            if (!PlayerAccess.TryGetPlayer(out Actor? player))
            {
                if (WorldEventSystemManager.Instance != null) WorldEventSystemManager.Instance.EndEvent();
                return;
            }
            MelonCoroutines.Start(Spawn(++_run, player.transform.position, EncountersToSpawn.ToList()));
        }

        /// <summary>
        /// Spawns the encounters for <paramref name="run"/>. <see cref="EndEvent"/> moves the run on rather than stopping this,
        /// so an instance still loading then is destroyed on arrival.
        /// </summary>
        private IEnumerator Spawn(int run, Vector3 position, List<KeyValuePair<AssetReferenceGameObject, int>> encounters)
        {
            foreach (KeyValuePair<AssetReferenceGameObject, int> encounter in encounters)
            {
                for (int i = 0; i < encounter.Value; i++)
                {
                    Vector2? randomPosition = WorldLocator.GetRandomFreePosition(new Vector2(position.x, position.y));
                    if (!randomPosition.HasValue)
                    {
                        MelonLogger.Warning("Couldn't find a free position to spawn the encounter.");
                        if (WorldEventSystemManager.Instance != null) WorldEventSystemManager.Instance.EndEvent();
                        yield break;
                    }

                    AsyncOperationHandle<GameObject> handle = encounter.Key.InstantiateAsync(randomPosition.Value, Quaternion.identity);
                    while (!handle.IsDone)
                    {
                        yield return null;
                    }

                    GameObject? spawned = handle.Status == AsyncOperationStatus.Succeeded ? handle.Result : null;
                    if (run != _run)
                    {
                        if (spawned != null) Object.Destroy(spawned);
                        yield break;
                    }

                    Tracker.Add(spawned, NextBuff(encounter.Key));

                    // A creature spawned at runtime has no identity a co-op peer can resolve, so it is announced with its asset.
                    if (spawned != null)
                    {
                        ActorSpawnAccess.RecordSpawn(spawned.GetComponent<Actor>(), encounter.Key.AssetGUID);
                    }
                    OnEncounterSpawned(spawned, encounter.Key, randomPosition.Value);
                }
            }
            _melonCoroutineToken = MelonCoroutines.Start(SelfEnd());
        }

        /// <summary>
        /// The buff for the instance of <paramref name="assetReference"/> that was just spawned. Called once for each, before
        /// <see cref="OnEncounterSpawned"/>.
        /// </summary>
        protected virtual ActorBuff? NextBuff(AssetReferenceGameObject assetReference)
        {
            return null;
        }

        /// <summary>
        /// Called when an encounter is spawned. Can be used to modify the spawned object.
        /// </summary>
        /// <param name="spawnedObject">The spawned GameObject</param>
        /// <param name="assetReference">The asset reference used to spawn the object</param>
        /// <param name="position">The position where it was spawned</param>
        protected virtual void OnEncounterSpawned(GameObject spawnedObject, AssetReferenceGameObject assetReference, Vector2 position)
        {
        }

        /// <summary>
        /// Coroutine that ends the event when its time is up, or earlier with <see cref="EndsWhenBeaten"/>.
        /// </summary>
        protected virtual IEnumerator SelfEnd()
        {
            // A world that is left does not end its event, so this may outlive the run it belongs to.
            int run = _run;
            float deadline = Time.time + SelfEndInSecond;
            bool isBeaten = false;
            while (!isBeaten && Time.time < deadline)
            {
                yield return SpawnTracker.RefreshWait;
                if (run != _run) yield break;
                isBeaten = Tracker.Refresh() && EndsWhenBeaten;
            }

            WorldEventSystemManager manager = WorldEventSystemManager.Instance;
            if (manager == null || manager.CurrentEvent != this)
            {
                Tracker.DespawnAll();
                yield break;
            }
            _isBeaten = isBeaten;
            manager.EndEvent();
        }

        /// <summary>
        /// Called when the event ends. Removes everything in <see cref="Tracker"/>, except for the bodies of a beaten event.
        /// </summary>
        public virtual void EndEvent()
        {
            if (!_isRunning)
            {
                return;
            }
            _isRunning = false;
            _run++;
            if (_melonCoroutineToken != null)
            {
                MelonCoroutines.Stop(_melonCoroutineToken);
            }

            if (_isBeaten) Tracker.ReleaseBodies();
            else Tracker.DespawnAll();
            _isBeaten = false;

            if (WorldEventSystemManager.Instance != null) WorldEventSystemManager.Instance.EndEvent();
        }
    }
}
