"""Inspect and search Silksong scene bundles using the Unity version of its installation."""

import argparse
import base64
from collections import Counter
from concurrent.futures import ProcessPoolExecutor
from contextlib import contextmanager
import json
import os
from pathlib import Path
import re
import sqlite3
import warnings


DEFAULT_GAME_PATH = Path(r"E:\SteamLibrary\steamapps\common\Hollow Knight Silksong")
SCENE_BUNDLE_DIRECTORY = Path(
    "StreamingAssets/aa/StandaloneWindows64/scenes_scenes_scenes"
)


def resolve_install(game_path: str | Path | None = None) -> Path:
    return Path(game_path or os.environ.get("SILKSONG_PATH") or DEFAULT_GAME_PATH)


def read_unity_version(install: Path) -> str:
    import UnityPy

    version_asset = install / "Hollow Knight Silksong_Data" / "globalgamemanagers"
    if not version_asset.is_file():
        raise FileNotFoundError(f"Missing game file: {version_asset}")
    previous = UnityPy.config.FALLBACK_UNITY_VERSION
    try:
        UnityPy.config.FALLBACK_UNITY_VERSION = None
        settings = UnityPy.load(str(version_asset))
        first = next(iter(settings.files.values()), None)
        version = getattr(first, "unity_version", None)
        if not version:
            raise ValueError(f"Could not read the Unity version from {version_asset}")
        return version
    finally:
        UnityPy.config.FALLBACK_UNITY_VERSION = previous


@contextmanager
def open_scene_bundle(scene: str, game_path: str | Path | None = None, load_monoscripts: bool = False):
    """Yield a UnityPy environment and its installation's Unity version."""
    scene_name = scene.lower().removesuffix(".bundle")
    if not re.fullmatch(r"[a-z0-9_]+", scene_name):
        raise ValueError(f"Expected a scene name such as Dock_12, got {scene!r}")
    install = resolve_install(game_path)
    game_data = install / "Hollow Knight Silksong_Data"
    version_asset = game_data / "globalgamemanagers"
    bundle_path = game_data / SCENE_BUNDLE_DIRECTORY / f"{scene_name}.bundle"
    for path in (version_asset, bundle_path):
        if not path.is_file():
            raise FileNotFoundError(f"Missing game file: {path}")

    import UnityPy
    from UnityPy.exceptions import UnityVersionFallbackWarning

    previous_fallback = UnityPy.config.FALLBACK_UNITY_VERSION
    try:
        unity_version = read_unity_version(install)
        UnityPy.config.FALLBACK_UNITY_VERSION = unity_version
        with warnings.catch_warnings():
            warnings.simplefilter("ignore", UnityVersionFallbackWarning)
            env = UnityPy.load(str(bundle_path))
            if load_monoscripts:
                aa_root = (game_data / SCENE_BUNDLE_DIRECTORY).parent
                for ms_bundle in aa_root.glob("*_monoscripts.bundle"):
                    env.load_file(str(ms_bundle))
            yield env, unity_version
    finally:
        UnityPy.config.FALLBACK_UNITY_VERSION = previous_fallback


def typetree_json_value(value):
    if isinstance(value, (bytes, bytearray)):
        return {"base64": base64.b64encode(value).decode("ascii")}
    raise TypeError(f"Cannot serialize a {type(value).__name__} value from a Unity type tree")


def _monoscript_map(env) -> dict[tuple[str, int], str]:
    table = {}
    for obj in env.objects:
        if obj.type.name == "MonoScript":
            name = obj.peek_name()
            if name:
                table[(obj.assets_file.name, obj.path_id)] = name
    return table


def _resolve_pointer_key(pointer: dict | None, owner) -> tuple[str, int] | None:
    if not pointer or not pointer.get("m_PathID"):
        return None
    file_id = pointer.get("m_FileID", 0)
    if file_id:
        externals = owner.assets_file.externals
        if 0 < file_id <= len(externals):
            fname = externals[file_id - 1].path.rsplit("/", 1)[-1]
        else:
            return None
    else:
        fname = owner.assets_file.name
    return fname, int(pointer["m_PathID"])


def _gameobject_name(owner, data: dict) -> str:
    go_ptr = data.get("m_GameObject")
    if go_ptr and not go_ptr.get("m_FileID") and go_ptr.get("m_PathID"):
        target = owner.assets_file.objects.get(go_ptr["m_PathID"])
        if target is not None:
            return target.peek_name() or ""
    return ""


