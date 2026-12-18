using System.Collections.Generic;
using Drova_Modding_API.Access;
using Drova_Modding_API.Systems.Testing;
using Il2Cpp;
using Il2CppCommandTerminal;
using Il2CppDrova;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppJ2DCore.Streaming;
using Il2CppOpenWorldSystem.Pooling;
using Il2CppOpenWorldSystem.Rendering;
using MelonLoader;
using UnityEngine;
using Il2CppCollections = Il2CppSystem.Collections.Generic;
using Object = UnityEngine.Object;

namespace Drova_Modding_API.Systems.Debugging
{
    /// <summary>
    /// Debug cheats and agent commands that place copies of a pack key around the player, through the game's pool handler
    /// and through the unused <see cref="DecoMeshSystem"/>, to check both placement paths in game.
    /// </summary>
    public static class PackPlacementTest
    {
        private const string DefaultKey = "Dandelion_00";
        private const int DefaultCount = 25;
        private const float Spacing = 24f;
        private const float SideOffset = 80f;

        private static readonly List<PackObjContainer> PoolPlaced = [];
        private static readonly List<GameObject> MeshChunks = [];
        private static bool _registered;

        /// <summary>
        /// Registers <c>api_packtest</c>, <c>api_packstats</c> and <c>api_packclear</c>, and the agent commands
        /// <c>packtest</c>, <c>packstats</c> and <c>packclear</c>. Idempotent.
        /// </summary>
        public static void Register()
        {
            if (_registered)
            {
                return;
            }
            _registered = true;
            CheatMenuAccess.RegisterCheat("api_packtest", (Action<Il2CppReferenceArray<CommandArg>>)(args => MelonLogger.Msg(Place(
                    args.Length > 0 ? args[0].String : DefaultKey,
                    args.Length > 1 ? (int)args[1].Float : DefaultCount,
                    args.Length > 2 ? args[2].String : "both"))), 0, 3,
                "api_packtest [key] [count] [pool|mesh|both]", "Place pack copies right (pool) and left (mesh) of the player");
            CheatMenuAccess.RegisterCheat("api_packstats", (Action<Il2CppReferenceArray<CommandArg>>)(_ => MelonLogger.Msg(Stats())), 0, 0,
                "api_packstats", "Log pool and deco mesh state of the pack test");
            CheatMenuAccess.RegisterCheat("api_packclear", (Action<Il2CppReferenceArray<CommandArg>>)(_ => MelonLogger.Msg(Clear())), 0, 0,
                "api_packclear", "Remove everything api_packtest placed");

            TestAgent.RegisterCommand("packtest", rest =>
            {
                string[] parts = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                return Place(parts.Length > 0 ? parts[0] : DefaultKey, parts.Length > 1 ? int.Parse(parts[1]) : DefaultCount,
                    parts.Length > 2 ? parts[2] : "both");
            });
            TestAgent.RegisterCommand("packstats", rest => rest.Trim() switch
            {
                "pool" => PoolLoaded().ToString(),
                "vertices" => DecoMeshSystem.Instance != null ? DecoMeshSystem.Instance.BuiltVertexCount.ToString() : "0",
                _ => Stats()
            });
            TestAgent.RegisterCommand("packclear", _ => Clear());
        }

        private static string Place(string key, int count, string mode)
        {
            count = Mathf.Max(1, count);
            mode = mode.ToLowerInvariant();
            if (!PlayerAccess.TryGetPlayer(out Actor? player))
            {
                throw new InvalidOperationException("no player yet");
            }
            if (!OWPoolHandler.TryGet(out OWPoolHandler handler) || handler == null)
            {
                throw new InvalidOperationException("no OWPoolHandler");
            }
            if (!handler.TryGetPoolData(key, out PackBaseSetting data) || data == null)
            {
                throw new InvalidOperationException($"unknown pack key {key}");
            }

            Vector2 feet = player.GetFeetPosition();
            string result = $"'{key}' x{count} at ({feet.x:F0},{feet.y:F0}) prefabPool={data.IsPrefabPool} decoMeshFlag={PerfFeatures.DecoMesh}";
            if (mode is "pool" or "both")
            {
                result += " | " + PlacePool(handler, key, Grid(feet + new Vector2(SideOffset, 0f), count));
            }
            if (mode is "mesh" or "both")
            {
                result += " | " + (DecoMeshRules.GetSpriteSetting(data) == null
                    ? "mesh: no sprite setting, the mesh path cannot draw it"
                    : PlaceMesh(key, Grid(feet - new Vector2(SideOffset + Spacing * 4f, 0f), count)));
            }
            return result;
        }

