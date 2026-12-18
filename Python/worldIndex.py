"""Builds the world index: every pickup, container, teleporter, interactable and lazy NPC spawner of the game, read from
the Addressables bundles (scenes, pack entries and pool prefabs) with UnityPy.

Writes Drova Modding API/Systems/World/WorldIndex.tsv.gz, embedded in the API DLL. Rerun after a game update:
    python Python/worldIndex.py ["<game dir>"]
Set WORLD_INDEX_JSON=<file> to write the collected data as JSON instead, for inspection.

Packed objects (PackableChunkRepo entries) take their kind and items from their pool prefab. Scene objects come from the
scene's own components. Duplicates between an old layer scene and its cooked copy are dropped by save guid, or by name and
position for objects without one.
"""
import collections
import gzip
import glob
import json
import multiprocessing
import os
import re
import sys

import UnityPy

import scenePropCatalog as spc

JSON_OUT = os.environ.get("WORLD_INDEX_JSON")
BD = os.path.join(spc.AA, "StandaloneWindows64")
OUT = os.path.join(spc.HERE, "..", "Drova Modding API", "Systems", "World", "WorldIndex.tsv.gz")
ANY_SCENE = re.compile(r"/([^/]+)\.unity$")
CHUNK = 1600.0
WORKERS = 4
INVENTORY_SAVEABLES = ("Saveable_Inventory", "Saveable_LootInventory")

_scripts = {}


def class_name(sf, pptr):
    """Class name of a MonoBehaviour's script, or None. The MonoScript bundle is named after its CAB."""
    file_id = pptr["m_FileID"]
    if file_id == 0 or file_id > len(sf.externals):
        return None
    cab = os.path.basename(sf.externals[file_id - 1].path).lower()
    if cab not in _scripts:
        _scripts[cab] = {}
        path = os.path.join(BD, cab[len("cab-"):] + ".bundle")
        if os.path.exists(path):
            for o in UnityPy.load(path).objects:
                if o.type.name == "MonoScript":
                    _scripts[cab][o.path_id] = o.read().m_ClassName
    return _scripts[cab].get(pptr["m_PathID"])


def ext_ref(sf, pptr):
    """A PPtr as (cab, path id), or None when it is null."""
    if not pptr or not pptr.get("m_PathID"):
        return None
    file_id = pptr["m_FileID"]
    if file_id == 0:
        return sf.name.lower(), pptr["m_PathID"]
    if file_id > len(sf.externals):
        return None
    return os.path.basename(sf.externals[file_id - 1].path).lower(), pptr["m_PathID"]


class Objects:
    """One serialized file's GameObjects, transforms and MonoBehaviours, with world positions and name lookups."""

    def __init__(self, sf):
        self.sf = sf
        self.name, self.father, self.local, self.tr_of, self.depth_cache = {}, {}, {}, {}, {}
        self.mb = {}
        self.by_go = collections.defaultdict(dict)
        for pid, o in sf.objects.items():
            kind = o.type.name
            if kind == "GameObject":
                self.name[pid] = o.read_typetree()["m_Name"]
            elif kind in ("Transform", "RectTransform"):
                t = o.read_typetree()
                go = t["m_GameObject"]["m_PathID"]
                self.tr_of[go] = pid
                self.father[pid] = t["m_Father"]["m_PathID"]
                self.local[pid] = (go, t["m_LocalPosition"]["x"], t["m_LocalPosition"]["y"])
            elif kind == "MonoBehaviour":
                try:
                    t = o.read_typetree()
                except Exception:
                    continue
                cls = class_name(sf, t["m_Script"])
                if cls:
                    go = t["m_GameObject"]["m_PathID"]
                    self.mb[pid] = (cls, t, go)
                    self.by_go[go][cls] = t

    def pos(self, go):
        x = y = 0.0
        t = self.tr_of.get(go)
        while t in self.local:
            _, lx, ly = self.local[t]
            x += lx
            y += ly
            t = self.father.get(t)
        return round(x, 2), round(y, 2)

    def prop_root(self, go):
        """The prop-level ancestor (third level, <group>/<sublayer>/<prop>) of a scene object, or the object itself."""
        chain = []
        t = self.tr_of.get(go)
        while t in self.local:
            chain.append(self.local[t][0])
            t = self.father.get(t)
        return chain[-3] if len(chain) >= 3 else go

    def local_mb(self, pptr):
        if not pptr or pptr.get("m_FileID", 0) != 0:
            return None
        hit = self.mb.get(pptr.get("m_PathID"))
        return hit[1] if hit else None

    def guid_of(self, save_root_guid):
        gc = self.local_mb(save_root_guid.get("_guidComponent"))
        return (gc or {}).get("_guidString") or ""

    def items(self, slots):
        out = []
        for slot in slots or []:
            ref = ext_ref(self.sf, slot.get("_item"))
            if ref:
                out.append((ref, slot.get("_amount") or 1, 1 if slot.get("_isGarbage") else 0))
        return out

    def pickup_items(self, once):
        loot_all = self.local_mb(once.get("_lootAll"))
        inventory = self.local_mb((loot_all or {}).get("_loot"))
        return self.items((inventory or {}).get("_inventoryItems"))

    def container_items(self, saveable):
        lb = self.local_mb(saveable.get("_lootBhvr"))
        items = self.items(((lb or {}).get("_lootBhvr") or {}).get("_fixLoot"))
        inventory = self.local_mb(saveable.get("_inventory"))
        return items + self.items((inventory or {}).get("_inventoryItems"))

    def category(self, interaction):
        return ext_ref(self.sf, interaction.get("_interactionCategory"))


