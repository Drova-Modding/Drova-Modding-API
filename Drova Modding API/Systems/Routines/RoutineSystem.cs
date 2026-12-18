using Drova_Modding_API.Systems.Quests;
using Drova_Modding_API.Systems.Routines.Store;
using Il2CppDrova;
using Il2CppDrova.QuestSystem;
using Il2CppDrova.Routine;
using Il2CppDrova.Utilities.LazyLoading;
using MelonLoader;
using UnityEngine;

namespace Drova_Modding_API.Systems.Routines
{
    /// <summary>
    /// Creates and stores runtime routine objects for lazy actors.
    /// </summary>
    public static class RoutineSystem
    {
        /// <summary>
        /// Parent object used to group routine places created by the modding API.
        /// </summary>
        public static GameObject? RoutineRoot { get; internal set; }

        /// <summary>
        /// Where the gate points made by <see cref="AddGatePoint"/> put the NPC, by point.
        /// </summary>
        internal static readonly Dictionary<IntPtr, Vector2> GateTargets = [];

        /// <summary>
        /// The places that only run while their conditions hold. A place that may not run is switched off, which takes
        /// it out of the game's routine table; switching it on puts it back.
        /// </summary>
        private static readonly List<(DefaultRoutinePlace Place, IReadOnlyList<GVarCondition> Conditions)> ConditionalPlaces = [];

        private static bool _listening;

        /// <summary>
        /// Every time of day.
        /// </summary>
        private const RoutineState AllDay = RoutineState.EarlyMorning | RoutineState.Morning | RoutineState.Noon | RoutineState.Afternoon | RoutineState.Evening | RoutineState.Night;

        /// <summary>
        /// Creates a routine place with a time of day, a priority and conditions: a night post, or a place the NPC only
        /// uses while a quest runs. Of the places that may run, the game picks the one with the highest priority, so a
        /// conditional place above the everyday ones takes over while its conditions hold and hands back afterwards.
        /// </summary>
        /// <param name="lazyActor">Owner actor used by the routine place. When null, the place resolves it from <paramref name="entityInfo"/> once it runs.</param>
        /// <param name="entityInfo">Entity info used to initialize routine ownership metadata.</param>
        /// <param name="place">Points, times of day, priority, conditions and gate of the place.</param>
        /// <returns>The created routine place, or null when creation cannot proceed or the place has no points.</returns>
        public static DefaultRoutinePlace? CreateRoutinePlace(LazyActor? lazyActor, EntityInfo entityInfo, RoutinePlaceOverride place)
            => CreateRoutinePlace(lazyActor, entityInfo, place, AllDay);

        /// <summary>
        /// Creates the routine places of one NPC. A place without times and conditions gets every time of day that no
        /// timed, unconditional place of the list names (a conditional one without times runs all day), so "everywhere by day" and "the gate at night" need no matching
        /// lists of hours: an NPC stays at its place for as long as that place may run, and would never leave an
        /// all-day place for the night one.
        /// </summary>
        /// <param name="lazyActor">Owner actor used by the routine places. When null, they resolve it from <paramref name="entityInfo"/> once they run.</param>
        /// <param name="entityInfo">Entity info used to initialize routine ownership metadata.</param>
        /// <param name="places">The NPC's places.</param>
        /// <returns>The created places; places without points are left out.</returns>
        public static List<DefaultRoutinePlace> CreateRoutinePlaces(LazyActor? lazyActor, EntityInfo entityInfo, IReadOnlyList<RoutinePlaceOverride> places)
        {
            RoutineState claimed = 0;
            foreach (RoutinePlaceOverride place in places)
            {
                if (place.Points.Count > 0 && place.Conditions is not { Count: > 0 }) claimed |= ParseTimes(place.Times, warn: false);
            }

            RoutineState rest = claimed == AllDay ? AllDay : AllDay & ~claimed;
            List<DefaultRoutinePlace> created = [];
            foreach (RoutinePlaceOverride place in places)
            {
                DefaultRoutinePlace? routinePlace = CreateRoutinePlace(lazyActor, entityInfo, place, place.Conditions is { Count: > 0 } ? AllDay : rest);
                if (routinePlace != null) created.Add(routinePlace);
            }

            return created;
        }