def _walk_strings(node, path: str = ""):
    if isinstance(node, str):
        if node:
            yield path, node
    elif isinstance(node, dict):
        for k, v in node.items():
            sub = f"{path}.{k}" if path else k
            yield from _walk_strings(v, sub)
    elif isinstance(node, list):
        for idx, item in enumerate(node):
            yield from _walk_strings(item, f"{path}[{idx}]")


def _extract_fsm_summary(owner, data: dict) -> dict | None:
    fsm = data.get("fsm")
    if not isinstance(fsm, dict):
        return None
    states = []
    for st in fsm.get("states", []):
        transitions = [f"{tr.get('fsmEvent', {}).get('name', '')}->{tr.get('toState', '')}"
                       for tr in st.get("transitions", [])]
        action_names = st.get("actionData", {}).get("actionNames", [])
        states.append({
            "name": st.get("name", ""),
            "transitions": transitions,
            "actions": [a.rsplit(".", 1)[-1] for a in action_names],
        })
    variables = fsm.get("variables", {})
    var_names = {
        kind: [v.get("name", "") for v in variables.get(field, []) if v.get("name")]
        for kind, field in (
            ("bools", "boolVariables"),
            ("ints", "intVariables"),
            ("floats", "floatVariables"),
            ("strings", "stringVariables"),
            ("gameObjects", "gameObjectVariables"),
        )
    }
    return {
        "pathId": str(owner.path_id),
        "gameObject": _gameobject_name(owner, data),
        "fsmName": fsm.get("name", ""),
        "startState": fsm.get("startState", ""),
        "states": states,
        "variables": {k: v for k, v in var_names.items() if v},
    }


def search_scene(scene: str, game_path: Path | None, find_name: str | None,
                 find_script: str | None, find_fsm: str | None, find_flag: str | None,
                 limit: int = 100) -> dict:
    need_scripts = bool(find_script or find_fsm)
    with open_scene_bundle(scene, game_path, load_monoscripts=need_scripts) as (env, version):
        canonical_scene = next(
            (Path(key).stem for b in env.files.values() for key in getattr(b, "container", {})
             if key.lower().endswith(".unity")),
            scene,
        )
        scripts = _monoscript_map(env) if need_scripts else {}
        re_name = re.compile(find_name, re.IGNORECASE) if find_name else None
        re_script = re.compile(find_script, re.IGNORECASE) if find_script else None
        re_fsm = re.compile(find_fsm, re.IGNORECASE) if find_fsm else None
        re_flag = re.compile(find_flag, re.IGNORECASE) if find_flag else None

        matches = []
        for obj in env.objects:
            if len(matches) >= limit:
                break
            if re_name is not None:
                name = obj.peek_name() or ""
                if re_name.search(name):
                    matches.append({"kind": "name", "pathId": str(obj.path_id), "type": obj.type.name, "name": name})
                continue

            if obj.type.name != "MonoBehaviour":
                continue

            if re_script is not None or re_fsm is not None or re_flag is not None:
                try:
                    data = obj.read_typetree()
                except Exception:
                    continue
                script_name = scripts.get(_resolve_pointer_key(data.get("m_Script"), obj), "") if need_scripts else ""

                if re_script is not None:
                    if script_name and re_script.search(script_name):
                        matches.append({
                            "kind": "script",
                            "pathId": str(obj.path_id),
                            "script": script_name,
                            "gameObject": _gameobject_name(obj, data),
                            "enabled": bool(data.get("m_Enabled", 1)),
                        })
                elif re_fsm is not None:
                    if script_name != "PlayMakerFSM" and "fsm" not in data:
                        continue
                    summary = _extract_fsm_summary(obj, data)
                    if summary is None:
                        continue
                    blob = json.dumps(summary, ensure_ascii=False)
                    if re_fsm.search(blob):
                        matches.append({"kind": "fsm", **summary})
                elif re_flag is not None:
                    hit_fields = []
                    for field_path, val in _walk_strings(data):
                        if re_flag.search(val):
                            hit_fields.append({"field": field_path, "value": val})
                            if len(hit_fields) >= 8:
                                break
                    if hit_fields:
                        matches.append({
                            "kind": "flag",
                            "pathId": str(obj.path_id),
                            "gameObject": _gameobject_name(obj, data),
                            "hits": hit_fields,
                        })

        return {
            "scene": canonical_scene,
            "unityVersion": version,
            "count": len(matches),
            "truncated": len(matches) >= limit,
            "matches": matches,
        }