        private static List<Vector2> Grid(Vector2 start, int count)
        {
            List<Vector2> points = new(count);
            for (int i = 0; i < count; i++)
            {
                points.Add(start + new Vector2(i % 5 * Spacing, i / 5 * Spacing));
            }
            return points;
        }

        private static string PlacePool(OWPoolHandler handler, string key, List<Vector2> points)
        {
            foreach (Vector2 point in points)
            {
                PackObjContainer container = new()
                {
                    _guid = key,
                    _spawnPosition = point,
                    _rotation = Quaternion.identity,
                    _scale = Vector3.one,
                    _conditions = new Il2CppCollections.List<IPackCondition>()
                };
                container.Init(handler);
                handler.RegisterPackableObject(container.Cast<IPackableObject>());
                PoolPlaced.Add(container);
            }
            return $"pool: registered {points.Count}";
        }

        private static string PlaceMesh(string key, List<Vector2> points)
        {
            Dictionary<Vector2Int, List<Vector2>> byTile = new();
            foreach (Vector2 point in points)
            {
                Vector2Int index = DecoChunk.GetTileIndex(point);
                if (!byTile.TryGetValue(index, out List<Vector2>? list))
                {
                    list = [];
                    byTile[index] = list;
                }
                list.Add(point);
            }

            GameObject host = new("ModdingAPI_PackTest_DecoChunk");
            host.SetActive(false);
            DecoChunk chunk = host.AddComponent<DecoChunk>();
            chunk._archetypes = new Il2CppStringArray(new[] { key });
            chunk._conditionGroups = new Il2CppReferenceArray<DecoChunk.ConditionGroup>(0);

            Il2CppReferenceArray<DecoChunk.Tile> tiles = new(byTile.Count);
            int t = 0;
            foreach (KeyValuePair<Vector2Int, List<Vector2>> tile in byTile)
            {
                Il2CppStructArray<byte> bytes = new(tile.Value.Count * DecoInstance.SIZE);
                for (int i = 0; i < tile.Value.Count; i++)
                {
                    DecoChunk.WriteInstance(bytes, i, new DecoInstance { X = tile.Value[i].x, Y = tile.Value[i].y, Archetype = 0, Flags = 0 });
                }
                tiles[t++] = new DecoChunk.Tile
                {
                    Index = tile.Key,
                    Count = tile.Value.Count,
                    Data = bytes,
                    Archetypes = new Il2CppStructArray<ushort>(new ushort[] { 0 }),
                    Group = 0
                };
            }
            chunk._tiles = tiles;
            MeshChunks.Add(host);

            // Start registers with the mesh system, or falls back to pool objects when the DecoMesh flag is off.
            host.SetActive(true);
            return $"mesh: DecoChunk with {byTile.Count} tile(s), reads back {chunk.InstanceCount} of {points.Count}";
        }

        private static int PoolLoaded()
        {
            int loaded = 0;
            foreach (PackObjContainer container in PoolPlaced)
            {
                if (container.IsLoaded)
                {
                    loaded++;
                }
            }
            return loaded;
        }

        private static string Stats()
        {
            string dormant = OWPoolHandler.TryGet(out OWPoolHandler handler) && handler != null ? handler.DormantObjectCount.ToString() : "?";
            string result = $"pool: {PoolLoaded()}/{PoolPlaced.Count} loaded, dormant {dormant}";
            DecoMeshSystem? mesh = DecoMeshSystem.Instance;
            if (mesh == null)
            {
                return result + " | mesh: no instance";
            }
            return result + $" | mesh: chunks {mesh.ChunkCount}, cells {mesh.CellCount}, built tiles {mesh.BuiltTileCount}, queued {mesh.QueuedTileCount}, " +
                   $"loading {mesh.LoadingTileCount}, vertices {mesh.BuiltVertexCount}, shadow tiles {mesh.BuiltShadowTileCount}, " +
                   $"skipped quads {mesh.SkippedQuadCount}, rebuilds {mesh.RebuildCount}";
        }

        private static string Clear()
        {
            if (OWPoolHandler.TryGet(out OWPoolHandler handler) && handler != null)
            {
                foreach (PackObjContainer container in PoolPlaced)
                {
                    handler.UnregisterPackableObject(container.Cast<IPackableObject>());
                    container.ReleaseAsset();
                }
            }
            PoolPlaced.Clear();

            foreach (GameObject host in MeshChunks)
            {
                if (host != null)
                {
                    Object.Destroy(host);
                }
            }
            MeshChunks.Clear();
            return "cleared";
        }
    }
}
