"""Build the device Kits for "device storage + FIRE" playback, one per demo (Unity and Unreal).

Each demo lists its one-shot clips in <demo repo>/haptics-fire.json:
  {"kit": "fps-kit", "clip_dirs": ["Assets/FPS/Haptics/Clips"], "clips": ["gunshot_1", ...]}
`clips` are AudioClip names (WAV file names without the extension) that never loop and whose gain / pan
the game does not move while they play. An Unreal demo (a repo with a .uproject) lists the WAV names of its
Kit's stream-clips and names the clip asset prefix: {"kit": ..., "clip_dirs": ["Content/Hapbeat/Kit/<kit>/
stream-clips"], "clip_asset_prefix": "HC_", "clips": [...]}; its table is keyed by the UHapbeatClip asset
name (<prefix><clip>). The tool writes
  hapbeat-demos/device-kits/<kit>/<kit>-manifest.json + install-clips/*.wav   (git-ignored; Kit schema 2.0.0,
      contracts specs/kit-format.md: `events` = <kit>.<basename>, `install_clips` metadata, 16 kHz PCM16,
      channel count kept)
  <demo repo>/Assets/Resources/HapbeatFireTable.json (+ .meta)   (Unity SDK HapbeatFireTable:
      {"version": 1, "kit": ..., "clips": {"<AudioClip.name>": "<kit>.<basename>"}})
  <Unreal demo repo>/Content/Hapbeat/FireTable/HapbeatFireTable.json   (Unreal SDK UHapbeatDelivery, same
      format, keyed by the clip asset name; the SDK stages it with the build)
Each event carries `parameters` {"clip_gain", "loop": false}. clip_gain is taken from the demo's own Kit
manifests (every *manifest*.json under Assets / Content; `clip_gain`, or the older `intensity`) when their
events using a WAV of the same name all agree on the value; otherwise it is 1.0. The run prints where each
value came from. The device does not read clip_gain (the sender multiplies it); Studio shows it and uses it
when an event is played from Studio.
Files are written only when their content changes, so a second run with the same inputs changes nothing.
Nothing is played back and nothing is sent to a device (install-device-kits.py does that).

With --studio-dir <Studio work folder>, the built Kits are also copied to <work folder>/kits/<kit>/ in the
shape of a Studio-made Kit: <kit>-manifest.json, install-clips/, and source/ (the demo's original WAV, named
like the install clip, which Studio keeps as the authoring source). Studio lists every folder under kits/ that
has a <folder>-manifest.json and writes kits-meta.json itself on its next scan, so kits-meta.json is not
touched. A Kit folder that already exists with other content stops the copy (nothing is written); with
--force it is moved to kits/_archive/<kit> (-2, -3, ... when taken, as Studio does) and replaced. A folder
that already holds the same files is left as it is.

  python tools/device-kits/build-device-kits.py                 # all demos
  python tools/device-kits/build-device-kits.py --demo fps      # one demo
  python tools/device-kits/build-device-kits.py --check         # write nothing, list what would change
  python tools/device-kits/build-device-kits.py --studio-dir <work folder>   # build, then copy to Studio

Checks (the run fails on any of them): each clip found exactly once in clip_dirs; no other audio file with
the same name and different content anywhere under the demo's Assets (the FIRE table is keyed by
AudioClip.name; for Unreal: at most one <prefix><clip>.uasset under Content, the asset the table names); Kit and event names match contracts; the manifest validates against the contracts schema
(when jsonschema and the schema are available); all Kits on disk together stay within 256 events and the
4 MB audio budget (estimated as IMA ADPCM, 4 bits per sample and channel).
Requires numpy, and scipy when a clip has to be resampled.
"""
import argparse
import io
import json
import math
import re
import shutil
import sys
import uuid
import wave
from pathlib import Path

import numpy as np

