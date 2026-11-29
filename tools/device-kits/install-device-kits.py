"""Install every Kit in hapbeat-demos/device-kits/ (build-device-kits.py) on the chosen Hapbeat(s) over Wi-Fi.

  python tools/device-kits/install-device-kits.py                  # find Hapbeats on the LAN, pick by number
  python tools/device-kits/install-device-kits.py --all            # every receiver found
  python tools/device-kits/install-device-kits.py --ip 192.168.0.12 [--ip ...]
  python tools/device-kits/install-device-kits.py --dry-run        # show the plan, send nothing
  python tools/device-kits/install-device-kits.py --erase-first    # delete every Kit on the device first

The transfer is hapbeat-helper's own (TCP 7701, contracts kit-install-protocol.md), the same two paths as
`hapbeat-helper ota`: with the helper daemon running, through its WebSocket API (it owns the device's single
TCP slot; it also normalizes install clips to stereo when ffmpeg is on its PATH); without it, by calling the
helper's module-level transfer directly. Afterwards each device's `kit_list` and `kit_space` are read back
and every event of every Kit is checked.

The device's audio storage is append-only: installing a Kit again adds its clips again, so repeated
installs fill it up. When the free space is too small the run stops before sending and asks for
--erase-first (which deletes every Kit on the device, including ones not built here).

Needs hapbeat-helper (pipx install hapbeat-helper). When this Python cannot import it, the script restarts
itself with the Python of the helper's pipx environment, or stops with the install hint.
"""
import argparse
import asyncio
import base64
import io
import json
import math
import os
import socket
import subprocess
import sys
import time
import zipfile
from pathlib import Path

DEMOS_ROOT = Path(__file__).resolve().parents[2]
KITS_ROOT = DEMOS_ROOT / 'device-kits'
HELPER_WS_PORT = 7703
ADPCM_BYTES_PER_SAMPLE = 0.5      # stored size per sample and channel (IMA ADPCM)
REEXEC_ENV = 'HAPBEAT_DEVICE_KITS_REEXEC'


# ── hapbeat-helper ───────────────────────────────────────────

def helper_python_candidates():
    explicit = os.environ.get('HAPBEAT_HELPER_PYTHON')
    if explicit:
        yield Path(explicit)
    homes = []
    try:
        out = subprocess.run(['pipx', 'environment', '--value', 'PIPX_LOCAL_VENVS'],
                             capture_output=True, text=True, timeout=20)
        if out.returncode == 0 and out.stdout.strip():
            homes.append(Path(out.stdout.strip()))
    except (OSError, subprocess.SubprocessError):
        pass
    homes += [Path.home() / '.local' / 'pipx' / 'venvs', Path.home() / 'pipx' / 'venvs']
    for home in homes:
        for rel in (('Scripts', 'python.exe'), ('bin', 'python')):
            yield home.joinpath('hapbeat-helper', *rel)


def ensure_helper():
    """Import hapbeat_helper, restarting under the helper's pipx Python if this one does not have it."""
    try:
        import hapbeat_helper  # noqa: F401
        return
    except ImportError:
        pass
    if not os.environ.get(REEXEC_ENV):
        for python in helper_python_candidates():
            if python.is_file():
                env = dict(os.environ, **{REEXEC_ENV: '1'})
                sys.exit(subprocess.call([str(python), str(Path(__file__).resolve()), *sys.argv[1:]], env=env))
    sys.exit('error: hapbeat-helper is not installed for this Python and no pipx install was found.\n'
             '       Install it with:  pipx install hapbeat-helper   (or set HAPBEAT_HELPER_PYTHON)')


def daemon_running(port):
    with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as s:
        s.settimeout(0.5)
        return s.connect_ex(('127.0.0.1', port)) == 0