def cab_names(path):
    try:
        env = UnityPy.load(path)
    except Exception:
        return []
    return [(cab.lower(), os.path.relpath(path, BD)) for cab in env.cabs]


def scan_pool_prefab(path):
    """A pool prefab's pack key, its kind and what it holds."""
    env = UnityPy.load(path)
    for cab, sf in env.cabs.items():
        if not hasattr(sf, "objects"):
            continue
        objs = Objects(sf)
        key, kind, items, category, guid_holder = None, "other", [], None, False
        for cls, t, go in objs.mb.values():
            if cls == "PackableObject":
                key = t["_data"]["Guid"]
            elif cls == "Saveable_PickUp_Once":
                kind, items = "pickup", objs.pickup_items(t)
            elif cls in INVENTORY_SAVEABLES and kind != "pickup":
                kind, items = "container", objs.container_items(t)
            elif cls == "Interaction" and category is None:
                category = objs.category(t)
            elif cls in ("OW_Teleporter", "LazyActor"):
                kind = cls
            elif cls == "SaveRoot_Guid":
                guid_holder = True
        if key:
            if kind == "other" and category:
                kind = "interactable"
            return key, {"kind": kind, "items": items, "category": category, "saved": guid_holder,
                         "prefab": os.path.relpath(path, BD)}
    return None


def scan_scene_bundle(job):
    bundle, wanted = job
    env = UnityPy.load(os.path.join(spc.AA, bundle))
    cab_scene = {}
    for o in env.objects:
        if o.type.name == "AssetBundle":
            for scene_path, cab in o.read_typetree().get("m_SceneHashes", []):
                match = ANY_SCENE.search(scene_path)
                if match and match.group(1) in wanted:
                    cab_scene[cab.lower()] = match.group(1)

    rows = []
    for cab, sf in env.cabs.items():
        scene = cab_scene.get(cab.lower())
        if scene is None or not hasattr(sf, "objects"):
            continue
        objs = Objects(sf)
        for cls, t, go in objs.mb.values():
            if cls == "PackableChunkRepo":
                refs = {r["rid"]: r for r in t.get("references", {}).get("RefIds", [])}
                for entry in t.get("_packableObjects", []):
                    r = refs.get(entry.get("rid"))
                    if not r or r["type"]["class"] != "PackObjContainer":
                        continue
                    d = r["data"]
                    save_key, conditions = "", []
                    for c in d.get("_conditions", []):
                        cr = refs.get(c.get("rid"))
                        if not cr:
                            continue
                        if cr["type"]["class"] == "PickedUpPackCondition":
                            save_key = cr["data"].get("_saveKey", "")
                        else:
                            conditions.append(cr["type"]["class"] + ":" + json.dumps(cr["data"], sort_keys=True, default=str))
                    p = d["_spawnPosition"]
                    rows.append(("pack", scene, {"key": d["_guid"], "x": round(p["x"], 2), "y": round(p["y"], 2),
                                                 "flip": d.get("_isFlipped", 0), "save": save_key or d.get("_instanceGuid", ""),
                                                 "conditions": conditions}))
            elif cls == "Saveable_PickUp_Once":
                root = (t.get("_pickUpRoot") or {}).get("m_PathID") or go
                guid = objs.guid_of(objs.by_go[go].get("SaveRoot_Guid", {}))
                x, y = objs.pos(root)
                rows.append(("pickup", scene, {"name": objs.name.get(root, ""), "x": x, "y": y, "save": guid,
                                               "items": objs.pickup_items(t)}))
            elif cls == "SaveRoot_Guid":
                sibs = objs.by_go[go]
                saveable = next((sibs[s] for s in INVENTORY_SAVEABLES if s in sibs), None)
                if saveable is None:
                    continue
                root = (t.get("_saveRoot") or {}).get("m_PathID") or go
                x, y = objs.pos(root)
                rows.append(("container", scene, {"name": objs.name.get(root, ""), "x": x, "y": y, "save": objs.guid_of(t),
                                                  "items": objs.container_items(saveable)}))
            elif cls == "OW_Teleporter":
                x, y = objs.pos(go)
                target = t.get("_targetPos") or {}
                rows.append(("teleporter", scene, {"name": objs.name.get(objs.prop_root(go), ""), "x": x, "y": y,
                                                   "tx": round(target.get("x", 0.0), 2), "ty": round(target.get("y", 0.0), 2)}))
            elif cls == "LazyActor":
                gc = objs.by_go[go].get("GuidComponent", {})
                x, y = objs.pos(go)
                rows.append(("npc", scene, {"name": objs.name.get(go, ""), "x": x, "y": y, "save": gc.get("_guidString", ""),
                                            "prefab": (t.get("_actorReference") or {}).get("m_AssetGUID", ""),
                                            "is_npc": 1 if t.get("_isNpc") else 0}))
            elif cls == "Interaction":
                root = objs.prop_root(go)
                x, y = objs.pos(root)
                rows.append(("interaction", scene, {"name": objs.name.get(root, ""), "x": x, "y": y,
                                                    "category": objs.category(t), "root": root}))
    return rows