DEMOS_ROOT = Path(__file__).resolve().parents[2]
OUT_ROOT = DEMOS_ROOT / 'device-kits'
DEMOS = {
    'boxing-vr': DEMOS_ROOT / 'unity' / 'boxing-vr',
    'energy-duel': DEMOS_ROOT / 'unity' / 'energy-duel',
    'fps': DEMOS_ROOT / 'unity' / 'fps',
    'gloveball': DEMOS_ROOT / 'unity' / 'gloveball',
    'handdemo': DEMOS_ROOT / 'unity' / 'handdemo',
    'safety-mill': DEMOS_ROOT / 'unreal' / 'safety-mill-vr',
    'trex-encounter': DEMOS_ROOT / 'unreal' / 'trex-encounter',
}
CONFIG_NAME = 'haptics-fire.json'
TABLE_PATH = Path('Assets') / 'Resources' / 'HapbeatFireTable.json'
UNREAL_TABLE_PATH = Path('Content') / 'Hapbeat' / 'FireTable' / 'HapbeatFireTable.json'
# Workspace layout (hapbeat-sdk-workspace): contracts sits next to hapbeat-demos.
DEFAULT_SCHEMA = DEMOS_ROOT.parent / 'repos-core' / 'hapbeat-contracts' / 'schemas' / 'kit-manifest.schema.json'

KIT_NAME = re.compile(r'^[a-z][a-z0-9-]{0,63}$')
EVENT_BASENAME = re.compile(r'^[a-z][a-z0-9_-]{0,63}$')
AUDIO_EXTENSIONS = {'.wav', '.mp3', '.ogg', '.aif', '.aiff', '.flac'}

TARGET_RATE = 16000
MAX_EVENTS = 256                      # device event table
CAPACITY_BYTES = 4 * 1024 * 1024      # smallest audio storage we plan for (4 MB models)
ADPCM_BYTES_PER_SAMPLE = 0.5          # IMA ADPCM, per channel


class BuildError(Exception):
    pass


def event_basename(clip_name):
    """`launcherShot` -> `launcher_shot`; names already lower case are kept."""
    return re.sub(r'(?<=[a-z0-9])([A-Z])', r'_\1', clip_name).lower()


def read_wav(path):
    """(rate, channels, int samples frames x channels, header is the plain 44-byte PCM16 one, file bytes)."""
    raw = path.read_bytes()
    try:
        with wave.open(io.BytesIO(raw), 'rb') as w:
            rate, channels, width, n = w.getframerate(), w.getnchannels(), w.getsampwidth(), w.getnframes()
            frames = w.readframes(n)
    except (wave.Error, EOFError) as exc:
        raise BuildError(f'{path}: not a PCM WAV ({exc})') from exc
    if width == 1:
        samples = (np.frombuffer(frames, dtype=np.uint8).astype(np.int32) - 128) << 8
    elif width == 2:
        samples = np.frombuffer(frames, dtype='<i2').astype(np.int32)
    elif width == 3:
        b = np.frombuffer(frames, dtype=np.uint8).reshape(-1, 3).astype(np.int32)
        samples = ((b[:, 0] | (b[:, 1] << 8) | (b[:, 2] << 16)) << 8) >> 16
    elif width == 4:
        samples = (np.frombuffer(frames, dtype='<i4').astype(np.int64) >> 16).astype(np.int32)
    else:
        raise BuildError(f'{path}: unsupported sample width {width}')
    samples = samples.reshape(-1, channels)
    plain = width == 2 and raw[12:16] == b'fmt ' and raw[36:40] == b'data'
    return rate, channels, samples, plain, raw