class Direct:
    """No daemon: the helper's stateless transfer functions over our own TCP 7701 connections."""

    name = 'hapbeat-helper (direct TCP 7701)'
    stereo_clips = False

    def __init__(self):
        from hapbeat_helper import server
        self._server = server

    def devices(self, seconds):
        from hapbeat_helper.mdns_scanner import MdnsScanner
        scanner = MdnsScanner()
        scanner.start()
        try:
            time.sleep(seconds)
            found = scanner.get_devices()
        finally:
            scanner.stop()
        return [{'name': d.get('name', ''), 'ip': ip, 'role': d.get('role', ''), 'firmware': d.get('firmware', '')}
                for ip, d in sorted(found.items())]

    def _cmd(self, ip, cmd):
        resp = self._server._send_tcp_passthrough(ip, cmd) or {}
        if resp.get('status') != 'ok':
            raise RuntimeError(f'{cmd["cmd"]} on {ip}: {resp.get("error") or resp.get("message") or resp}')
        return resp

    def kit_list(self, ip):
        return self._cmd(ip, {'cmd': 'kit_list'}).get('kits') or []

    def kit_space(self, ip):
        r = self._cmd(ip, {'cmd': 'kit_space'})
        return {'total': r.get('total', 0), 'used': r.get('used', 0), 'free': r.get('free', 0)}

    def kit_delete(self, ip, kit):
        self._cmd(ip, {'cmd': 'kit_delete', 'kit_id': kit})

    def deploy(self, ip, kit_dir, kit, progress):
        ok, message = self._server._deploy_kit_to_device(ip, kit_dir, kit, progress)
        if not ok:
            raise RuntimeError(f'{kit} -> {ip}: {message}')

    def close(self):
        pass


class ViaDaemon:
    """Daemon running: its WebSocket API (list_devices, kit_list, query_space, kit_delete, deploy_kit_data)."""

    name = 'hapbeat-helper daemon (WebSocket)'
    stereo_clips = True     # the daemon normalizes install clips to 2 ch when it has ffmpeg

    def __init__(self, port):
        import websockets
        self._loop = asyncio.new_event_loop()
        self._ws = self._loop.run_until_complete(
            websockets.connect(f'ws://127.0.0.1:{port}', max_size=64 * 1024 * 1024))

    def _request(self, message, match, timeout, on_other=None):
        async def run():
            if message is not None:
                await self._ws.send(json.dumps(message))
            deadline = self._loop.time() + timeout
            while True:
                remaining = deadline - self._loop.time()
                if remaining <= 0:
                    raise RuntimeError(f'no reply from the helper to {message and message["type"]}')
                raw = await asyncio.wait_for(self._ws.recv(), timeout=remaining)
                try:
                    msg = json.loads(raw)
                except ValueError:
                    continue
                if not isinstance(msg, dict):
                    continue
                if match(msg):
                    return msg.get('payload') or {}
                if on_other is not None:
                    on_other(msg)
        return self._loop.run_until_complete(run())

    def devices(self, seconds):
        del seconds
        payload = self._request({'type': 'list_devices', 'payload': {}},
                                lambda m: m.get('type') == 'device_list', 10)
        return [{'name': d.get('name', ''), 'ip': d.get('ipAddress', ''), 'role': d.get('role') or '',
                 'firmware': d.get('firmwareVersion', ''), 'online': d.get('online', False)}
                for d in payload.get('devices') or [] if d.get('ipAddress')]

    def _query(self, ip, message_type, reply_type, extra=None):
        payload = self._request({'type': message_type, 'payload': {'ip': ip, **(extra or {})}},
                                lambda m: m.get('type') == reply_type
                                and (m.get('payload') or {}).get('device') == ip, 20)
        if payload.get('error'):
            raise RuntimeError(f'{message_type} on {ip}: {payload["error"]}')
        return payload

    def kit_list(self, ip):
        return self._query(ip, 'kit_list', 'kit_list_result').get('kits') or []

    def kit_space(self, ip):
        p = self._query(ip, 'query_space', 'space_result')
        return {'total': p.get('total_bytes', 0), 'used': p.get('used_bytes', 0), 'free': p.get('free_bytes', 0)}

    def kit_delete(self, ip, kit):
        payload = self._request({'type': 'kit_delete', 'payload': {'ip': ip, 'kit_id': kit}},
                                lambda m: m.get('type') == 'write_result'
                                and (m.get('payload') or {}).get('cmd') == 'kit_delete', 30)
        if not payload.get('success'):
            raise RuntimeError(f'kit_delete {kit} on {ip}: {payload.get("message")}')

    def deploy(self, ip, kit_dir, kit, progress):
        buf = io.BytesIO()
        with zipfile.ZipFile(buf, 'w', zipfile.ZIP_DEFLATED) as zf:
            # One folder level, named after the Kit: the daemon descends into it and finds <kit>-manifest.json.
            for path in sorted(kit_dir.rglob('*')):
                if path.is_file():
                    zf.write(path, f'{kit}/{path.relative_to(kit_dir).as_posix()}')
        message = {'type': 'deploy_kit_data',
                   'payload': {'kit_id': kit, 'targets': [ip],
                               'zip_base64': base64.b64encode(buf.getvalue()).decode('ascii')}}

        def other(msg):
            p = msg.get('payload') or {}
            if msg.get('type') == 'deploy_progress' and p.get('ip') == ip and p.get('kit_id') == kit:
                progress(int(p.get('percent', 0) or 0), str(p.get('message', '')))

        started = self._request(message, lambda m: m.get('type') == 'deploy_result', 30, other)
        if not started.get('success'):
            raise RuntimeError(f'{kit} -> {ip}: {started.get("message")}')
        if started.get('ip') != ip:
            done = self._request(None, lambda m: m.get('type') == 'deploy_result'
                                 and (m.get('payload') or {}).get('ip') == ip
                                 and (m.get('payload') or {}).get('kit_id') == kit, 600, other)
            if not done.get('success'):
                raise RuntimeError(f'{kit} -> {ip}: {done.get("message")}')

    def close(self):
        self._loop.run_until_complete(self._ws.close())
        self._loop.close()


