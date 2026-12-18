"""Lists the prop kinds baked into Drova's overworld chunk scenes, with one source scene and path per kind.

Writes the map editor's scene prop catalog, Drova Modding API/Systems/MapEditor/MapScenePropCatalog.g.cs, from the game's
Addressables scene bundles (UnityPy). Rerun after a game update, after Python/envPrefabCatalog.py:
    python Python/scenePropCatalog.py ["<game dir>"]

A prop is a GameObject three levels deep (<category root>/<sublayer>/<prop>) with a SpriteRenderer in its subtree. Kinds that are
already addressable environment prefabs (MapPrefabCatalog.g.cs), actors, observers, perception clues and hit volumes are left out.
Since the cooked-chunk update most static props are pack entries (PackableChunkRepo) and no GameObjects at all, so they are not here.
"""
import base64
import collections
import json
import multiprocessing
import os
import re
import struct
import sys

import UnityPy

from envPrefabCatalog import key_at

GAME = next((a for a in sys.argv[1:] if not a.startswith("--")), r"C:\Program Files (x86)\Steam\steamapps\common\Drova - Forsaken Kin")
AA = os.path.join(GAME, "Drova_Data", "StreamingAssets", "aa")
HERE = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.join(HERE, "..", "Drova Modding API", "Systems", "MapEditor", "MapScenePropCatalog.g.cs")
PREFABS = os.path.join(HERE, "..", "Drova Modding API", "Systems", "MapEditor", "MapPrefabCatalog.g.cs")

# Only the scripts that decide the tier or exclude a kind are named, every other script counts as gameplay.
NAMED = {"OW_ActivatedObject", "WindEffected", "Just2D_SpriteRenderer", "GuidComponent", "TransformGuidComponent", "SaveRoot_Guid",
         "NonFloorBaking", "Fading_SpriteRenderer", "BecameVisibleCallback", "RainBlocker", "DisableGameObjectThroughOption",
         "CullAnimatorPlaybackGraph", "OnStart_SyncAnimWithTilemap", "OnStart_SetAnimatorFloatParam", "PeriodicAnimation",
         "FireFlicker", "AnimatedSpriteModule", "Actor", "LazyActor"}
STATIC = {"SpriteRenderer", "OW_ActivatedObject", "PolygonCollider2D", "BoxCollider2D", "CircleCollider2D", "CapsuleCollider2D",
          "EdgeCollider2D", "Rigidbody2D", "SortingGroup", "WindEffected", "Just2D_SpriteRenderer", "GuidComponent", "TransformGuidComponent",
          "SaveRoot_Guid", "NonFloorBaking", "Fading_SpriteRenderer", "BecameVisibleCallback", "RainBlocker", "DisableGameObjectThroughOption"}
ANIM = {"Animator", "CullAnimatorPlaybackGraph", "OnStart_SyncAnimWithTilemap", "OnStart_SetAnimatorFloatParam", "PeriodicAnimation",
        "ParticleSystem", "ParticleSystemRenderer", "FireFlicker", "AnimatedSpriteModule"}
LOGIC_NAME = re.compile(r"OBS|Observer|\w*Bhvrs|Filter|Perception|HitReceiver")
VARIANT = re.compile(r"[_/](Chap\d|Destroyed|Untouched)")
SCENE = re.compile(r"/(Scene_Overworld_[^/]+)\.unity$")
LAYER = re.compile(r"Scene_Overworld_(?:Cooked_)?(.+?)_-?\d+_-?\d+(?:_P\d+)?$")

_scripts = {}


def scene_bundles(scene=SCENE):
    """Bundle file -> names of the scenes matching <scene> (default: overworld chunks) that the catalog lists as keys."""
    catalog = json.load(open(os.path.join(AA, "catalog.json"), encoding="utf-8"))
    ids = catalog["m_InternalIds"]
    keys = base64.b64decode(catalog["m_KeyDataString"])
    buckets = base64.b64decode(catalog["m_BucketDataString"])
    entries = base64.b64decode(catalog["m_EntryDataString"])
    entry_rows = [struct.unpack_from("<7i", entries, 4 + i * 28) for i in range(struct.unpack_from("<i", entries, 0)[0])]
    bucket_entries, names = [], set()
    pos = 4
    for _ in range(struct.unpack_from("<i", buckets, 0)[0]):
        data_offset, count = struct.unpack_from("<2i", buckets, pos)
        bucket_entries.append(struct.unpack_from("<%di" % count, buckets, pos + 8))
        pos += 8 + 4 * count
        names.add(key_at(keys, data_offset))

    by_bundle = collections.defaultdict(set)
    for internal, _, dependency, *_ in entry_rows:
        match = scene.search(ids[internal])
        if match and match.group(1) in names and dependency >= 0:
            bundle = ids[entry_rows[bucket_entries[dependency][0]][0]].split("}")[-1].lstrip("/\\")
            by_bundle[bundle].add(match.group(1))
    return by_bundle


def script_name(sf, pptr):
    """Class name of a MonoBehaviour's script; the MonoScript bundle is named after its CAB."""
    file_id = pptr["m_FileID"]
    if file_id == 0 or file_id > len(sf.externals):
        return "MonoBehaviour"
    cab = os.path.basename(sf.externals[file_id - 1].path).lower()
    if cab not in _scripts:
        _scripts[cab] = {}
        path = os.path.join(AA, "StandaloneWindows64", cab[len("cab-"):] + ".bundle")
        if os.path.exists(path):
            for o in UnityPy.load(path).objects:
                if o.type.name == "MonoScript":
                    _scripts[cab][o.path_id] = o.read().m_ClassName
    name = _scripts[cab].get(pptr["m_PathID"], "MonoBehaviour")
    return name if name in NAMED else "MonoBehaviour"


