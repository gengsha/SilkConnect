"""Find component-backed fixed pickups in the selected Silksong installation."""

import argparse
from concurrent.futures import ProcessPoolExecutor
import json
import os
from pathlib import Path
import struct

from silksong_assets import DEFAULT_GAME_PATH, SCENE_BUNDLE_DIRECTORY, open_scene_bundle


ITEMS = {"Simple Key", "Tool Metal", "Pale_Oil", "Crest Socket Unlocker"}


def source_tables(game_path):
    data_dir = game_path / 'Hollow Knight Silksong_Data'
    root = (data_dir / SCENE_BUNDLE_DIRECTORY).parent
    with open_scene_bundle('Crawl_02', game_path) as (env, version):
        for path in root.glob('*_monoscripts.bundle'):
            env.load_file(str(path))
        env.load_file(str(root / 'dataassets_assets_assets/dataassets/collectables/collectableitems.bundle'))
        scripts = {}
        items = {}
        for owner in env.objects:
            if owner.type.name not in ('MonoScript', 'MonoBehaviour'):
                continue
            name = owner.peek_name()
            if owner.type.name == 'MonoScript' and name in ('CollectableItemPickup', 'PersistentBoolItem'):
                scripts[name] = (owner.assets_file.name, str(owner.path_id))
            elif owner.type.name == 'MonoBehaviour' and name in ITEMS:
                items[(owner.assets_file.name, str(owner.path_id))] = name
        if len(scripts) != 2 or set(items.values()) != ITEMS:
            raise ValueError('Could not resolve the target pickup scripts and item identities.')
        return version, scripts, items


def transform_path(game_object):
    transform = next(component.component.read() for component in game_object.m_Component
                     if component.component.deref().type.name in ('Transform', 'RectTransform'))
    components = []
    while True:
        name = transform.m_GameObject.read().m_Name
        if not transform.m_Father.path_id:
            # The runtime checks the full path. Root-name ordering must be confirmed when ambiguous.
            components.append(f'{name}[0]')
            break
        parent = transform.m_Father.read()
        index = 0
        for sibling in parent.m_Children:
            if sibling.path_id == transform.object_reader.path_id:
                break
            if sibling.read().m_GameObject.read().m_Name == name:
                index += 1
        components.append(f'{name}[{index}]')
        transform = parent
    return '/'.join(reversed(components))


def identity(pointer, owner):
    if not pointer or not pointer['m_PathID']:
        return None
    file_id = pointer['m_FileID']
    files = owner.assets_file.externals
    file_name = files[file_id - 1].path.rsplit('/', 1)[-1] if file_id else owner.assets_file.name
    return file_name, str(pointer['m_PathID'])


def scan(job):
    scene, game_path, scripts, items = job
    pickups = []
    with open_scene_bundle(scene, game_path) as (env, _):
        scene = next((Path(name).stem for bundle in env.files.values() for name in bundle.container
                      if name.lower().endswith('.unity')), scene)
        for owner in env.objects:
            if owner.type.name != 'MonoBehaviour':
                continue
            raw = owner.get_raw_data()
            # Scene MonoBehaviours begin with GameObject PPtr, enabled word and MonoScript PPtr.
            if owner.assets_file.header.version < 14 or len(raw) < 28:
                raise ValueError(f'Unsupported MonoBehaviour header in {scene}: {owner.path_id}')
            if str(struct.unpack_from(owner.assets_file.header.endian + 'q', raw, 20)[0]) != scripts['CollectableItemPickup'][1]:
                continue
            data = owner.read_typetree()
            item = items.get(identity(data.get('item'), owner))
            if identity(data['m_Script'], owner) != scripts['CollectableItemPickup'] or not item:
                continue
            native = owner.read()
            game_object = native.m_GameObject.read()
            marker, marker_path_id = None, None
            pointer = data.get('persistent')
            if pointer and pointer['m_FileID'] == 0 and pointer['m_PathID']:
                marker_owner = owner.assets_file.objects[pointer['m_PathID']]
                marker_data = marker_owner.read_typetree()
                if identity(marker_data['m_Script'], marker_owner) == scripts['PersistentBoolItem']:
                    marker_path_id = str(marker_owner.path_id)
                    marker = marker_data['itemData'].copy()
                    marker['ID'] = marker['ID'] or marker_owner.read().m_GameObject.read().m_Name
                    marker['SceneName'] = marker['SceneName'] or scene
                    marker['dontSave'] = bool(marker_data['dontSave'])
                    marker['saveCondition'] = marker_data['saveCondition']
            pickups.append({'scene': scene, 'item': item, 'path': transform_path(game_object),
                            'pathId': str(owner.path_id), 'markerPathId': marker_path_id, 'marker': marker,
                            'playerDataBool': data.get('playerDataBool'), 'fling': bool(data.get('fling')),
                            'onPickup': [c['m_MethodName'] for c in data['OnPickup']['m_PersistentCalls']['m_Calls']],
                            'onPickedUp': [c['m_MethodName'] for c in data['OnPickedUp']['m_PersistentCalls']['m_Calls']]})
    return pickups


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--game-path', type=Path, default=Path(os.environ.get('SILKSONG_PATH') or DEFAULT_GAME_PATH))
    parser.add_argument('--output', type=Path)
    parser.add_argument('scenes', nargs='*', help='Scene names to scan. Omit for all scene bundles.')
    args = parser.parse_args()
    version, scripts, items = source_tables(args.game_path)
    scenes = args.scenes or [path.stem for path in sorted((args.game_path / 'Hollow Knight Silksong_Data' /
                                                           SCENE_BUNDLE_DIRECTORY).glob('*.bundle'))]
    # Preserve the exact scene name from the bundle container for persistent keys.
    with ProcessPoolExecutor(max_workers=min(4, len(scenes))) as pool:
        pickups = [row for rows in pool.map(scan, ((scene, args.game_path, scripts, items) for scene in scenes),
                                             chunksize=4) for row in rows]
    result = json.dumps({'unityVersion': version, 'scenesScanned': len(scenes), 'pickups': pickups}, indent=2) + '\n'
    if args.output:
        args.output.write_text(result, encoding='utf-8')
    else:
        print(result, end='')


if __name__ == '__main__':
    main()