def resolve_names(refs, cab_index, field):
    """(cab, path id) -> the object's <field>, falling back to m_Name, loading each bundle once."""
    by_bundle = collections.defaultdict(set)
    for ref in refs:
        if ref[0] in cab_index:
            by_bundle[cab_index[ref[0]]].add(ref)
    out = {}
    for bundle, wanted in by_bundle.items():
        env = UnityPy.load(os.path.join(BD, bundle))
        for cab, sf in env.cabs.items():
            if not hasattr(sf, "objects"):
                continue
            for c, pid in wanted:
                if c == cab.lower() and pid in sf.objects:
                    t = sf.objects[pid].read_typetree()
                    out[(c, pid)] = t.get(field) or t.get("m_Name") or ""
    return out


def prefab_paths():
    """Addressable guid -> asset path, from the catalog."""
    import base64
    import struct
    from envPrefabCatalog import key_at
    catalog = json.load(open(os.path.join(spc.AA, "catalog.json"), encoding="utf-8"))
    ids = catalog["m_InternalIds"]
    keys = base64.b64decode(catalog["m_KeyDataString"])
    buckets = base64.b64decode(catalog["m_BucketDataString"])
    entries = base64.b64decode(catalog["m_EntryDataString"])
    entry_ids = [struct.unpack_from("<7i", entries, 4 + i * 28)[0] for i in range(struct.unpack_from("<i", entries, 0)[0])]
    out, pos = {}, 4
    for _ in range(struct.unpack_from("<i", buckets, 0)[0]):
        data_offset, count = struct.unpack_from("<2i", buckets, pos)
        bucket = struct.unpack_from("<%di" % count, buckets, pos + 8)
        pos += 8 + 4 * count
        key = key_at(keys, data_offset)
        if key and re.match(r"^[0-9a-f]{32}$", key):
            for e in bucket:
                if ids[entry_ids[e]].endswith(".prefab"):
                    out[key] = ids[entry_ids[e]]
    return out


