using System.Diagnostics;
using Drova_Modding_API.Access;
using Drova_Modding_API.Systems.Testing;
using Drova_Modding_API.Systems.World;
using Il2CppCommandTerminal;
using Il2CppDrova;
using Il2CppDrova.Packables;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MelonLoader;
using UnityEngine;

namespace Drova_Modding_API.Systems.Debugging
{
    /// <summary>
    /// Registers the <c>api_worldnear [radius] [kind]</c> cheat and the agent commands <c>worldbench</c>, <c>worldnear</c>
    /// and <c>worldpicked</c>, which measure and check <see cref="WorldIndexAccess"/> in game.
    /// </summary>
    public static class WorldIndexDump
    {
        private const float DefaultRadius = 400f;
        private const int BenchRuns = 1000;

        private static bool _registered;
        private static int _target = -1;
        private static int _lastTaken = -1;

        /// <summary>
        /// Register the cheat and agent commands. Idempotent.
        /// </summary>
        public static void Register()
        {
            if (_registered)
            {
                return;
            }
            _registered = true;
            CheatMenuAccess.RegisterCheat("api_worldnear", (Action<Il2CppReferenceArray<CommandArg>>)OnNear, 0, 2,
                "api_worldnear [radius] [pickup|container|teleporter|interactable|npcspawn]", "List world index objects near the player");

            WorldIndexAccess.OnPickupTaken += index => _lastTaken = index;
            TestAgent.RegisterCommand("worldbench", rest => Bench(rest.Trim() == "alloc"));
            TestAgent.RegisterCommand("worldnear", rest => Near(rest.Split(' ', StringSplitOptions.RemoveEmptyEntries)));
            TestAgent.RegisterCommand("worldpicked", rest =>
            {
                string[] parts = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                int index = int.Parse(parts[0]);
                bool picked = parts.Length > 1 && parts[1] == "game"
                    ? PickedUpPackCondition.IsPicked(WorldIndexAccess.Get(WorldObjectKind.Pickup, index).Guid.ToString("D"))
                    : WorldIndexAccess.IsPicked(index);
                return picked ? "1" : "0";
            });
            TestAgent.RegisterState(() =>
            {
                if (_target < 0)
                {
                    return $"worldready={(WorldIndexAccess.IsPickedStateReady ? 1 : 0)} worldtaken={_lastTaken}";
                }
                WorldObject target = WorldIndexAccess.Get(WorldObjectKind.Pickup, _target);
                return $"worldready={(WorldIndexAccess.IsPickedStateReady ? 1 : 0)} worldtaken={_lastTaken} worldtarget={_target} " +
                       $"worldtargetname={target.Name} worldtargetpos={target.Position.x:F0},{target.Position.y:F0}";
            });
        }

        /// <summary>
        /// Each query <see cref="BenchRuns"/> times around the player: time and managed bytes per call, and the startup parse.
        /// With <paramref name="allocOnly"/>, only the bytes all queries allocated together.
        /// </summary>
        private static string Bench(bool allocOnly)
        {
            if (!PlayerAccess.TryGetPlayer(out Actor? player))
            {
                throw new InvalidOperationException("no player yet");
            }
            Vector2 feet = player.GetFeetPosition();
            Vector2Int chunk = WorldIndexAccess.ChunkOf(feet);
            WorldObject sample = WorldIndexAccess.All(WorldObjectKind.Pickup)[0];
            foreach (ref readonly WorldObject nearest in WorldIndexAccess.InRadius(WorldObjectKind.Pickup, feet, 2000f))
            {
                sample = nearest;
                break;
            }
            string scene = sample.Scene;
            string guidText = sample.Guid.ToString("D");
            GuidComponent playerGuid = player.GetGuidComponent();

            long totalBytes = 0;
            string result = $"load={WorldIndexAccess.LoadMilliseconds:F1}ms gen0={GC.CollectionCount(0)}";
            result += Measure("radius400", () => Count(WorldIndexAccess.InRadius(WorldObjectKind.Pickup, feet, 400f)), ref totalBytes);
            result += Measure("radius1600", () => Count(WorldIndexAccess.InRadius(WorldObjectKind.Pickup, feet, 1600f)), ref totalBytes);
            result += Measure("interact1600", () => Count(WorldIndexAccess.InRadius(WorldObjectKind.Interactable, feet, 1600f)), ref totalBytes);
            result += Measure("chunk", () => Count(WorldIndexAccess.InChunk(WorldObjectKind.Pickup, chunk)), ref totalBytes);
            result += Measure("scene", () => WorldIndexAccess.InScene(WorldObjectKind.Pickup, scene).Length, ref totalBytes);
            result += Measure("guidtext", () => WorldIndexAccess.TryFind(WorldObjectKind.Pickup, guidText, out int i) ? i : -1, ref totalBytes);
            result += Measure("guidcomponent", () => WorldIndexAccess.TryFind(WorldObjectKind.Pickup, playerGuid, out int i) ? i : -1, ref totalBytes);
            return allocOnly ? totalBytes.ToString() : result + $" gen0after={GC.CollectionCount(0)}";
        }