        private static RoutineState ParseTimes(IEnumerable<string>? times, bool warn)
        {
            RoutineState state = 0;
            foreach (string time in times ?? [])
            {
                if (Enum.TryParse(time, true, out RoutineState parsed)) state |= parsed;
                else if (warn) MelonLogger.Warning($"[Routines] '{time}' is not a time of day ({string.Join(", ", Enum.GetNames<RoutineState>())}) and is ignored.");
            }

            return state;
        }

        private static DefaultRoutinePlace? CreateRoutinePlace(LazyActor? lazyActor, EntityInfo entityInfo, RoutinePlaceOverride place, RoutineState untimed)
        {
            if (place.Points.Count == 0) return null;

            RoutineState state = ParseTimes(place.Times, warn: true);
            if (state == 0) state = untimed;

            DefaultRoutinePlace? created = CreatePlace(lazyActor, entityInfo, [.. place.Points], state, place.Priority, place.Running);
            if (created == null) return null;

            if (place.Gate is { } gate && place.GateTarget is { } target) AddGatePoint(created, gate, target);
            if (place.Conditions is { Count: > 0 } conditions)
            {
                ConditionalPlaces.Add((created, conditions));
                created.gameObject.SetActive(GVarConditions.AreMetForPlacement(conditions));
                if (!_listening)
                {
                    _listening = true;
                    GVarConditions.Changed += OnConditionsChanged;
                }
            }

            return created;
        }

        /// <summary>
        /// Forgets the places of the world that was left. Called when the AI logic scene loads.
        /// </summary>
        internal static void Reset()
        {
            GateTargets.Clear();
            ConditionalPlaces.Clear();
            Clocked.Clear();
        }

        /// <summary>
        /// Switches conditional places on and off as their variables change, then lets the NPCs choose their place again.
        /// </summary>
        private static void OnConditionsChanged()
        {
            ConditionalPlaces.RemoveAll(entry => entry.Place == null);

            RoutineMapHandler? routines = null;
            foreach ((DefaultRoutinePlace place, IReadOnlyList<GVarCondition> conditions) in ConditionalPlaces)
            {
                bool met = GVarConditions.AllMet(conditions);
                if (place.gameObject.activeSelf == met) continue;

                place.gameObject.SetActive(met);
                if (met) KeepToItsTimes(place);
                routines ??= Routines();
            }

            if (routines != null) routines.OnConditionChangedEventListener(true);
        }

        private static readonly List<(Actor Actor, RoutineState Last)> Clocked = [];

        /// <summary>
        /// Keeps a spawned NPC's routine on the time of day. It gets its routine handler only after it was built, too
        /// late to listen to it, so its routine module would look its places up under one time of day for good and the
        /// NPC would stay at its day post all night.
        /// </summary>
        internal static void FollowClock(Actor actor) => Clocked.Add((actor, 0));

        /// <summary>
        /// Moves the followed NPCs to the current time of day's places when it changed. Called from the API melon's update.
        /// </summary>
        internal static void Tick()
        {
            for (int i = Clocked.Count - 1; i >= 0; i--)
            {
                (Actor actor, RoutineState last) = Clocked[i];
                if (actor == null)
                {
                    Clocked.RemoveAt(i);
                    continue;
                }

                if (actor._routineModule?._routineHandler == null) continue;

                RoutineState now = actor._routineModule._routineHandler.GetRoutineState();
                if (now == last) continue;

                Clocked[i] = (actor, now);
                ActorRoutineModule module = actor._routineModule;
                module._currentEntityRoutinePlaceKey = module._keyGenerator.GenerateRoutinePlaceKey(actor._entityInfo, now);
                module._currentActorRoutinePlaceKey = module._keyGenerator.GenerateRoutinePlaceKey(actor.GetGuidComponent().GuidString, now);
                module.OnDirtyEventListener();
            }
        }

        private static RoutineMapHandler? Routines()
        {
            MapGameHandler? map = MapGameHandler.TryGet();
            return map != null && map.RoutineMapHandler != null ? map.RoutineMapHandler.TryCast<RoutineMapHandler>() : null;
        }