def chunk_of(x, y):
    return int(x // CHUNK), int(y // CHUNK)


def main():
    bundles = [p for p in glob.glob(os.path.join(BD, "**", "*.bundle"), recursive=True)]
    pool_files = [p for p in bundles if os.path.relpath(p, BD).startswith("poolprefabs_")]
    with multiprocessing.Pool(WORKERS) as pool:
        cab_index = dict(row for rows in pool.imap_unordered(cab_names, bundles, chunksize=16) for row in rows)
        print("bundles %d, cabs %d, pool prefabs %d" % (len(bundles), len(cab_index), len(pool_files)), flush=True)
        kinds = dict(r for r in pool.imap_unordered(scan_pool_prefab, pool_files, chunksize=8) if r)
        print("pack kinds:", dict(collections.Counter(k["kind"] for k in kinds.values())), flush=True)
        jobs = sorted(spc.scene_bundles(ANY_SCENE).items())
        rows = [r for rs in pool.imap_unordered(scan_scene_bundle, jobs, chunksize=2) for r in rs]
    print("scene rows:", dict(collections.Counter(r[0] for r in rows)), flush=True)

    # Cooked scenes win over their source layer scenes when the same object is in both.
    rows.sort(key=lambda r: (0 if "_Cooked_" in r[1] else 1, r[1]))
    seen = set()
    pickups, containers, teleporters, interactables, npcs = [], [], [], [], []
    claimed_roots = set()
    for kind, scene, d in rows:
        if kind == "pack":
            k = kinds.get(d["key"])
            if not k or k["kind"] not in ("pickup", "container", "interactable"):
                continue
            ident = (k["kind"], d["save"] or (d["key"], d["x"], d["y"]))
            if ident in seen:
                continue
            seen.add(ident)
            row = {"name": d["key"], "scene": scene, "x": d["x"], "y": d["y"], "save": d["save"], "packed": 1,
                   "conditions": d["conditions"]}
            if k["kind"] == "interactable":
                interactables.append(dict(row, category=k["category"]))
            else:
                (pickups if k["kind"] == "pickup" else containers).append(dict(row, items=k["items"]))
            continue
        ident = (kind, d.get("save") or (d["name"], d["x"], d["y"]))
        if ident in seen:
            continue
        seen.add(ident)
        row = dict(d, scene=scene, packed=0, conditions=[])
        if kind == "pickup":
            pickups.append(row)
            claimed_roots.add((scene, d["name"], d["x"], d["y"]))
        elif kind == "container":
            containers.append(row)
            claimed_roots.add((scene, d["name"], d["x"], d["y"]))
        elif kind == "teleporter":
            teleporters.append(row)
        elif kind == "npc":
            npcs.append(row)
        elif kind == "interaction":
            interactables.append(row)
    interactables = [r for r in interactables if (r["scene"], r["name"], r["x"], r["y"]) not in claimed_roots]

    refs = {i[0] for r in pickups + containers for i in r["items"]}
    item_ids = resolve_names(refs, cab_index, "_readableId")
    category_names = resolve_names({r["category"] for r in interactables if r.get("category")}, cab_index, "m_Name")
    paths = prefab_paths()
    for r in pickups + containers:
        r["items"] = [(item_ids.get(ref, ""), amount, garbage) for ref, amount, garbage in r["items"]]
    for r in interactables:
        r["category"] = category_names.get(r.get("category"), "") if r.get("category") else ""
        r.pop("root", None)
    for r in npcs:
        r["prefab"] = os.path.basename(paths.get(r["prefab"], ""))[:-len(".prefab")] or r["prefab"]

    data = {"pickups": pickups, "containers": containers, "teleporters": teleporters, "interactables": interactables, "npcs": npcs}
    for k, v in data.items():
        print("%-13s %d" % (k, len(v)))
    unresolved = sum(1 for r in pickups + containers for i in r["items"] if not i[0])
    print("unresolved item refs:", unresolved)
    if JSON_OUT:
        json.dump(data, open(JSON_OUT, "w"), ensure_ascii=True, indent=0)
        return
    write_index(data)


def write_index(data):
    """A gzip text file, parsed once by WorldIndexAccess at startup. One "#Kind" line per kind in WorldObjectKind order,
    then one tab-separated row per object: name, scene, x, y, guid, detail, target x, target y, flags (1 packed, 2 NPC),
    condition, items (id,amount,garbage;...)."""
    def row(r, detail="", tx=0.0, ty=0.0, flags=0):
        items = ";".join("%s,%d,%d" % i for i in r.get("items", []))
        flags |= 1 if r.get("packed") else 0
        fields = [r["name"], r["scene"], r["x"], r["y"], r.get("save", ""), detail, tx, ty, flags, "|".join(r.get("conditions", [])), items]
        return "\t".join(str(f) for f in fields)

    def ordered(rows):
        return sorted(rows, key=lambda r: (r["scene"], int(r["x"] // CHUNK), int(r["y"] // CHUNK), r["name"], r["x"], r["y"]))

    tables = {
        "Pickup": [row(r) for r in ordered(data["pickups"])],
        "Container": [row(r) for r in ordered(data["containers"])],
        "Teleporter": [row(r, tx=r["tx"], ty=r["ty"]) for r in ordered(data["teleporters"])],
        "Interactable": [row(r, detail=r["category"]) for r in ordered(data["interactables"])],
        "NpcSpawn": [row(r, detail=r["prefab"], flags=2 if r["is_npc"] else 0) for r in ordered(data["npcs"])],
    }
    text = "".join("#%s\n%s\n" % (name, "\n".join(rows)) for name, rows in tables.items())
    os.makedirs(os.path.dirname(OUT), exist_ok=True)
    with open(OUT, "wb") as f, gzip.GzipFile(fileobj=f, mode="wb", compresslevel=9, mtime=0, filename="") as gz:
        gz.write(text.encode("utf-8"))
    print("-> %s (%d bytes)" % (os.path.normpath(OUT), os.path.getsize(OUT)))


if __name__ == "__main__":
    main()