        private static int Count(WorldIndexAccess.WorldQuery query)
        {
            int count = 0;
            foreach (ref readonly WorldObject _ in query)
            {
                count++;
            }
            return count;
        }

        private static string Measure(string name, Func<int> query, ref long totalBytes)
        {
            int hits = query();
            long before = GC.GetAllocatedBytesForCurrentThread();
            long started = Stopwatch.GetTimestamp();
            for (int i = 0; i < BenchRuns; i++)
            {
                query();
            }
            long ticks = Stopwatch.GetTimestamp() - started;
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            totalBytes += bytes;
            return $" {name}={ticks * 1e9 / Stopwatch.Frequency / BenchRuns:F0}ns/{bytes / BenchRuns}B/{hits}hits";
        }

        /// <summary>
        /// Picks the nearest pickup still present in the save as the target, packed or scene-placed, and reports it.
        /// </summary>
        private static string Near(string[] parts)
        {
            float radius = parts.Length > 0 ? float.Parse(parts[0]) : 1500f;
            bool packed = parts.Length < 2 || parts[1] != "scene";
            if (!PlayerAccess.TryGetPlayer(out Actor? player))
            {
                throw new InvalidOperationException("no player yet");
            }
            Vector2 feet = player.GetFeetPosition();
            float best = float.MaxValue;
            _target = -1;
            foreach (ref readonly WorldObject pickup in WorldIndexAccess.InRadius(WorldObjectKind.Pickup, feet, radius))
            {
                float distance = (pickup.Position.x - feet.x) * (pickup.Position.x - feet.x) + (pickup.Position.y - feet.y) * (pickup.Position.y - feet.y);
                if (pickup.IsPacked == packed && !WorldIndexAccess.IsPicked(pickup.Index) && pickup.Condition.Length == 0 && distance < best)
                {
                    best = distance;
                    _target = pickup.Index;
                }
            }
            if (_target < 0)
            {
                throw new InvalidOperationException($"no present {(packed ? "packed" : "scene")} pickup within {radius}");
            }
            WorldObject target = WorldIndexAccess.Get(WorldObjectKind.Pickup, _target);
            return $"{target.Name} index={target.Index} at {target.Position.x:F0},{target.Position.y:F0} guid={target.Guid} scene={target.Scene}";
        }

        private static void OnNear(Il2CppReferenceArray<CommandArg> args)
        {
            try
            {
                float radius = args.Length > 0 ? args[0].Float : DefaultRadius;
                WorldObjectKind kind = args.Length > 1 && Enum.TryParse(args[1].String, true, out WorldObjectKind parsed) ? parsed : WorldObjectKind.Pickup;
                if (!PlayerAccess.TryGetPlayer(out Actor? player))
                {
                    MelonLogger.Warning("[WorldIndex] No player yet.");
                    return;
                }
                Vector2 feet = player.GetFeetPosition();
                foreach (ref readonly WorldObject worldObject in WorldIndexAccess.InRadius(kind, feet, radius))
                {
                    string state = kind == WorldObjectKind.Pickup ? (WorldIndexAccess.IsPicked(worldObject.Index) ? " picked" : " present") : "";
                    string items = "";
                    foreach (WorldItemStack stack in WorldIndexAccess.ItemsOf(worldObject))
                    {
                        items += " " + stack.ItemId + "x" + stack.Amount;
                    }
                    MelonLogger.Msg($"[WorldIndex] ({worldObject.Position.x:F0},{worldObject.Position.y:F0}) {worldObject.Name}{state} " +
                                    $"{worldObject.Detail}{items} guid={worldObject.Guid} packed={worldObject.IsPacked} scene={worldObject.Scene}");
                }
            }
            catch (Exception e)
            {
                MelonLogger.Error("[WorldIndex] api_worldnear failed: " + e);
            }
        }
    }
}
