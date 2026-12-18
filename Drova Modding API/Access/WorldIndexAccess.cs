using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using Drova_Modding_API.GlobalFields;
using Drova_Modding_API.Systems.World;
using Il2CppDrova;
using Il2CppDrova.Packables;
using Il2CppDrova.Saveables;
using Il2CppInterop.Runtime;
using MelonLoader;
using UnityEngine;

namespace Drova_Modding_API.Access
{
    /// <summary>
    /// Every authored pickup, container, teleporter, interactable and NPC spawner of the world, generated offline from the
    /// game's bundles by <c>Python/worldIndex.py</c>. Queries allocate nothing and touch no game objects, so they are safe
    /// every frame. Pickup state is read once per loaded save over several frames, then kept current from
    /// <see cref="GameEvents.OnPickUpOnceLooted"/>.
    /// </summary>
    public static class WorldIndexAccess
    {
        private const float ChunkSize = 1600f;
        private const int PickedChecksPerFrame = 64;
        private const string ResourceName = "WorldIndex.tsv.gz";

        private static readonly KindData[] Kinds;
        private static readonly WorldItemStack[] Items;
        private static readonly bool[] Picked;
        private static int _refreshVersion;
        private static int _guidStringOffset = -1;

        /// <summary>How long the startup parse took, for diagnostics.</summary>
        internal static double LoadMilliseconds { get; private set; }

        private static bool _initialized;

        /// <summary>
        /// A pickup in <see cref="All"/> was taken in the current save. The argument is its index.
        /// </summary>
        public static event Action<int>? OnPickupTaken;

        /// <summary>
        /// <see cref="IsPicked"/> reflects the loaded save. False in menus, from the moment a world unloads, and for a few
        /// frames after each load.
        /// </summary>
        public static bool IsPickedStateReady { get; private set; }