# ── Kits ─────────────────────────────────────────────────────

def load_kits(root):
    kits = []
    if root.is_dir():
        for kit_dir in sorted(p for p in root.iterdir() if p.is_dir()):
            manifest_path = kit_dir / f'{kit_dir.name}-manifest.json'
            if manifest_path.exists():
                manifest = json.loads(manifest_path.read_text(encoding='utf-8'))
                kits.append({'name': kit_dir.name, 'dir': kit_dir, 'events': sorted(manifest.get('events', {})),
                             'clips': manifest.get('install_clips', {})})
    return kits


def stored_bytes(kit, stereo):
    total = 0
    for meta in kit['clips'].values():
        channels = max(meta.get('channels', 1), 2) if stereo else meta.get('channels', 1)
        frames = round(meta['duration_ms'] / 1000 * meta['sample_rate'])
        total += math.ceil(frames * channels * ADPCM_BYTES_PER_SAMPLE)
    return total


def choose(devices, args):
    receivers = [d for d in devices if d.get('role') in ('', 'receiver') and d.get('online', True)]
    if args.all:
        return receivers
    if not devices:
        return []
    for i, d in enumerate(devices, 1):
        role = d.get('role') or 'receiver'
        state = '' if d.get('online', True) else '  [offline]'
        print(f'  {i}. {d.get("name") or "(unnamed)"}  {d["ip"]}  {role}  fw {d.get("firmware") or "?"}{state}')
    if not sys.stdin.isatty():
        sys.exit('error: pick devices with --all or --ip when not run interactively')
    answer = input('Install on which? numbers like 1,3, or "all" (receivers), empty to quit: ').strip().lower()
    if not answer:
        return []
    if answer == 'all':
        return receivers
    picked = []
    for part in answer.replace(' ', '').split(','):
        if not part.isdigit() or not 1 <= int(part) <= len(devices):
            sys.exit(f'error: {part!r} is not a number from the list')
        picked.append(devices[int(part) - 1])
    return picked


def progress_printer(prefix):
    def cb(percent, message):
        del message
        sys.stdout.write(f'\r  {prefix} {percent:3d}%')
        sys.stdout.flush()
    return cb


