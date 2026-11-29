"""Offline checks for install-device-kits.py: a fake device on 127.0.0.1:7701 (direct path) and a fake
helper daemon on a free local port (WebSocket path). No real Hapbeat is contacted and nothing is played.

  <python with hapbeat-helper> tools/device-kits/test_install_device_kits.py
e.g. C:/pipx/home/venvs/hapbeat-helper/Scripts/python.exe (the direct-path test needs local port 7701 free).
"""
import argparse
import asyncio
import base64
import importlib.util
import io
import json
import socket
import tempfile
import threading
import unittest
import wave
import zipfile
from pathlib import Path

HERE = Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location('install_device_kits', HERE / 'install-device-kits.py')
tool = importlib.util.module_from_spec(spec)
spec.loader.exec_module(tool)


def make_kit(root, name, clips):
    kit_dir = root / name
    (kit_dir / 'install-clips').mkdir(parents=True)
    events, metas = {}, {}
    for clip, frames in clips.items():
        with wave.open(str(kit_dir / 'install-clips' / f'{clip}.wav'), 'wb') as w:
            w.setnchannels(1)
            w.setsampwidth(2)
            w.setframerate(16000)
            w.writeframes(b'\0\0' * frames)
        events[f'{name}.{clip}'] = {'clip': f'{clip}.wav'}
        metas[f'{clip}.wav'] = {'duration_ms': frames / 16, 'sample_rate': 16000, 'channels': 1,
                                'format': 'pcm_s16le'}
    manifest = {'schema_version': '2.0.0', 'version': '1.0.0', 'name': name, 'events': events,
                'install_clips': metas}
    (kit_dir / f'{name}-manifest.json').write_text(json.dumps(manifest), encoding='utf-8')
    return kit_dir


class FakeDevice:
    """The firmware's JSON-line TCP 7701 commands used by a Kit install (one command per connection)."""

    def __init__(self, free=64 * 1024):
        self.kits = {'old-kit': ['old-kit.x']}
        self.total, self.used = 64 * 1024, 64 * 1024 - free
        self.commands = []
        self._sock = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
        self._sock.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
        self._sock.bind(('127.0.0.1', 7701))
        self._sock.listen(4)
        self._stop = False
        threading.Thread(target=self._serve, daemon=True).start()

    def close(self):
        self._stop = True
        self._sock.close()

    def _serve(self):
        while not self._stop:
            try:
                conn, _ = self._sock.accept()
            except OSError:
                return
            threading.Thread(target=self._client, args=(conn,), daemon=True).start()

    def _client(self, conn):
        f = conn.makefile('rb')
        send = lambda obj: conn.sendall((json.dumps(obj) + '\n').encode())  # noqa: E731
        files, kit = {}, None
        try:
            while True:
                line = f.readline()
                if not line:
                    return
                cmd = json.loads(line)
                name = cmd['cmd']
                self.commands.append(name)
                if name == 'get_info':
                    send({'status': 'ok', 'name': 'fake'})
                elif name == 'kit_list':
                    send({'status': 'ok', 'kits': [{'kit_id': k, 'version': '1.0.0',
                                                    'events': [{'name': e, 'mode': 'command'} for e in ev]}
                                                   for k, ev in self.kits.items()]})
                elif name == 'kit_space':
                    send({'status': 'ok', 'total': self.total, 'used': self.used, 'free': self.total - self.used})
                elif name == 'kit_delete':
                    self.kits.pop(cmd['kit_id'], None)
                    self.used = 0
                    send({'status': 'ok', 'message': 'kit deleted'})
                elif name == 'kit_install':
                    kit = cmd['kit_id']
                    send({'status': 'ok'})
                elif name == 'file_begin':
                    send({'status': 'ok'})
                    data = f.read(cmd['size'])
                    files[cmd['path']] = data
                    if cmd['path'].endswith('.wav'):
                        self.used += len(data) // 4
                    send({'status': 'ok', 'message': 'file received'})
                elif name == 'kit_commit':
                    manifest = json.loads(files['manifest.json'])
                    self.kits[kit] = sorted(manifest['events'])
                    send({'status': 'ok'})
                else:
                    send({'status': 'error', 'message': 'unknown'})
        except OSError:
            pass    # the helper closes with RST (SO_LINGER 0)
        finally:
            conn.close()


def args(**kw):
    return argparse.Namespace(erase_first=kw.get('erase_first', False))