def resample(samples, rate):
    from scipy.signal import resample_poly
    g = math.gcd(TARGET_RATE, rate)
    out = resample_poly(samples.astype(np.float64), TARGET_RATE // g, rate // g, axis=0)
    return np.clip(np.round(out), -32768, 32767).astype(np.int32)


def wav_bytes(samples, channels):
    buf = io.BytesIO()
    with wave.open(buf, 'wb') as w:
        w.setnchannels(channels)
        w.setsampwidth(2)
        w.setframerate(TARGET_RATE)
        w.writeframes(samples.astype('<i2').tobytes())
    return buf.getvalue()


def install_clip(path):
    """16 kHz PCM16 bytes of the WAV at *path* (copied unchanged when it already is one), and its metadata."""
    rate, channels, samples, plain, raw = read_wav(path)
    if rate == TARGET_RATE and plain:
        data, note = raw, ''
    elif rate == TARGET_RATE:
        data, note = wav_bytes(samples, channels), 'rewritten as plain 16 kHz PCM16'
    else:
        samples = resample(samples, rate)
        data, note = wav_bytes(samples, channels), f'{rate} Hz -> {TARGET_RATE} Hz'
    frames = len(samples)
    meta = {
        'duration_ms': round(frames / TARGET_RATE * 1000, 2),
        'sample_rate': TARGET_RATE,
        'channels': channels,
        'format': 'pcm_s16le',
    }
    return data, meta, frames, note


def json_text(obj):
    return json.dumps(obj, indent=2, ensure_ascii=False) + '\n'


class Writer:
    """Writes only changed files; with check=True writes nothing and only records."""

    def __init__(self, check):
        self.check = check
        self.changed = []

    def write(self, path, data):
        text = isinstance(data, str)
        data = data.encode('utf-8') if text else data
        if path.exists():
            current = path.read_bytes()
            # A checkout with core.autocrlf has CRLF in text files that git stores with LF.
            if current == data or (text and current.replace(b'\r\n', b'\n') == data):
                return
        self.changed.append(path)
        if not self.check:
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(data)

    def remove(self, path):
        self.changed.append(path)
        if not self.check:
            path.unlink()


def audio_index(assets):
    index = {}
    for p in assets.rglob('*'):
        if p.suffix.lower() in AUDIO_EXTENSIONS and p.is_file():
            index.setdefault(p.stem, []).append(p)
    return index


def load_config(demo, repo):
    path = repo / CONFIG_NAME
    if not path.exists():
        raise BuildError(f'{demo}: {path} is missing')
    config = json.loads(path.read_text(encoding='utf-8'))
    kit = config.get('kit')
    if not isinstance(kit, str) or not KIT_NAME.match(kit):
        raise BuildError(f'{demo}: "kit" must match {KIT_NAME.pattern}')
    clip_dirs = config.get('clip_dirs')
    clips = config.get('clips')
    if not isinstance(clip_dirs, list) or not clip_dirs or not all(isinstance(d, str) for d in clip_dirs):
        raise BuildError(f'{demo}: "clip_dirs" must be a non-empty list of paths')
    if not isinstance(clips, list) or not all(isinstance(c, str) for c in clips):
        raise BuildError(f'{demo}: "clips" must be a list of clip names')
    if len(set(clips)) != len(clips):
        raise BuildError(f'{demo}: "clips" lists a clip twice')
    prefix = config.get('clip_asset_prefix', '')
    if not isinstance(prefix, str):
        raise BuildError(f'{demo}: "clip_asset_prefix" must be a string')
    return kit, clip_dirs, clips, prefix


def is_unreal(repo):
    return any(repo.glob('*.uproject'))


def demo_clip_gains(repo, unreal):
    """{WAV stem: [(clip_gain, manifest path relative to repo, event id)]} from the demo's own Kit manifests.

    Unity: every *manifest*.json under Assets; Unreal: under Content (the SDK plugin's sample Kits sit under
    Plugins/ and are not read). Both buckets (`events`, `stream_events`) are read; `clip_gain` is preferred,
    `intensity` is its name before DEC-103. An event with neither gives no value."""
    gains = {}
    for path in sorted((repo / ('Content' if unreal else 'Assets')).rglob('*.json')):
        if 'manifest' not in path.name.lower() or not path.is_file():
            continue
        try:
            manifest = json.loads(path.read_text(encoding='utf-8'))
        except (ValueError, UnicodeDecodeError) as exc:
            raise BuildError(f'{path}: not a readable manifest ({exc})') from exc
        if not isinstance(manifest, dict):
            continue
        for bucket in ('events', 'stream_events'):
            for event_id, event in (manifest.get(bucket) or {}).items():
                if not isinstance(event, dict) or not isinstance(event.get('clip'), str):
                    continue
                params = event.get('parameters') or {}
                value = params.get('clip_gain', params.get('intensity'))
                if isinstance(value, bool) or not isinstance(value, (int, float)):
                    continue
                stem = Path(event['clip'].replace('\\', '/')).stem
                gains.setdefault(stem, []).append((value, path.relative_to(repo).as_posix(), event_id))
    return gains


def clip_gain_for(name, gains):
    """(clip_gain, a note saying where it came from) for the clip *name*."""
    found = gains.get(name, [])
    values = sorted({v for v, _, _ in found})
    if not found:
        return 1.0, f"{name}: clip_gain 1.0 (default; no event for {name}.wav in the demo's Kit manifests)"
    if len(values) > 1:
        where = ', '.join(f'{e} = {v}' for v, _, e in found)
        return 1.0, f"{name}: clip_gain 1.0 (default; the demo's events for {name}.wav differ: {where})"
    sources = '; '.join(sorted({p for _, p, _ in found}))
    events = ', '.join(e for _, _, e in found)
    return values[0], f'{name}: clip_gain {values[0]} from {sources} ({events})'


def find_clip(demo, repo, clip_dirs, name):
    found = []
    for d in clip_dirs:
        base = repo / d
        if not base.is_dir():
            raise BuildError(f'{demo}: clip_dirs entry {d} is not a folder')
        found += [p for p in base.rglob(name + '.wav') if p.stem == name]
    if len(found) != 1:
        raise BuildError(f'{demo}: clip {name} found {len(found)} times in clip_dirs (need exactly 1)')
    return found[0]


def build_demo(demo, repo, writer, schema):
    kit, clip_dirs, clips, prefix = load_config(demo, repo)
    unreal = is_unreal(repo)
    if unreal and not prefix:
        raise BuildError(f'{demo}: an Unreal demo needs "clip_asset_prefix" (the UHapbeatClip asset name prefix)')
    if not unreal and prefix:
        raise BuildError(f'{demo}: "clip_asset_prefix" is for Unreal demos (Unity keys the table by AudioClip.name)')
    # Unity: other audio files of the same name (AudioClip.name is the key). Unreal: the clip assets.
    index = {} if unreal else audio_index(repo / 'Assets')
    assets = {}
    if unreal:
        for p in (repo / 'Content').rglob(prefix + '*.uasset'):
            assets.setdefault(p.stem, []).append(p)
    gains = demo_clip_gains(repo, unreal)
    kit_dir = OUT_ROOT / kit
    clips_dir = kit_dir / 'install-clips'

    # studio_files: the Kit folder as --studio-dir copies it (relative path -> bytes).
    events, install_clips, table, notes, studio_files = {}, {}, {}, [], {}
    seconds = 0.0
    estimate = 0
    for name in clips:
        source = find_clip(demo, repo, clip_dirs, name)
        content = source.read_bytes()
        for other in index.get(name, []):
            if other.resolve() == source.resolve():
                continue
            if other.read_bytes() != content:
                raise BuildError(f'{demo}: AudioClip name {name} is also {other.relative_to(repo)} with other '
                                 'content; the FIRE table is keyed by name, so this clip cannot be listed')
            notes.append(f'{name}: the same file is also at {other.relative_to(repo).as_posix()} (identical)')
        key = prefix + name
        if unreal:
            found = assets.get(key, [])
            if len(found) != 1:
                raise BuildError(f'{demo}: clip asset {key} found {len(found)} times under Content (need exactly 1; '
                                 'import the Kit into the project first)')

        basename = event_basename(name)
        if not EVENT_BASENAME.match(basename):
            raise BuildError(f'{demo}: clip {name} gives event name {basename}, which does not match '
                             f'{EVENT_BASENAME.pattern}')
        event_id = f'{kit}.{basename}'
        if event_id in events:
            raise BuildError(f'{demo}: two clips map to event {event_id}')
        if basename != name:
            notes.append(f'{name}: event {event_id}')

        data, meta, frames, note = install_clip(source)
        if note:
            notes.append(f'{name}: {note}')
        gain, gain_note = clip_gain_for(name, gains)
        notes.append(gain_note)
        file_name = basename + '.wav'
        writer.write(clips_dir / file_name, data)
        events[event_id] = {'clip': file_name, 'description': f'{name} (one-shot, played by FIRE)',
                            'parameters': {'clip_gain': gain, 'loop': False}}
        studio_files[f'install-clips/{file_name}'] = data
        studio_files[f'source/{file_name}'] = content
        install_clips[file_name] = meta
        table[key] = event_id
        seconds += frames / TARGET_RATE
        estimate += math.ceil(frames * meta['channels'] * ADPCM_BYTES_PER_SAMPLE)

    if clips_dir.is_dir():
        for stale in sorted(clips_dir.iterdir()):
            if stale.name not in install_clips:
                writer.remove(stale)

    manifest = {
        'schema_version': '2.0.0',
        'version': '1.0.0',
        'name': kit,
        'description': f'{demo}: one-shot clips stored on the device for FIRE delivery '
                       '(hapbeat-demos tools/device-kits/build-device-kits.py)',
        'author': 'Hapbeat',
        'target_device': {'firmware_version_min': '0.1.0'},
        'events': dict(sorted(events.items())),
        'install_clips': dict(sorted(install_clips.items())),
    }
    validate_manifest(manifest, kit_dir, schema, writer)
    writer.write(kit_dir / f'{kit}-manifest.json', json_text(manifest))
    studio_files[f'{kit}-manifest.json'] = json_text(manifest).encode('utf-8')

    table_path = repo / (UNREAL_TABLE_PATH if unreal else TABLE_PATH)
    writer.write(table_path, json_text({'version': 1, 'kit': kit, 'clips': dict(sorted(table.items()))}))
    meta_path = table_path.with_name(table_path.name + '.meta')
    if not unreal and not meta_path.exists():
        writer.write(meta_path, 'fileFormatVersion: 2\n'
                                f'guid: {uuid.uuid4().hex}\n'
                                'TextScriptImporter:\n'
                                '  externalObjects: {}\n'
                                '  userData: \n'
                                '  assetBundleName: \n'
                                '  assetBundleVariant: \n')
    return {'demo': demo, 'kit': kit, 'events': len(events), 'seconds': seconds, 'bytes': estimate,
            'notes': notes, 'studio_files': studio_files}


def validate_manifest(manifest, kit_dir, schema, writer):
    if schema is not None:
        import jsonschema
        errors = list(jsonschema.Draft7Validator(schema).iter_errors(manifest))
        if errors:
            raise BuildError(f'{manifest["name"]}: manifest does not match the contracts schema: '
                             + '; '.join(e.message for e in errors))
    for event_id, event in manifest['events'].items():
        if event['clip'] not in manifest['install_clips']:
            raise BuildError(f'{event_id}: {event["clip"]} has no install_clips entry')
        if not writer.check and not (kit_dir / 'install-clips' / event['clip']).is_file():
            raise BuildError(f'{event_id}: install-clips/{event["clip"]} was not written')


def studio_folder_matches(dest, files):
    """True when the Kit folder *dest* holds exactly *files* (Studio's own files beside them are ignored)."""
    on_disk = {f'{d}/{p.name}' for d in ('install-clips', 'source') if (dest / d).is_dir()
               for p in (dest / d).iterdir()}
    expected = {rel for rel in files if '/' in rel}
    if on_disk != expected:
        return False
    return all((dest / rel).is_file() and (dest / rel).read_bytes() == data for rel, data in files.items())


def archive_path(archive_root, kit):
    """kits/_archive/<kit>, or <kit>-2, -3, ... when taken (Studio's archiveKitFolder naming)."""
    path = archive_root / kit
    suffix = 2
    while path.exists():
        path = archive_root / f'{kit}-{suffix}'
        suffix += 1
    return path


def copy_to_studio(rows, studio_dir, force, check):
    """Copy the built Kits to <studio_dir>/kits/<kit>/; returns the lines to print. Every folder is checked
    before anything is written, so a refused folder leaves the work folder untouched."""
    kits_root = studio_dir / 'kits'
    if not kits_root.is_dir():
        raise BuildError(f'{kits_root} is not a folder (is {studio_dir} the Studio work folder?)')
    plan = []
    for r in rows:
        dest = kits_root / r['kit']
        files = r['studio_files']
        if not dest.exists():
            plan.append((dest, files, None))
        elif studio_folder_matches(dest, files):
            plan.append((dest, None, None))
        elif force:
            plan.append((dest, files, archive_path(kits_root / '_archive', r['kit'])))
        else:
            raise BuildError(f'{dest} already exists with other content; nothing was copied '
                             '(--force moves it to kits/_archive/ and replaces it)')
    lines = []
    for dest, files, archived in plan:
        if files is None:
            lines.append(f'studio: {dest} already holds this Kit (unchanged)')
            continue
        if not check:
            if archived is not None:
                archived.parent.mkdir(exist_ok=True)
                shutil.move(str(dest), str(archived))
            for rel, data in files.items():
                path = dest / rel
                path.parent.mkdir(parents=True, exist_ok=True)
                path.write_bytes(data)
        line = f'studio: {"would copy" if check else "copied"} {len(files)} file(s) to {dest}'
        if archived is not None:
            line += f'; the folder there {"would move" if check else "moved"} to {archived}'
        lines.append(line)
    return lines


def kits_on_disk():
    """{name: (events, estimated bytes)} of every Kit under device-kits/, from its manifest."""
    result = {}
    if not OUT_ROOT.is_dir():
        return result
    for kit_dir in sorted(p for p in OUT_ROOT.iterdir() if p.is_dir()):
        manifest_path = kit_dir / f'{kit_dir.name}-manifest.json'
        if not manifest_path.exists():
            continue
        manifest = json.loads(manifest_path.read_text(encoding='utf-8'))
        estimate = 0
        for meta in manifest.get('install_clips', {}).values():
            frames = round(meta['duration_ms'] / 1000 * meta['sample_rate'])
            estimate += math.ceil(frames * meta['channels'] * ADPCM_BYTES_PER_SAMPLE)
        result[kit_dir.name] = (len(manifest.get('events', {})), estimate)
    return result


def load_schema(path):
    try:
        import jsonschema  # noqa: F401
    except ImportError:
        print('note: jsonschema is not installed; the manifest is checked without the contracts schema')
        return None
    if not path.exists():
        print(f'note: {path} not found; the manifest is checked without the contracts schema')
        return None
    return json.loads(path.read_text(encoding='utf-8'))


def main():
    parser = argparse.ArgumentParser(description=__doc__.split('\n')[0])
    parser.add_argument('--demo', choices=sorted(DEMOS), help='build one demo (default: all)')
    parser.add_argument('--check', action='store_true', help='write nothing; list the files that would change')
    parser.add_argument('--schema', type=Path, default=DEFAULT_SCHEMA, help='contracts kit-manifest.schema.json')
    parser.add_argument('--studio-dir', type=Path,
                        help='Studio work folder; also copy the built Kits to its kits/ (see the module docstring)')
    parser.add_argument('--force', action='store_true',
                        help='with --studio-dir: move a differing Kit folder to kits/_archive/ and replace it')
    args = parser.parse_args()
    if args.force and args.studio_dir is None:
        parser.error('--force is only used with --studio-dir')

    schema = load_schema(args.schema)
    writer = Writer(args.check)
    demos = [args.demo] if args.demo else sorted(DEMOS)
    rows = []
    try:
        for demo in demos:
            rows.append(build_demo(demo, DEMOS[demo], writer, schema))
        names = [r['kit'] for r in rows]
        if len(set(names)) != len(names):
            raise BuildError('two demos use the same Kit name')
    except BuildError as exc:
        print(f'error: {exc}', file=sys.stderr)
        return 1

    print(f'{"demo":<15} {"kit":<21} {"events":>6} {"seconds":>8} {"est. KB":>8}')
    for r in rows:
        print(f'{r["demo"]:<15} {r["kit"]:<21} {r["events"]:>6} {r["seconds"]:>8.2f} {r["bytes"] / 1024:>8.1f}')
        for note in r['notes']:
            print(f'    {note}')

    # Every Kit on disk goes to the same device, so the limits apply to all of them together.
    totals = kits_on_disk()
    totals.update({r['kit']: (r['events'], r['bytes']) for r in rows})
    events = sum(ev for ev, _ in totals.values())
    size = sum(est for _, est in totals.values())
    print(f'all Kits ({len(totals)}): {events} events (limit {MAX_EVENTS}), '
          f'~{size / 1024:.1f} KB = {size / CAPACITY_BYTES * 100:.1f}% of 4 MB (IMA ADPCM estimate)')
    if args.check:
        for path in writer.changed:
            print(f'would change: {path}')
    else:
        print(f'{len(writer.changed)} file(s) written or removed')
    if events > MAX_EVENTS:
        print(f'error: {events} events exceed the device limit of {MAX_EVENTS}', file=sys.stderr)
        return 1
    if size > CAPACITY_BYTES:
        print('error: the Kits do not fit in 4 MB', file=sys.stderr)
        return 1
    if args.studio_dir is not None:
        try:
            for line in copy_to_studio(rows, args.studio_dir, args.force, args.check):
                print(line)
        except BuildError as exc:
            print(f'error: {exc}', file=sys.stderr)
            return 1
    return 0


if __name__ == '__main__':
    sys.exit(main())