def _index_scene_worker(job):
    stem, game_path_str, scripts_lookup = job
    game_path = Path(game_path_str)
    rows_scripts = []
    rows_fsms = []
    rows_transitions = []
    rows_flags = []
    canonical = stem
    try:
        with open_scene_bundle(stem, game_path, load_monoscripts=False) as (env, _):
            canonical = next(
                (Path(key).stem for b in env.files.values() for key in getattr(b, "container", {})
                 if key.lower().endswith(".unity")),
                stem,
            )
            for obj in env.objects:
                if obj.type.name != "MonoBehaviour":
                    continue
                try:
                    data = obj.read_typetree()
                except Exception:
                    continue
                key = _resolve_pointer_key(data.get("m_Script"), obj)
                script_name = scripts_lookup.get(key, "") if key else ""
                go_name = _gameobject_name(obj, data)
                pid = str(obj.path_id)
                if script_name:
                    rows_scripts.append((canonical, pid, go_name, script_name))
                if script_name == "PlayMakerFSM" or "fsm" in data:
                    fsm = data.get("fsm")
                    if isinstance(fsm, dict):
                        fsm_name = fsm.get("name", "")
                        state_names = ",".join(st.get("name", "") for st in fsm.get("states", []))
                        rows_fsms.append((canonical, pid, go_name, fsm_name, state_names))
                        for sp in fsm.get("states", []):
                            for s_val in sp.get("actionData", {}).get("stringParams", []):
                                if isinstance(s_val, str) and 2 <= len(s_val) <= 120 and re.fullmatch(r"[A-Za-z0-9_ .-]+", s_val):
                                    if any(tok in s_val for tok in ("has", "defeated", "Saved", "completed", "Unlocked", "bell", "Bench", "Key", "Quest", "battle", "Map", "Ballow", "Gourmand", "Slab")):
                                        rows_flags.append((canonical, pid, go_name, f"fsm:{fsm_name}", s_val))
                if script_name == "TransitionPoint":
                    rows_transitions.append((canonical, pid, go_name, data.get("targetScene", ""), data.get("entryPoint", ""), int(bool(data.get("isADoor")))))
                elif script_name == "PersistentBoolItem":
                    item = data.get("itemData", {}) or {}
                    flag_id = item.get("ID") or go_name
                    flag_scene = item.get("SceneName") or canonical
                    rows_flags.append((canonical, pid, go_name, "PersistentBoolItem", f"{flag_scene}:{flag_id}"))
                elif script_name == "BattleScene":
                    for k in ("setPDBoolOnEnd", "setExtraPDBoolOnEnd"):
                        if data.get(k):
                            rows_flags.append((canonical, pid, go_name, f"BattleScene.{k}", str(data[k])))
    except Exception:
        pass
    return canonical, rows_scripts, rows_fsms, rows_transitions, rows_flags


