"""Protocol tests with private socket pairs and an isolated TCP echo fixture.

These do not establish offline application or browser acceptance.
"""
import base64
from concurrent.futures import ThreadPoolExecutor
import json
import socket
import socketserver
import struct
import threading
import unittest
import uuid
import importlib.util
from pathlib import Path

SPEC = importlib.util.spec_from_file_location(
    'whaledeck_offline_vm_transport', Path(__file__).with_name('offline_vm_transport.py'))
bridge = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(bridge)


def exact(connection, size):
    result = bytearray()
    while len(result) < size:
        data = connection.recv(size - len(result))
        if not data:
            raise EOFError('Test peer closed')
        result.extend(data)
    return bytes(result)


class Echo(socketserver.BaseRequestHandler):
    def handle(self):
        size = struct.unpack('!I', exact(self.request, 4))[0]
        value = exact(self.request, size)
        self.request.sendall(value)


class Tests(unittest.TestCase):
    def setUp(self):
        self.errors = []
        self.threads = []
        self.connections = []

    def tearDown(self):
        for connection in self.connections:
            bridge.close_socket(connection)
        for thread in self.threads:
            thread.join(timeout=3)
        self.assertEqual(self.errors, [])

    def start(self, action):
        def guarded():
            try:
                action()
            except (EOFError, ConnectionResetError, BrokenPipeError, OSError):
                pass
            except BaseException as error:
                self.errors.append(type(error).__name__)
        thread = threading.Thread(target=guarded, daemon=True)
        thread.start()
        self.threads.append(thread)

    def pair(self):
        left, right = socket.socketpair()
        self.connections.extend([left, right])
        return left, right

    def relay(self):
        listener = socketserver.ThreadingTCPServer(('127.0.0.1', 0), Echo)
        listener.daemon_threads = True
        self.addCleanup(listener.server_close)
        self.addCleanup(listener.shutdown)
        self.start(listener.serve_forever)
        left, right = self.pair()
        host = bridge.HttpRelay(bridge.socket_wire(left))
        guest = bridge.HttpRelay(bridge.socket_wire(right), guest=True,
                                connector=lambda port: socket.create_connection(listener.server_address))
        self.start(host.run)
        self.start(guest.run)
        return host

    def roundtrip(self, host, payload):
        client, server = socket.socketpair()
        client.settimeout(10)
        host.accept(server, 8080)
        try:
            client.sendall(struct.pack('!I', len(payload)) + payload)
            self.assertEqual(exact(client, len(payload)), payload)
            self.assertEqual(client.recv(1), b'')
        finally:
            client.close()

    def test_large_binary_stream_preserves_every_byte(self):
        self.roundtrip(self.relay(), bytes(range(256)) * 8192)

    def test_concurrent_channels_do_not_mix_requests(self):
        host = self.relay()
        with ThreadPoolExecutor(max_workers=8) as pool:
            list(pool.map(lambda i: self.roundtrip(host, ('synthetic-session-' + str(i)).encode() * 5000), range(8)))

    def test_unknown_target_is_refused_before_connecting(self):
        left, right = self.pair()
        called = []
        relay = bridge.HttpRelay(bridge.socket_wire(left), guest=True, connector=lambda port: called.append(port))
        with self.assertRaisesRegex(ValueError, 'TARGET_REFUSED'):
            relay.dispatch({'kind': 'open', 'id': uuid.uuid4().hex, 'port': 22})
        self.assertEqual(called, [])

    def test_oversized_http_chunk_is_refused(self):
        left, _ = self.pair()
        relay = bridge.HttpRelay(bridge.socket_wire(left), guest=True)
        with self.assertRaisesRegex(ValueError, 'PAYLOAD_TOO_LARGE'):
            relay.dispatch({'kind': 'data', 'id': uuid.uuid4().hex,
                            'data': base64.b64encode(b'x' * (bridge.CHUNK + 1)).decode()})

    def test_control_allows_only_fixed_verbs(self):
        left, right = self.pair()
        called = []
        self.start(lambda: bridge.guest_control(bridge.socket_wire(right), execute=lambda verb: called.append(verb)))
        wire = bridge.socket_wire(left)
        wire.send({'kind': 'call', 'id': uuid.uuid4().hex, 'verb': 'shell'})
        result = next(wire.messages())
        self.assertFalse(result['ok'])
        self.assertEqual(result['code'], 64)
        self.assertEqual(called, [])

    def test_example_check_only_accepts_the_fixed_verb(self):
        left, right = self.pair()
        called = []

        def execute(verb):
            called.append(verb)
            return {'ok': True, 'code': 0, 'data': ''}

        self.start(lambda: bridge.guest_control(bridge.socket_wire(right), execute=execute))
        wire = bridge.socket_wire(left)
        responses = wire.messages()
        for verb, code in [('website-examples 18771', 64), ('website-examples', 0)]:
            message_id = uuid.uuid4().hex
            wire.send({'kind': 'call', 'id': message_id, 'verb': verb})
            result = next(responses)
            self.assertEqual((result['id'], result['code'], result['ok']), (message_id, code, code == 0))
        self.assertEqual(called, ['website-examples'])

    def test_control_delivers_native_result_without_changing_payload(self):
        left, right = self.pair()
        result = b'{"syntheticResult":true}\n'
        self.start(lambda: bridge.guest_control(bridge.socket_wire(right), execute=lambda verb:
                   {'ok': True, 'code': 0, 'data': base64.b64encode(result).decode()}))
        control = bridge.HostControl(bridge.socket_wire(left))
        self.start(control.read)
        client, server = self.pair()
        self.start(lambda: control.serve(server))
        client.sendall(b'{"verb":"purchase-business"}\n')
        packet = json.loads(client.makefile('rb').readline())
        self.assertTrue(packet['ok'])
        self.assertEqual(base64.b64decode(packet['data']), result)

    def test_guest_restart_closes_old_streams_and_preserves_duplicate_epoch(self):
        left, right = self.pair()
        host = bridge.HttpRelay(bridge.socket_wire(left))
        old_client, old_server = self.pair()
        old_client.settimeout(1)
        host.attach(uuid.uuid4().hex, old_server, start=False)
        self.start(host.run)
        epoch = uuid.uuid4().hex
        peer = bridge.socket_wire(right)
        peer.send({'kind': 'reset', 'epoch': epoch})
        self.assertEqual(old_client.recv(1), b'')
        new_client, new_server = self.pair()
        new_client.settimeout(1); new_server.settimeout(1)
        new_key = uuid.uuid4().hex
        host.attach(new_key, new_server, start=False)
        peer.send({'kind': 'reset', 'epoch': epoch})
        peer.send({'kind': 'data', 'id': new_key,
                   'data': base64.b64encode(b'fresh-stream').decode()})
        self.assertEqual(exact(new_client, 12), b'fresh-stream')
        peer.send({'kind': 'reset', 'epoch': uuid.uuid4().hex})
        self.assertEqual(new_client.recv(1), b'')

    def test_reset_is_guest_to_host_only_with_exact_schema(self):
        left, _ = self.pair()
        epoch = uuid.uuid4().hex
        guest = bridge.HttpRelay(bridge.socket_wire(left), guest=True)
        with self.assertRaisesRegex(ValueError, 'RESET_REFUSED'):
            guest.dispatch({'kind': 'reset', 'epoch': epoch})
        host = bridge.HttpRelay(bridge.socket_wire(left))
        for invalid in ({'kind': 'reset', 'epoch': ''},
                        {'kind': 'reset', 'epoch': epoch, 'port': 22},
                        {'kind': 'reset', 'epoch': 'A' * 32}):
            with self.assertRaisesRegex(ValueError, 'RESET_REFUSED'):
                host.dispatch(invalid)

    def test_vm_channel_eof_wakes_pending_control(self):
        left, right = self.pair()
        control = bridge.HostControl(bridge.socket_wire(left))
        event = threading.Event()
        control.events[uuid.uuid4().hex] = event
        bridge.close_socket(right)
        control.read()
        self.assertTrue(event.is_set())


if __name__ == '__main__':
    unittest.main()