def install_on(transport, ip, kits, args):
    before = transport.kit_list(ip)
    space = transport.kit_space(ip)
    need = sum(stored_bytes(k, transport.stereo_clips) for k in kits)
    print(f'{ip}: {len(before)} Kit(s) on the device, free {space["free"] / 1024:.0f} / '
          f'{space["total"] / 1024:.0f} KB, these Kits need ~{need / 1024:.0f} KB')
    if args.erase_first:
        for k in before:
            kit_id = k.get('kit_id')
            if kit_id:
                transport.kit_delete(ip, kit_id)
                print(f'  deleted {kit_id}')
        space = transport.kit_space(ip)
    elif space['free'] < need:
        raise RuntimeError(f'only {space["free"] / 1024:.0f} KB free on {ip}; the audio storage only grows when '
                           'Kits are installed again. Run again with --erase-first (deletes every Kit on it).')
    for kit in kits:
        transport.deploy(ip, kit['dir'], kit['name'], progress_printer(kit['name']))
        print(f'\r  {kit["name"]}: installed ({len(kit["events"])} events)')

    after = {k.get('kit_id'): {e.get('name') if isinstance(e, dict) else e for e in k.get('events') or []}
             for k in transport.kit_list(ip)}
    space = transport.kit_space(ip)
    rows, ok = [], True
    for kit in kits:
        present = after.get(kit['name'], set())
        missing = [e for e in kit['events'] if e not in present]
        ok = ok and not missing
        rows.append((kit['name'], len(kit['events']) - len(missing), len(kit['events']),
                     ', '.join(missing[:3]) + (' ...' if len(missing) > 3 else '')))
    print(f'  {"kit":<18} {"on device":>9}  missing')
    for name, have, want, missing in rows:
        print(f'  {name:<18} {have:>4}/{want:<4}  {missing or "-"}')
    print(f'  storage used {space["used"] / 1024:.0f} / {space["total"] / 1024:.0f} KB, '
          f'free {space["free"] / 1024:.0f} KB')
    return ok


def main():
    parser = argparse.ArgumentParser(description=__doc__.split('\n')[0])
    parser.add_argument('--ip', action='append', default=[], help='device IP (repeatable); skips the LAN search')
    parser.add_argument('--all', action='store_true', help='every receiver found on the LAN')
    parser.add_argument('--dry-run', action='store_true', help='show the plan; send nothing to any device')
    parser.add_argument('--erase-first', action='store_true',
                        help='delete every Kit on the device before installing (frees the audio storage)')
    parser.add_argument('--kits', type=Path, default=KITS_ROOT, help='folder with the built Kits')
    parser.add_argument('--scan-seconds', type=float, default=3.0, help='LAN search time without the daemon')
    parser.add_argument('--helper-port', type=int, default=HELPER_WS_PORT, help='hapbeat-helper WebSocket port')
    args = parser.parse_args()

    kits = load_kits(args.kits)
    if not kits:
        sys.exit(f'error: no Kits in {args.kits}; run tools/device-kits/build-device-kits.py first')
    events = sum(len(k['events']) for k in kits)
    print(f'{len(kits)} Kit(s), {events} events: ' + ', '.join(k['name'] for k in kits))

    if args.dry_run and args.ip:
        transport = None
        stereo = daemon_running(args.helper_port)
    else:
        ensure_helper()
        transport = ViaDaemon(args.helper_port) if daemon_running(args.helper_port) else Direct()
        stereo = transport.stereo_clips
        print(f'transfer: {transport.name}')
    try:
        if args.ip:
            targets = [{'name': '', 'ip': ip} for ip in args.ip]
        else:
            print('searching the LAN for Hapbeats ...')
            targets = choose(transport.devices(args.scan_seconds), args)
        if not targets:
            print('no device chosen; nothing sent')
            return 1
        need = sum(stored_bytes(k, stereo) for k in kits)
        if args.dry_run:
            print('dry run: nothing is sent. Plan:')
            for t in targets:
                print(f'  {t["ip"]}: ' + ('delete every Kit, then ' if args.erase_first else '')
                      + f'install {len(kits)} Kit(s), ~{need / 1024:.0f} KB of audio storage, then check '
                      f'{events} events with kit_list')
            for k in kits:
                print(f'    {k["name"]}: {len(k["events"])} events, ~{stored_bytes(k, stereo) / 1024:.1f} KB')
            return 0
        failed = []
        for t in targets:
            try:
                if not install_on(transport, t['ip'], kits, args):
                    failed.append(t['ip'])
            except RuntimeError as exc:
                print(f'\nerror: {exc}', file=sys.stderr)
                failed.append(t['ip'])
        if failed:
            print('FAILED on: ' + ', '.join(failed), file=sys.stderr)
            return 1
        print('all events are on the device(s)')
        return 0
    finally:
        if transport is not None:
            transport.close()


if __name__ == '__main__':
    sys.exit(main())
