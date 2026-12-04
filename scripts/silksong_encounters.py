"""Inventory authored BattleScene controllers and the local wave, gate and reward hooks."""
import argparse
from collections import Counter
from concurrent.futures import ProcessPoolExecutor
import json
import os
from pathlib import Path
import struct

from silksong_assets import DEFAULT_GAME_PATH, SCENE_BUNDLE_DIRECTORY, open_scene_bundle
from silksong_pickups import identity, transform_path


def script_identities(game_path):
    bundles = game_path / 'Hollow Knight Silksong_Data' / SCENE_BUNDLE_DIRECTORY
    with open_scene_bundle('Song_04', game_path) as (env, version):
        for path in bundles.parent.glob('*_monoscripts.bundle'):
            env.load_file(str(path))
        scripts = {(obj.assets_file.name, str(obj.path_id)) for obj in env.objects
                   if obj.type.name == 'MonoScript' and obj.peek_name() == 'BattleScene'}
        if not scripts:
            raise ValueError('BattleScene script not found')
        return bundles, version, scripts


def describe_pointer(pointer, owner):
    target = identity(pointer, owner)
    if target is None:
        return None
    file_name, path_id = target
    local = owner.assets_file.objects.get(int(path_id)) if not pointer['m_FileID'] else None
    return {'file': file_name, 'id': path_id, 'name': local.peek_name() if local is not None else None}


def scan(job):
    stem, game_path, scripts = job
    script_ids = {int(path_id) for _, path_id in scripts}
    encounters = []
    with open_scene_bundle(stem, game_path) as (env, _):
        scene = next((Path(key).stem for bundle in env.files.values() for key in bundle.container
                      if key.lower().endswith('.unity')), stem)
        for owner in env.objects:
            if owner.type.name != 'MonoBehaviour':
                continue
            raw = owner.get_raw_data()
            if owner.assets_file.header.version < 14 or len(raw) < 28:
                raise ValueError(f'Unsupported MonoBehaviour header in {scene}: {owner.path_id}')
            if struct.unpack_from(owner.assets_file.header.endian + 'q', raw, 20)[0] not in script_ids:
                continue
            data = owner.read_typetree()
            if identity(data['m_Script'], owner) not in scripts:
                continue
            waves = []
            for pointer in data['waves']:
                wave = describe_pointer(pointer, owner)
                if wave is not None and not pointer['m_FileID']:
                    native = owner.assets_file.objects[int(wave['id'])]
                    wave_data = native.read_typetree()
                    wave['path'] = transform_path(native.read().m_GameObject.read())
                    wave['remaining'] = wave_data['remainingEnemyToEnd']
                    wave['event'] = wave_data['startWaveEventRegister']
                waves.append(wave)
            pointers = {key: endpoint for key in ('gates', 'activeBeforeBattle', 'activeAfterBattle',
                        'inactiveAfterBattle', 'activeDuringBattle', 'endScene', 'camLocks')
                        if (endpoint := describe_pointer(data.get(key), owner)) is not None}
            markers = {key: data[key] for key in ('setPDBoolOnEnd', 'setExtraPDBoolOnEnd',
                       'battleStartEventRegister', 'battleEndEventRegister', 'finalEnemyKillEventRegister',
                       'openGatesOnEnd', 'toggleWavesAwake') if data.get(key)}
            encounters.append({'scene': scene, 'controllerId': str(owner.path_id),
                               'path': transform_path(owner.read().m_GameObject.read()), 'enabled': bool(data['m_Enabled']),
                               'waves': waves, 'pointers': pointers, 'markers': markers})
    return encounters


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--game-path', type=Path, default=Path(os.environ.get('SILKSONG_PATH') or DEFAULT_GAME_PATH))
    parser.add_argument('--scene', action='append', help='Repeat to select scenes. Defaults to every scene bundle.')
    parser.add_argument('--output', type=Path, required=True)
    args = parser.parse_args()
    bundles, version, scripts = script_identities(args.game_path)
    stems = sorted({scene.lower() for scene in args.scene}) if args.scene else sorted(p.stem for p in bundles.glob('*.bundle'))
    jobs = ((stem, args.game_path, scripts) for stem in stems)
    with ProcessPoolExecutor(max_workers=4) as pool:
        encounters = [entry for entries in pool.map(scan, jobs, chunksize=8) for entry in entries]
    counts = Counter(len(entry['waves']) for entry in encounters)
    args.output.write_text(json.dumps({'unityVersion': version, 'sceneBundles': len(stems), 'encounters': encounters},
                                      ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
    print(f'{len(stems)} bundles, {len(encounters)} controllers by wave count: {dict(sorted(counts.items()))}')


if __name__ == '__main__':
    main()