def scan(job):
    """Every prop-level instance of the chunk scenes in one bundle as (name, component types, scene, path, root dup, any dup)."""
    bundle, wanted = job
    env = UnityPy.load(os.path.join(AA, bundle))
    cab_scene = {}
    for o in env.objects:
        if o.type.name == "AssetBundle":
            for scene_path, cab in o.read_typetree().get("m_SceneHashes", []):
                match = SCENE.search(scene_path)
                if match and match.group(1) in wanted:
                    cab_scene[cab.lower()] = match.group(1)

    out = []
    for cab, sf in env.cabs.items():
        scene = cab_scene.get(cab.lower())
        if scene is None:
            continue
        names, comps, types, father, children, go_of = {}, {}, {}, {}, {}, {}
        for pid, o in sf.objects.items():
            kind = o.type.name
            if kind == "GameObject":
                t = o.read_typetree()
                names[pid] = t["m_Name"]
                comps[pid] = [c["component"]["m_PathID"] for c in t["m_Component"]]
            elif kind in ("Transform", "RectTransform"):
                t = o.read_typetree()
                go_of[pid] = t["m_GameObject"]["m_PathID"]
                father[pid] = t["m_Father"]["m_PathID"]
                children[pid] = [c["m_PathID"] for c in t["m_Children"]]
            elif kind == "MonoBehaviour":
                types[pid] = script_name(sf, o.read_typetree()["m_Script"])
            else:
                types[pid] = kind

        def segments(siblings):
            seen, dup = collections.Counter(), collections.Counter(names[go_of[t]] for t in siblings)
            for t in siblings:
                name = names[go_of[t]]
                k = seen[name]
                seen[name] += 1
                yield t, name + ("[%d]" % k if k or name.endswith("]") else ""), dup[name] > 1

        def subtree(t, acc):
            acc.update(types.get(c, "") for c in comps[go_of[t]])
            for c in children[t]:
                subtree(c, acc)
            return acc

        roots = sorted(t for t, f in father.items() if f == 0)
        for r, rseg, rdup in segments(roots):
            for s, sseg, sdup in segments(children[r]):
                for p, pseg, pdup in segments(children[s]):
                    kinds = subtree(p, set()) - {"Transform", "RectTransform", ""}
                    out.append((names[go_of[p]], kinds, scene, "/".join((rseg, sseg, pseg)), rdup, rdup or sdup or pdup))
    return out


def main():
    jobs = sorted(scene_bundles().items())
    scenes = sum(len(s) for _, s in jobs)
    addressable = {os.path.basename(p)[:-7] for p in re.findall(r'\("([^"]+\.prefab)"', open(PREFABS, encoding="utf-8").read())}
    kinds, instances = collections.defaultdict(set), collections.defaultdict(list)
    with multiprocessing.Pool(4) as pool:
        for rows in pool.imap_unordered(scan, jobs, chunksize=4):
            for name, types, scene, path, rdup, dup in rows:
                kinds[name] |= types
                instances[name].append((rdup, bool(VARIANT.search(scene + "/" + path)), dup, scene, path))

    props = []
    for name, types in kinds.items():
        if "SpriteRenderer" not in types or name in addressable or types & {"Actor", "LazyActor"} or LOGIC_NAME.match(name):
            continue
        tier = "Decor" if types <= STATIC else "Animated" if types <= STATIC | ANIM else "Gameplay"
        rdup, _, dup, scene, path = min(instances[name])
        props.append((tier + "/" + LAYER.match(scene).group(1), name, scene, path, rdup, dup))
    props.sort()

    def cs(s):
        return '"' + s.replace("\\", "\\\\").replace('"', '\\"') + '"'

    lines = [
        "// <auto-generated> by Python/scenePropCatalog.py from the game's Addressables scene bundles. Do not edit. </auto-generated>",
        "namespace Drova_Modding_API.Systems.MapEditor",
        "{",
        "    internal static partial class MapScenePropCatalog",
        "    {",
        "        /// <summary>",
        "        /// Every prop kind baked into the overworld chunk scenes: name, category, one source scene and the prop's path in it.",
        "        /// </summary>",
        "        internal static readonly (string Name, string Category, string Scene, string Path)[] Props =",
        "        [",
    ]
    lines += ["            (%s, %s, %s, %s)," % (cs(n), cs(c), cs(s), cs(p)) for c, n, s, p, _, _ in props]
    lines += ["        ];", "    }", "}", ""]
    open(OUT, "w", encoding="utf-8", newline="\r\n").write("\n".join(lines))
    tiers = collections.Counter(c.split("/")[0] for c, *_ in props)
    print("%d scenes in %d bundles, %d props -> %s" % (scenes, len(jobs), len(props), os.path.normpath(OUT)))
    print("  " + ", ".join("%s %d" % t for t in sorted(tiers.items())))
    print("  %d with a duplicated root name, %d with any duplicated name on the path" % (sum(p[4] for p in props), sum(p[5] for p in props)))


if __name__ == "__main__":
    main()