        /// <summary>
        /// Takes a place out of the routine table for the times of day it does not name. A place made at runtime is
        /// entered for every time of day whenever it is switched on, whatever its own times say.
        /// </summary>
        private static void KeepToItsTimes(DefaultRoutinePlace place)
        {
            RoutineMapHandler? routines = place._state == AllDay ? null : Routines();
            if (routines == null) return;

            foreach (RoutineState time in Enum.GetValues<RoutineState>())
            {
                if ((place._state & time) == 0) routines.RemoveRoutinePlace(place.GenerateRoutineKey(time), place.Cast<IRoutinePlace>());
            }
        }

        /// <summary>
        /// Creates a routine place for the provided lazy actor and fills it with wait points.
        /// </summary>
        /// <param name="lazyActor">Owner actor used by the routine place. When null, the place resolves it from <paramref name="entityInfo"/> once it runs.</param>
        /// <param name="entityInfo">Entity info used to initialize routine ownership metadata.</param>
        /// <param name="points">Point positions used to generate child <see cref="WaitRoutinePoint"/> objects.</param>
        /// <returns>The created routine place, or null when creation cannot proceed.</returns>
        public static DefaultRoutinePlace? CreateRoutinePlace(LazyActor? lazyActor, EntityInfo entityInfo, params Vector2[] points)
            => CreatePlace(lazyActor, entityInfo, points, 0, 0, false);

        private static DefaultRoutinePlace? CreatePlace(LazyActor? lazyActor, EntityInfo entityInfo, Vector2[] points, RoutineState state, int priority, bool running)
        {
            if (RoutineRoot == null)
            {
                MelonLogger.Warning("RoutineRoot is null, cannot create routine place.");
                return null;
            }
            GameObject newRoutine = new("Routine");
            newRoutine.SetActive(false);
            newRoutine.transform.SetParent(RoutineRoot.transform);
            var guidComponent = newRoutine.AddComponent<GuidComponent>();
            guidComponent.CreateGuid();
            var defaultRoutinePlace = newRoutine.AddComponent<DefaultRoutinePlace>();
            defaultRoutinePlace._guidComponent = guidComponent;
            defaultRoutinePlace._runningActor  = lazyActor;
            defaultRoutinePlace._entity = entityInfo;
            defaultRoutinePlace._priority = priority;
            defaultRoutinePlace._isRunning = running;
            defaultRoutinePlace._state = state != 0 ? state : AllDay;
            defaultRoutinePlace._conditionModule = new RoutineConditionModule
            {
                _conditionType = RoutineConditionModule.ConditionType.GVar
            };
            var questCondition = new QuestRoutineCondition
            {
                _conditions = new GlobalConditionModule()
            };
            defaultRoutinePlace._conditionModule._routineCondition = questCondition.Cast<IRoutineCondition>();
            for (int i = 0; i < points.Length; i++)
            {
                GameObject gameObject = new("Point " + i);
                gameObject.transform.SetParent(newRoutine.transform);
                var routinePoint = gameObject.AddComponent<WaitRoutinePoint>();
                routinePoint.SetPosition(points[i]);
            }
            defaultRoutinePlace.SetEntityFromGuid(entityInfo);
            newRoutine.SetActive(true);
            KeepToItsTimes(defaultRoutinePlace);
            return defaultRoutinePlace;
        }

        /// <summary>
        /// Puts a gate in front of the place's points: an NPC elsewhere walks to <paramref name="gate"/>, fades out and
        /// appears at <paramref name="target"/>, as vanilla NPCs use a door. Skipped while the NPC already stands in the
        /// target's region, the overworld or one map editor area.
        /// </summary>
        public static TeleportRoutinePoint AddGatePoint(BaseRoutinePlace place, Vector2 gate, Vector2 target)
        {
            GameObject gameObject = new("Gate");
            gameObject.transform.SetParent(place.transform);
            gameObject.transform.SetAsFirstSibling();
            TeleportRoutinePoint point = gameObject.AddComponent<TeleportRoutinePoint>();
            point.SetPosition(gate);
            GateTargets[point.Pointer] = target;
            place.SynchronizeAllSubRoutinePoints();
            return point;
        }

    }
}