def build_index(db_path: Path, game_path: Path | None, limit_scenes: int | None = None) -> dict:
    install = resolve_install(game_path)
    game_data = install / "Hollow Knight Silksong_Data"
    bundles_dir = game_data / SCENE_BUNDLE_DIRECTORY
    stems = sorted(p.stem for p in bundles_dir.glob("*.bundle"))
    if limit_scenes:
        stems = stems[:limit_scenes]

    # Load monoscripts once to share lookup table with worker processes.
    with open_scene_bundle(stems[0], install, load_monoscripts=True) as (env, version):
        scripts_lookup = _monoscript_map(env)

    db_path.parent.mkdir(parents=True, exist_ok=True)
    tmp_db = db_path.with_suffix(db_path.suffix + ".tmp")
    if tmp_db.exists():
        tmp_db.unlink()

    conn = sqlite3.connect(str(tmp_db))
    try:
        cur = conn.cursor()
        cur.executescript("""
            CREATE TABLE meta (key TEXT PRIMARY KEY, value TEXT);
            CREATE TABLE scripts (scene TEXT, path_id TEXT, game_object TEXT, script TEXT);
            CREATE TABLE fsms (scene TEXT, path_id TEXT, game_object TEXT, fsm_name TEXT, states TEXT);
            CREATE TABLE transitions (scene TEXT, path_id TEXT, gate TEXT, target_scene TEXT, entry_point TEXT, is_door INTEGER);
            CREATE TABLE flags (scene TEXT, path_id TEXT, game_object TEXT, source TEXT, value TEXT);
        """)
        cur.execute("INSERT INTO meta VALUES (?, ?)", ("unityVersion", version))
        cur.execute("INSERT INTO meta VALUES (?, ?)", ("sceneCount", str(len(stems))))

        jobs = ((stem, str(install), scripts_lookup) for stem in stems)
        total_scripts = total_fsms = total_transitions = total_flags = 0
        with ProcessPoolExecutor(max_workers=min(4, max(1, len(stems)))) as pool:
            for _, r_scripts, r_fsms, r_trans, r_flags in pool.map(_index_scene_worker, jobs, chunksize=8):
                if r_scripts:
                    cur.executemany("INSERT INTO scripts VALUES (?, ?, ?, ?)", r_scripts)
                    total_scripts += len(r_scripts)
                if r_fsms:
                    cur.executemany("INSERT INTO fsms VALUES (?, ?, ?, ?, ?)", r_fsms)
                    total_fsms += len(r_fsms)
                if r_trans:
                    cur.executemany("INSERT INTO transitions VALUES (?, ?, ?, ?, ?, ?)", r_trans)
                    total_transitions += len(r_trans)
                if r_flags:
                    cur.executemany("INSERT INTO flags VALUES (?, ?, ?, ?, ?)", r_flags)
                    total_flags += len(r_flags)

        cur.executescript("""
            CREATE INDEX idx_scripts_name ON scripts(script);
            CREATE INDEX idx_scripts_scene ON scripts(scene);
            CREATE INDEX idx_fsms_name ON fsms(fsm_name);
            CREATE INDEX idx_fsms_scene ON fsms(scene);
            CREATE INDEX idx_trans_scene ON transitions(scene);
            CREATE INDEX idx_flags_val ON flags(value);
        """)
        conn.commit()
    finally:
        conn.close()

    tmp_db.replace(db_path)
    return {
        "index": str(db_path),
        "unityVersion": version,
        "scenesIndexed": len(stems),
        "scripts": total_scripts,
        "fsms": total_fsms,
        "transitions": total_transitions,
        "flags": total_flags,
    }