        static WorldIndexAccess()
        {
            long started = Stopwatch.GetTimestamp();
            List<string>[] rows = [[], [], [], [], []];
            Stream? stream = typeof(WorldIndexAccess).Assembly.GetManifestResourceStream(ResourceName);
            if (stream == null)
            {
                MelonLogger.Error($"[WorldIndex] Embedded resource {ResourceName} is missing, the world index is empty.");
            }
            else
            {
                using StreamReader reader = new(new GZipStream(stream, CompressionMode.Decompress), Encoding.UTF8);
                int kind = -1;
                while (reader.ReadLine() is { } line)
                {
                    if (line.StartsWith('#'))
                    {
                        kind++;
                    }
                    else if (kind >= 0 && kind < rows.Length && line.Length > 0)
                    {
                        rows[kind].Add(line);
                    }
                }
            }

            List<WorldItemStack> items = [];
            Dictionary<string, string> strings = new(StringComparer.Ordinal);
            Kinds = new KindData[rows.Length];
            for (int kind = 0; kind < rows.Length; kind++)
            {
                Kinds[kind] = new KindData((WorldObjectKind)kind, rows[kind], items, strings);
            }

            Items = items.ToArray();
            Picked = new bool[Kinds[(int)WorldObjectKind.Pickup].Objects.Length];
            LoadMilliseconds = (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
        }

        /// <summary>
        /// Every object of a kind, sorted by scene.
        /// </summary>
        public static ReadOnlySpan<WorldObject> All(WorldObjectKind kind) => Kinds[(int)kind].Objects;

        /// <summary>
        /// The objects of a kind in one scene, for example <c>Scene_Overworld_Cooked_Core_2_2</c>. Empty for an unknown scene.
        /// </summary>
        public static ReadOnlySpan<WorldObject> InScene(WorldObjectKind kind, string scene)
        {
            KindData data = Kinds[(int)kind];
            return data.SceneRanges.TryGetValue(scene, out (int Start, int Count) range)
                ? new ReadOnlySpan<WorldObject>(data.Objects, range.Start, range.Count)
                : ReadOnlySpan<WorldObject>.Empty;
        }

        /// <summary>
        /// The objects of a kind whose position lies in a streaming chunk: <c>foreach (ref readonly WorldObject o in ...)</c>.
        /// </summary>
        public static WorldQuery InChunk(WorldObjectKind kind, Vector2Int chunk) =>
            new(Kinds[(int)kind], chunk.m_X, chunk.m_Y, chunk.m_X, chunk.m_Y, 0f, 0f, float.PositiveInfinity);

        /// <summary>
        /// The objects of a kind within <paramref name="radius"/> of <paramref name="centre"/>, chunk by chunk.
        /// </summary>
        public static WorldQuery InRadius(WorldObjectKind kind, Vector2 centre, float radius) =>
            new(Kinds[(int)kind], ChunkCoord(centre.x - radius), ChunkCoord(centre.y - radius), ChunkCoord(centre.x + radius),
                ChunkCoord(centre.y + radius), centre.x, centre.y, radius * radius);

        /// <summary>
        /// The object at <paramref name="index"/> in <see cref="All"/>.
        /// </summary>
        public static ref readonly WorldObject Get(WorldObjectKind kind, int index) => ref Kinds[(int)kind].Objects[index];

        /// <summary>
        /// Finds an object by its save guid.
        /// </summary>
        public static bool TryFind(WorldObjectKind kind, Guid guid, out int index) => Kinds[(int)kind].ByGuid.TryGetValue(guid, out index);

        /// <summary>
        /// Finds an object by its save guid in text form. Parses without allocating.
        /// </summary>
        public static bool TryFind(WorldObjectKind kind, ReadOnlySpan<char> guid, out int index)
        {
            index = 0;
            return Guid.TryParseExact(guid, "D", out Guid parsed) && TryFind(kind, parsed, out index);
        }

        /// <summary>
        /// Finds the object a game <see cref="GuidComponent"/> belongs to. Reads its guid in place in game memory, so nothing
        /// is allocated.
        /// </summary>
        public static unsafe bool TryFind(WorldObjectKind kind, GuidComponent guidComponent, out int index)
        {
            index = 0;
            if (guidComponent == null)
            {
                return false;
            }

            if (_guidStringOffset < 0)
            {
                IntPtr field = IL2CPP.GetIl2CppField(Il2CppClassPointerStore<GuidComponent>.NativeClassPtr, nameof(GuidComponent._guidString));
                _guidStringOffset = (int)IL2CPP.il2cpp_field_get_offset(field);
            }

            IntPtr text = *(IntPtr*)((byte*)guidComponent.Pointer + _guidStringOffset);
            return text != IntPtr.Zero && TryFind(kind, new ReadOnlySpan<char>(IL2CPP.il2cpp_string_chars(text), IL2CPP.il2cpp_string_length(text)), out index);
        }

        /// <summary>
        /// The authored item stacks of a pickup or container.
        /// </summary>
        public static ReadOnlySpan<WorldItemStack> ItemsOf(in WorldObject worldObject) =>
            new(Items, worldObject.ItemStart, worldObject.ItemCount);

        /// <summary>
        /// Whether the pickup at <paramref name="pickupIndex"/> was taken in the loaded save. See <see cref="IsPickedStateReady"/>.
        /// </summary>
        public static bool IsPicked(int pickupIndex) => Picked[pickupIndex];

        /// <summary>
        /// The streaming chunk of a world position.
        /// </summary>
        public static Vector2Int ChunkOf(Vector2 position) => new()
        {
            m_X = ChunkCoord(position.x), m_Y = ChunkCoord(position.y),
        };

        internal static void Initialize()
        {
            if (_initialized)
            {
                return;
            }

            _initialized = true;
            GameEvents.OnPickUpOnceLooted += OnPickUpOnceLooted;
            PlayerAccess.OnPlayerFound += _ => MelonCoroutines.Start(RefreshPicked(++_refreshVersion));
            SceneStreamAccess.OnSceneUnloaded += OnSceneUnloaded;
        }

        /// <summary>
        /// The world is gone, so the old save's pickup state stops counting until the next one has been read.
        /// </summary>
        private static void OnSceneUnloaded(string scene)
        {
            if (scene != SceneNames.GameplayMain)
            {
                return;
            }

            _refreshVersion++;
            IsPickedStateReady = false;
        }

        private static int ChunkCoord(float value) => (int)MathF.Floor(value / ChunkSize);

        private static long ChunkKey(int x, int y) => ((long)x << 32) | (uint)y;

        private static IEnumerator RefreshPicked(int version)
        {
            IsPickedStateReady = false;
            WorldObject[] pickups = Kinds[(int)WorldObjectKind.Pickup].Objects;
            for (int i = 0; i < pickups.Length; i++)
            {
                if (version != _refreshVersion)
                {
                    yield break;
                }

                // The game's check builds "GO#" + key itself, so this cannot be allocation free. It runs once per load.
                Guid guid = pickups[i].Guid;
                Picked[i] = guid != Guid.Empty && PickedUpPackCondition.IsPicked(guid.ToString("D"));
                if ((i + 1) % PickedChecksPerFrame == 0)
                {
                    yield return null;
                }
            }

            IsPickedStateReady = true;
        }

        private static void OnPickUpOnceLooted(Saveable_PickUp_Once once)
        {
            SaveRoot_Guid? saveRoot = once.GetComponent<SaveRoot_Guid>();
            GuidComponent? guidComponent = saveRoot != null ? saveRoot._guidComponent : null;
            if (guidComponent == null || !TryFind(WorldObjectKind.Pickup, guidComponent, out int index))
            {
                return;
            }

            Picked[index] = true;
            OnPickupTaken?.Invoke(index);
        }

        /// <summary>
        /// A chunk or radius query over one kind. Enumerate it with <c>foreach (ref readonly WorldObject o in query)</c>.
        /// </summary>
        public ref struct WorldQuery
        {
            private readonly KindData _data;
            private readonly int _minX;
            private readonly int _maxX;
            private readonly int _maxY;
            private readonly float _centreX;
            private readonly float _centreY;
            private readonly float _radiusSquared;
            private int _x;
            private int _y;
            private ReadOnlySpan<int> _slice;
            private int _i;

            internal WorldQuery(KindData data, int minX, int minY, int maxX, int maxY, float centreX, float centreY, float radiusSquared)
            {
                _data = data;
                _minX = minX;
                _maxX = maxX;
                _maxY = maxY;
                _centreX = centreX;
                _centreY = centreY;
                _radiusSquared = radiusSquared;
                _x = minX - 1;
                _y = minY;
                _slice = ReadOnlySpan<int>.Empty;
                _i = -1;
            }

            /// <summary>The object at the current position.</summary>
            public ref readonly WorldObject Current => ref _data.Objects[_slice[_i]];

            /// <summary>The query enumerates itself.</summary>
            public WorldQuery GetEnumerator() => this;

            /// <summary>Advances to the next object in range.</summary>
            public bool MoveNext()
            {
                while (true)
                {
                    while (++_i < _slice.Length)
                    {
                        Vector2 position = _data.Objects[_slice[_i]].Position;
                        float dx = position.x - _centreX;
                        float dy = position.y - _centreY;
                        if (dx * dx + dy * dy <= _radiusSquared)
                        {
                            return true;
                        }
                    }

                    if (!NextChunk())
                    {
                        return false;
                    }
                }
            }

            private bool NextChunk()
            {
                while (true)
                {
                    if (++_x > _maxX)
                    {
                        _x = _minX;
                        if (++_y > _maxY)
                        {
                            return false;
                        }
                    }

                    if (_data.ChunkRanges.TryGetValue(ChunkKey(_x, _y), out (int Start, int Count) range))
                    {
                        _slice = new ReadOnlySpan<int>(_data.ChunkOrder, range.Start, range.Count);
                        _i = -1;
                        return true;
                    }
                }
            }
        }

        internal sealed class KindData
        {
            internal readonly WorldObject[] Objects;
            internal readonly int[] ChunkOrder;
            internal readonly Dictionary<long, (int Start, int Count)> ChunkRanges = new();
            internal readonly Dictionary<string, (int Start, int Count)> SceneRanges = new(StringComparer.Ordinal);
            internal readonly Dictionary<Guid, int> ByGuid = new();

            internal KindData(WorldObjectKind kind, List<string> rows, List<WorldItemStack> items, Dictionary<string, string> strings)
            {
                Objects = new WorldObject[rows.Count];
                for (int i = 0; i < rows.Count; i++)
                {
                    WorldObject parsed = Parse(kind, i, rows[i], items, strings);
                    Objects[i] = parsed;
                    SceneRanges[parsed.Scene] = SceneRanges.TryGetValue(parsed.Scene, out (int Start, int Count) range)
                        ? (range.Start, range.Count + 1)
                        : (i, 1);
                    if (parsed.Guid != Guid.Empty)
                    {
                        ByGuid.TryAdd(parsed.Guid, i);
                    }
                }

                ChunkOrder = new int[rows.Count];
                long[] keys = new long[rows.Count];
                for (int i = 0; i < rows.Count; i++)
                {
                    ChunkOrder[i] = i;
                    keys[i] = ChunkKey(ChunkCoord(Objects[i].Position.x), ChunkCoord(Objects[i].Position.y));
                }

                Array.Sort(keys, ChunkOrder);
                for (int i = 0; i < keys.Length; i++)
                {
                    ChunkRanges[keys[i]] = ChunkRanges.TryGetValue(keys[i], out (int Start, int Count) range)
                        ? (range.Start, range.Count + 1)
                        : (i, 1);
                }
            }

            private static WorldObject Parse(WorldObjectKind kind, int index, string row, List<WorldItemStack> items, Dictionary<string, string> strings)
            {
                string[] f = row.Split('\t');
                float x = float.Parse(f[2], CultureInfo.InvariantCulture);
                float y = float.Parse(f[3], CultureInfo.InvariantCulture);
                int flags = int.Parse(f[8], CultureInfo.InvariantCulture);
                int itemStart = items.Count;
                if (f[10].Length > 0)
                {
                    foreach (string stack in f[10].Split(';'))
                    {
                        string[] s = stack.Split(',');
                        items.Add(new WorldItemStack
                        {
                            ItemId = Shared(s[0], strings), Amount = int.Parse(s[1], CultureInfo.InvariantCulture), IsGarbage = s[2] == "1",
                        });
                    }
                }

                return new WorldObject
                {
                    Kind = kind,
                    Index = index,
                    Name = Shared(f[0], strings),
                    Scene = Shared(f[1], strings),
                    Position = new Vector2
                    {
                        x = x, y = y,
                    },
                    Guid = f[4].Length > 0 ? Guid.ParseExact(f[4], "D") : Guid.Empty,
                    Detail = Shared(f[5], strings),
                    Target = new Vector2
                    {
                        x = float.Parse(f[6], CultureInfo.InvariantCulture), y = float.Parse(f[7], CultureInfo.InvariantCulture),
                    },
                    IsPacked = (flags & 1) != 0,
                    IsNpc = (flags & 2) != 0,
                    Condition = f[9],
                    ItemStart = itemStart,
                    ItemCount = items.Count - itemStart,
                };
            }

            private static string Shared(string value, Dictionary<string, string> strings)
            {
                if (strings.TryGetValue(value, out string? shared))
                {
                    return shared;
                }

                strings[value] = value;
                return value;
            }
        }
    }
}