class DirectPathTest(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        root = Path(self.tmp.name)
        make_kit(root, 'a-kit', {'hit': 800, 'step_soft': 400})
        make_kit(root, 'b-kit', {'boom': 1600})
        self.kits = tool.load_kits(root)

    def tearDown(self):
        self.tmp.cleanup()

    def test_installs_and_checks_every_event(self):
        device = FakeDevice()
        try:
            ok = tool.install_on(tool.Direct(), '127.0.0.1', self.kits, args())
        finally:
            device.close()
        self.assertTrue(ok)
        self.assertEqual(device.kits['a-kit'], ['a-kit.hit', 'a-kit.step_soft'])
        self.assertEqual(device.kits['b-kit'], ['b-kit.boom'])
        self.assertIn('old-kit', device.kits)                       # not erased by default
        self.assertNotIn('kit_delete', device.commands)

    def test_stops_before_sending_when_full(self):
        device = FakeDevice(free=100)
        try:
            with self.assertRaisesRegex(RuntimeError, '--erase-first'):
                tool.install_on(tool.Direct(), '127.0.0.1', self.kits, args())
        finally:
            device.close()
        self.assertNotIn('kit_install', device.commands)

    def test_erase_first_deletes_then_installs(self):
        device = FakeDevice(free=100)
        try:
            ok = tool.install_on(tool.Direct(), '127.0.0.1', self.kits, args(erase_first=True))
        finally:
            device.close()
        self.assertTrue(ok)
        self.assertNotIn('old-kit', device.kits)
        self.assertLess(device.commands.index('kit_delete'), device.commands.index('kit_install'))


class FakeDaemon:
    """The helper daemon's WebSocket replies used by the tool, backed by a dict of Kits."""

    def __init__(self):
        import websockets
        self.kits = {'old-kit': ['old-kit.x']}
        self.zips = []
        self.loop = asyncio.new_event_loop()
        ready = threading.Event()

        async def start():
            self.server = await websockets.serve(self._handle, '127.0.0.1', 0)
            self.port = self.server.sockets[0].getsockname()[1]
            ready.set()

        def run():
            asyncio.set_event_loop(self.loop)
            self.loop.run_until_complete(start())
            self.loop.run_forever()

        threading.Thread(target=run, daemon=True).start()
        ready.wait(5)

    def close(self):
        async def shutdown():
            self.server.close()
            await self.server.wait_closed()
        asyncio.run_coroutine_threadsafe(shutdown(), self.loop).result(5)
        self.loop.call_soon_threadsafe(self.loop.stop)

    async def _handle(self, ws, *_):
        async for raw in ws:
            msg = json.loads(raw)
            t, p = msg['type'], msg.get('payload') or {}
            send = lambda o: ws.send(json.dumps(o))  # noqa: E731
            if t == 'list_devices':
                await send({'type': 'device_list', 'payload': {'devices': [
                    {'name': 'duo', 'ipAddress': '10.0.0.5', 'online': True, 'role': 'receiver'},
                    {'name': 'atom', 'ipAddress': '10.0.0.6', 'online': True, 'role': 'sensor'}]}})
            elif t == 'kit_list':
                await send({'type': 'kit_list_result', 'payload': {'device': p['ip'], 'status': 'ok', 'kits': [
                    {'kit_id': k, 'events': [{'name': e} for e in ev]} for k, ev in self.kits.items()]}})
            elif t == 'query_space':
                await send({'type': 'space_result', 'payload': {'device': p['ip'], 'total_bytes': 65536,
                                                                'used_bytes': 0, 'free_bytes': 65536}})
            elif t == 'kit_delete':
                self.kits.pop(p['kit_id'], None)
                await send({'type': 'write_progress', 'payload': {'cmd': 'kit_delete', 'ip': p['ip']}})
                await send({'type': 'write_result', 'payload': {'success': True, 'cmd': 'kit_delete'}})
            elif t == 'deploy_kit_data':
                zf = zipfile.ZipFile(io.BytesIO(base64.b64decode(p['zip_base64'])))
                self.zips.append(sorted(zf.namelist()))
                kit = p['kit_id']
                manifest = json.loads(zf.read(f'{kit}/{kit}-manifest.json'))
                await send({'type': 'deploy_result', 'payload': {'success': True, 'message': 'deploy started',
                                                                 'kit_id': kit}})
                await send({'type': 'deploy_progress', 'payload': {'ip': p['targets'][0], 'kit_id': kit,
                                                                   'percent': 50, 'message': ''}})
                self.kits[kit] = sorted(manifest['events'])
                await send({'type': 'deploy_result', 'payload': {'success': True, 'ip': p['targets'][0],
                                                                 'kit_id': kit, 'message': 'ok'}})


class DaemonPathTest(unittest.TestCase):
    def test_lists_devices_installs_and_checks(self):
        with tempfile.TemporaryDirectory() as tmp:
            make_kit(Path(tmp), 'a-kit', {'hit': 800})
            kits = tool.load_kits(Path(tmp))
            daemon = FakeDaemon()
            transport = tool.ViaDaemon(daemon.port)
            try:
                devices = transport.devices(0)
                receivers = tool.choose(devices, argparse.Namespace(all=True))
                self.assertEqual([d['ip'] for d in receivers], ['10.0.0.5'])     # the sensor is left out
                ok = tool.install_on(transport, '10.0.0.5', kits, args(erase_first=True))
            finally:
                transport.close()
                daemon.close()
        self.assertTrue(ok)
        self.assertEqual(daemon.kits, {'a-kit': ['a-kit.hit']})
        self.assertEqual(daemon.zips, [['a-kit/a-kit-manifest.json', 'a-kit/install-clips/hit.wav']])


if __name__ == '__main__':
    unittest.main()
