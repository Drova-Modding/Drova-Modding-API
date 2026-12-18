using Drova_Modding_API.Systems.Routines;
using Drova_Modding_API.Systems.Routines.Store;
using Il2CppDrova;
using Il2CppDrova.Routine;
using UnityEngine;

namespace Drova_Modding_API.Systems.Spawning.Modules
{
    /// <summary>
    /// Configures and attaches routine behavior to an NPC and cleans up routine objects on lazy actor teardown.
    /// </summary>
    public class RoutineModule : INpcModule
    {
        private readonly List<Vector2> _positions = [];
        private readonly List<RoutinePlaceOverride> _places = [];
        private string? _graphId;
        private readonly Dictionary<IntPtr, List<GameObject>> _routineObjectsByLazyActor = [];

        /// <summary>
        /// Adds one or more routine points that will be created for the NPC.
        /// </summary>
        /// <param name="positions">World positions used for generated routine points.</param>
        /// <returns>This module instance for fluent chaining.</returns>
        public RoutineModule With(params Vector2[] positions)
        {
            _positions.AddRange(positions);
            return this;
        }

        /// <summary>
        /// Adds a further routine place with its own times of day, priority and conditions: a night post, or a place
        /// the NPC only uses while a quest runs. Of the places that may run, the one with the highest priority does.
        /// </summary>
        /// <param name="place">Points, times of day, priority and conditions of the place.</param>
        /// <returns>This module instance for fluent chaining.</returns>
        public RoutineModule WithPlace(RoutinePlaceOverride place)
        {
            _places.Add(place);
            return this;
        }

        /// <summary>
        /// Runs the NPC's routine on a tree from <see cref="Routines.Store.BehaviourTreeStore"/> instead of the shared one.
        /// The tree is assigned to the NPC's <see cref="EntityInfo"/> (see <see cref="RoutineGraphAccess"/>).
        /// </summary>
        /// <param name="treeId">The stored tree id; null keeps the shared tree.</param>
        /// <returns>This module instance for fluent chaining.</returns>
        public RoutineModule WithGraph(string? treeId)
        {
            _graphId = string.IsNullOrWhiteSpace(treeId) ? null : treeId;
            return this;
        }

        /// <summary>
        /// Applies routine wiring for the spawned NPC and creates a routine place under <see cref="RoutineSystem.RoutineRoot"/>.
        /// </summary>
        /// <param name="context">Creation context containing the NPC and optional lazy actor.</param>
        public void Apply(ModuleContext context)
        {
            var actor = context.GetComponent<Actor>();
            var routineHandler = context.GetComponentInChildren<RoutineHandler>();
            var mapHandler = MapGameHandler.TryGet().RoutineMapHandler;
            var routineModule = actor._routineModule;
            var keyRoutine = new RoutineKeyGenerator();
            
            routineModule._mapHandler = mapHandler;
            routineModule._routineHandler = routineHandler;
            routineModule._keyGenerator = keyRoutine.Cast<IRoutineKeyGenerator>();
            routineModule.CreateRoutineKeys();
            routineModule._isDirty = true;
            
            mapHandler.OnRoutineDirtyEvent.AddEventListener(new Action(routineModule.OnDirtyEventListener));
            
            if (routineHandler) routineHandler.SetActor(actor);
            
            RoutineSystem.FollowClock(actor);
            if (_graphId != null && actor._entityInfo != null) RoutineGraphAccess.Assign(actor._entityInfo.GUID, _graphId);

            List<RoutinePlaceOverride> places = [];
            if (_positions.Count > 0) places.Add(new RoutinePlaceOverride { Points = [.. _positions] });
            places.AddRange(_places);
            List<DefaultRoutinePlace> created = RoutineSystem.CreateRoutinePlaces(context.LazyActor, actor._entityInfo, places);

            if (context.LazyActor == null) return;

            IntPtr key = context.LazyActor.Pointer;
            if (!_routineObjectsByLazyActor.TryGetValue(key, out List<GameObject> routineObjects))
            {
                routineObjects = [];
                _routineObjectsByLazyActor[key] = routineObjects;
            }

            foreach (DefaultRoutinePlace routinePlace in created)
            {
                routineObjects.Add(routinePlace.gameObject);
            }
        }

        /// <summary>
        /// Destroys routine objects previously created for the destroyed lazy actor.
        /// </summary>
        /// <param name="context">Cleanup context containing the destroyed lazy actor.</param>
        public void Cleanup(ModuleContext context)
        {
            if (context.LazyActor == null)
                return;

            IntPtr key = context.LazyActor.Pointer;
            if (!_routineObjectsByLazyActor.TryGetValue(key, out List<GameObject> routineObjects))
                return;

            for (int i = 0; i < routineObjects.Count; i++)
            {
                GameObject routineObject = routineObjects[i];
                if (routineObject != null)
                    UnityEngine.Object.Destroy(routineObject);
            }

            _routineObjectsByLazyActor.Remove(key);
        }
    }
}