def query_index(db_path: Path, scene: str | None, find_name: str | None,
                find_script: str | None, find_fsm: str | None, find_flag: str | None,
                limit: int = 100) -> dict:
    if not db_path.is_file():
        raise FileNotFoundError(f"Scene index not found: {db_path}")
    conn = sqlite3.connect(str(db_path))
    try:
        cur = conn.cursor()
        meta = dict(cur.execute("SELECT key, value FROM meta").fetchall())
        rows = []
        where_scene = " AND lower(scene) = lower(?)" if scene else ""
        scene_params = [scene] if scene else []

        if find_script:
            sql = f"SELECT scene, path_id, game_object, script FROM scripts WHERE script LIKE ?{where_scene} LIMIT ?"
            for r in cur.execute(sql, [f"%{find_script}%", *scene_params, limit]):
                rows.append({"kind": "script", "scene": r[0], "pathId": r[1], "gameObject": r[2], "script": r[3]})
        elif find_fsm:
            sql = f"SELECT scene, path_id, game_object, fsm_name, states FROM fsms WHERE (fsm_name LIKE ? OR game_object LIKE ? OR states LIKE ?){where_scene} LIMIT ?"
            like = f"%{find_fsm}%"
            for r in cur.execute(sql, [like, like, like, *scene_params, limit]):
                rows.append({"kind": "fsm", "scene": r[0], "pathId": r[1], "gameObject": r[2], "fsmName": r[3], "states": r[4].split(",") if r[4] else []})
        elif find_flag:
            sql = f"SELECT scene, path_id, game_object, source, value FROM flags WHERE value LIKE ?{where_scene} LIMIT ?"
            for r in cur.execute(sql, [f"%{find_flag}%", *scene_params, limit]):
                rows.append({"kind": "flag", "scene": r[0], "pathId": r[1], "gameObject": r[2], "source": r[3], "value": r[4]})
        elif find_name:
            sql = f"SELECT scene, path_id, game_object, script FROM scripts WHERE game_object LIKE ?{where_scene} LIMIT ?"
            for r in cur.execute(sql, [f"%{find_name}%", *scene_params, limit]):
                rows.append({"kind": "name", "scene": r[0], "pathId": r[1], "gameObject": r[2], "script": r[3]})
        elif scene:
            for r in cur.execute("SELECT scene, path_id, gate, target_scene, entry_point, is_door FROM transitions WHERE lower(scene) = lower(?) LIMIT ?", [scene, limit]):
                rows.append({"kind": "transition", "scene": r[0], "pathId": r[1], "gate": r[2], "targetScene": r[3], "entryPoint": r[4], "isDoor": bool(r[5])})
        else:
            raise ValueError("Specify one of --find-script, --find-fsm, --find-flag, --find-name, or scene with --query-index.")

        return {"index": str(db_path), "meta": meta, "count": len(rows), "truncated": len(rows) >= limit, "results": rows}
    finally:
        conn.close()


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("scene", nargs="?", help="Scene name, for example Dock_12")
    parser.add_argument("--game-path", type=Path, help="Override the Steam game directory")
    parser.add_argument("--object-id", action="append", type=int, default=[])
    parser.add_argument("--typetree", action="store_true", help="Read the selected objects as JSON")
    parser.add_argument("--find-name", help="Regex search over object/GameObject names")
    parser.add_argument("--find-script", help="Regex/substring search over MonoBehaviour script names")
    parser.add_argument("--find-fsm", help="Regex/substring search over PlayMakerFSM names, states, or variables")
    parser.add_argument("--find-flag", help="Regex/substring search over PlayerData/persistent flags")
    parser.add_argument("--limit", type=int, default=100, help="Maximum matches to return")
    parser.add_argument("--build-index", type=Path, help="Build a SQLite asset index across scene bundles")
    parser.add_argument("--limit-scenes", type=int, help="Optional scene count cap when building an index")
    parser.add_argument("--query-index", type=Path, help="Query a prebuilt SQLite asset index")
    args = parser.parse_args()

    try:
        if args.build_index:
            info = build_index(args.build_index, args.game_path, args.limit_scenes)
            print(json.dumps(info, ensure_ascii=False))
            return
        if args.query_index:
            info = query_index(args.query_index, args.scene, args.find_name, args.find_script,
                               args.find_fsm, args.find_flag, args.limit)
            print(json.dumps(info, ensure_ascii=False))
            return

        if not args.scene:
            parser.error("scene is required unless --build-index or --query-index is specified")
        if args.typetree and not args.object_id:
            parser.error("--typetree requires at least one --object-id")

        if any((args.find_name, args.find_script, args.find_fsm, args.find_flag)):
            result = search_scene(args.scene, args.game_path, args.find_name, args.find_script,
                                  args.find_fsm, args.find_flag, args.limit)
            print(json.dumps(result, ensure_ascii=False))
            return

        with open_scene_bundle(args.scene, args.game_path) as (bundle, unity_version):
            objects = bundle.objects
            requested = set(args.object_id)
            selected = [obj for obj in objects if obj.path_id in requested]
            if missing := requested - {obj.path_id for obj in selected}:
                missing_ids = ", ".join(map(str, sorted(missing)))
                parser.error(f"Object IDs not found in {args.scene}: {missing_ids}")
            if args.typetree:
                rows = []
                for obj in selected:
                    try:
                        data = obj.read_typetree()
                    except (FileNotFoundError, ValueError) as error:
                        parser.error(f"Cannot read object {obj.path_id} in {args.scene}: {error}")
                    rows.append({"pathId": str(obj.path_id), "type": obj.type.name, "data": data})
                print(json.dumps({"scene": args.scene, "unityVersion": unity_version, "objects": rows},
                                 default=typetree_json_value))
            else:
                print(f"{args.scene}: Unity {unity_version}, {len(objects)} objects")
                if requested:
                    for obj in selected:
                        print(f"{obj.path_id}\t{obj.type.name}\t{obj.peek_name() or ''}")
                else:
                    for type_name, count in Counter(obj.type.name for obj in objects).most_common():
                        print(f"{type_name}\t{count}")
    except ModuleNotFoundError as error:
        if error.name != "UnityPy":
            raise
        parser.error("UnityPy is required. Install it with: python -m pip install UnityPy==1.25.4")
    except (FileNotFoundError, ValueError) as error:
        parser.error(str(error))


if __name__ == "__main__":
    main()
