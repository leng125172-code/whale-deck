"""Private QA transport for an owned KVM guest with no virtual network card.

HTTP bytes go only to the guest's fixed loopback panel/identity ports. Native
checks use the same fixed verbs as the existing forced-SSH QA helper. This is
test infrastructure, not a WhaleDeck Agent or an application endpoint.
"""
from pathlib import Path
import base64
import hashlib
import http.client
import json
import os
import re
import socket
import subprocess
import sys
import tempfile
import threading
import time
import uuid

CHUNK = 32768
MAX_CONTROL = 2 * 1024**2
MAX_FRAME = 3 * 1024**2
PORTS = {8080, 8081}
VERBS = {'bridge-readiness', 'bridge-reboot', 'bridge-shutdown', 'website-retiring', 'website-deleted', 'website-setup', 'website-content',
         'website-published', 'website-unpublished', 'website-republished', 'website-postboot', 'website-examples',
         'finish', 'purchase-inspect', 'purchase-write', 'purchase-business', 'purchase-failure',
         'purchase-reboot', 'purchase-ready', 'purchase-resources-before', 'purchase-resources-after'}


class Wire:
    def __init__(self, reader, writer):
        self.reader, self.writer = reader, writer
        self.lock = threading.Lock()

    def send(self, value):
        raw = json.dumps(value, separators=(',', ':')).encode() + b'\n'
        if len(raw) > MAX_FRAME:
            raise ValueError('QA_FRAME_TOO_LARGE')
        with self.lock:
            view = memoryview(raw)
            while view:
                count = self.writer(view)
                if count <= 0:
                    raise EOFError('QA_CHANNEL_CLOSED')
                view = view[count:]

    def messages(self):
        pending = b''
        while True:
            chunk = self.reader(65536)
            if not chunk:
                raise EOFError('QA_CHANNEL_CLOSED')
            pending += chunk
            while b'\n' in pending:
                raw, pending = pending.split(b'\n', 1)
                if len(raw) > MAX_FRAME:
                    raise ValueError('QA_FRAME_TOO_LARGE')
                message = json.loads(raw)
                if not isinstance(message, dict):
                    raise ValueError('QA_FRAME_INVALID')
                yield message
            if len(pending) > MAX_FRAME:
                raise ValueError('QA_FRAME_TOO_LARGE')


def identifier(message):
    value = message.get('id')
    if not isinstance(value, str) or not re.fullmatch('[a-f0-9]{32}', value):
        raise ValueError('QA_CHANNEL_ID_INVALID')
    return value


def decode(message, maximum=CHUNK):
    value = base64.b64decode(message['data'], validate=True)
    if len(value) > maximum:
        raise ValueError('QA_PAYLOAD_TOO_LARGE')
    return value


def close_socket(connection):
    try:
        connection.shutdown(socket.SHUT_RDWR)
    except OSError:
        pass
    connection.close()


class HttpRelay:
    def __init__(self, wire, guest=False, connector=None):
        self.wire, self.guest = wire, guest
        self.connector = connector or (lambda port: socket.create_connection(('127.0.0.1', port), timeout=5))
        self.clients = {}
        self.lock = threading.Lock()
        self.epoch = None

    def pump(self, key, connection):
        try:
            while True:
                try:
                    chunk = connection.recv(CHUNK)
                except socket.timeout:
                    continue
                if not chunk:
                    break
                self.wire.send({'kind': 'data', 'id': key, 'data': base64.b64encode(chunk).decode()})
        except (OSError, EOFError):
            pass
        finally:
            self.close(key, notify=True)

    def attach(self, key, connection, start=True):
        with self.lock:
            if len(self.clients) >= 32 or key in self.clients:
                close_socket(connection)
                raise ValueError('QA_CHANNEL_BUSY')
            connection.settimeout(10)
            self.clients[key] = connection
        if start:
            threading.Thread(target=self.pump, args=(key, connection), daemon=True).start()

    def accept(self, connection, port):
        key = uuid.uuid4().hex
        try:
            self.attach(key, connection, start=False)
            self.wire.send({'kind': 'open', 'id': key, 'port': port})
            threading.Thread(target=self.pump, args=(key, connection), daemon=True).start()
        except (OSError, EOFError, ValueError):
            self.close(key)

    def close(self, key, notify=False):
        with self.lock:
            connection = self.clients.pop(key, None)
        if connection is not None:
            close_socket(connection)
            if notify:
                try:
                    self.wire.send({'kind': 'close', 'id': key})
                except (OSError, EOFError):
                    pass

    def dispatch(self, message):
        if message.get('kind') == 'reset':
            epoch = message.get('epoch')
            if (self.guest or set(message) != {'kind', 'epoch'} or not isinstance(epoch, str)
                    or not re.fullmatch('[a-f0-9]{32}', epoch)):
                raise ValueError('QA_RESET_REFUSED')
            with self.lock:
                if epoch == self.epoch:
                    return
                self.epoch = epoch
                old = list(self.clients.values())
                self.clients.clear()
            for connection in old:
                close_socket(connection)
            return
        key = identifier(message)
        kind = message.get('kind')
        if kind == 'open' and self.guest:
            port = message.get('port')
            if type(port) is not int or port not in PORTS or set(message) != {'kind', 'id', 'port'}:
                raise ValueError('QA_TARGET_REFUSED')
            try:
                self.attach(key, self.connector(port))
            except (OSError, ValueError):
                self.wire.send({'kind': 'close', 'id': key})
        elif kind == 'data':
            if set(message) != {'kind', 'id', 'data'}:
                raise ValueError('QA_FRAME_INVALID')
            data = decode(message)
            with self.lock:
                connection = self.clients.get(key)
            if connection is not None:
                try:
                    connection.sendall(data)
                except OSError:
                    self.close(key, notify=True)
        elif kind == 'close' and set(message) == {'kind', 'id'}:
            self.close(key)
        else:
            raise ValueError('QA_FRAME_INVALID')

    def run(self):
        try:
            for message in self.wire.messages():
                self.dispatch(message)
        finally:
            for key in list(self.clients):
                self.close(key)


def native_check(verb):
    if verb not in VERBS:
        return {'ok': False, 'code': 64, 'data': ''}
    if verb in {'bridge-readiness', 'bridge-reboot', 'bridge-shutdown'}:
        assert os.geteuid() == 0 and subprocess.check_output(['systemd-detect-virt', '--vm']).strip() == b'kvm'
        assert not subprocess.check_output(['ip', 'route', 'show', 'default']).strip()
        assert not any((entry / 'device').exists() for entry in Path('/sys/class/net').iterdir())
        value = {'physicalNicCount': 0, 'defaultRoutesEmpty': True,
                 'bootId': Path('/proc/sys/kernel/random/boot_id').read_text().strip()}
        if verb in {'bridge-reboot', 'bridge-shutdown'}:
            subprocess.run(['systemctl', '--no-block', 'reboot' if verb == 'bridge-reboot' else 'poweroff'], check=True)
            value['ownedGuestLifecycleRequested'] = verb
        else:
            value['httpStatuses'] = {}
            for port, path in [(8080, '/health/live'), (8081, '/')]:
                connection = http.client.HTTPConnection('127.0.0.1', port, timeout=5)
                try:
                    connection.request('GET', path)
                    response = connection.getresponse()
                    response.read(65536)
                    value['httpStatuses'][str(port)] = response.status
                finally:
                    connection.close()
            baseline = Path('/var/lib/whaledeck-qa-offline/bridge-policy-baseline.json')
            if baseline.exists():
                expected = json.loads(baseline.read_bytes())
                actual = {name: hashlib.sha256(Path(name).read_bytes()).hexdigest() for name in expected}
                assert expected == actual
                value['productPoliciesUnchanged'] = True
        return {'ok': True, 'code': 0, 'data': base64.b64encode(json.dumps(value).encode()).decode()}
    with tempfile.TemporaryFile() as output:
        result = subprocess.run(['/usr/local/libexec/wd-tavern-proof-helper', verb],
                                stdout=output, stderr=subprocess.DEVNULL, timeout=100)
        if output.tell() > MAX_CONTROL:
            raise ValueError('QA_NATIVE_OUTPUT_TOO_LARGE')
        output.seek(0)
        return {'ok': result.returncode == 0, 'code': result.returncode,
                'data': base64.b64encode(output.read()).decode()}


def guest_control(wire, execute=native_check):
    for message in wire.messages():
        key = identifier(message)
        if set(message) != {'kind', 'id', 'verb'} or message.get('kind') != 'call':
            raise ValueError('QA_CONTROL_INVALID')
        verb = message.get('verb')
        try:
            result = execute(verb) if isinstance(verb, str) and verb in VERBS else {'ok': False, 'code': 64, 'data': ''}
        except (OSError, subprocess.TimeoutExpired, ValueError):
            result = {'ok': False, 'code': 70, 'data': ''}
        wire.send({'kind': 'result', 'id': key, **result})


class HostControl:
    def __init__(self, wire):
        self.wire = wire
        self.lock = threading.Lock()
        self.results = {}
        self.events = {}

    def read(self):
        try:
            for value in self.wire.messages():
                key = identifier(value)
                if set(value) != {'kind', 'id', 'ok', 'code', 'data'} or value['kind'] != 'result':
                    raise ValueError('QA_CONTROL_INVALID')
                decode(value, MAX_CONTROL)
                with self.lock:
                    if key in self.events:
                        self.results[key] = value
                        self.events[key].set()
        except EOFError:
            pass
        finally:
            with self.lock:
                for event in self.events.values():
                    event.set()

    def serve(self, client):
        try:
            packet = client.makefile('rb').readline(128)
            value = json.loads(packet)
            if not isinstance(value, dict) or set(value) != {'verb'} or not isinstance(value['verb'], str) or value['verb'] not in VERBS:
                raise ValueError('QA_CONTROL_REFUSED')
            key = uuid.uuid4().hex
            event = threading.Event()
            with self.lock:
                if self.events:
                    raise ValueError('QA_CONTROL_BUSY')
                self.events[key] = event
            try:
                self.wire.send({'kind': 'call', 'id': key, 'verb': value['verb']})
                if not event.wait(115):
                    raise TimeoutError('QA_CONTROL_TIMEOUT')
                with self.lock:
                    result = self.results.pop(key, None)
                if result is None:
                    raise EOFError('QA_CONTROL_CLOSED')
                client.sendall(json.dumps(result).encode() + b'\n')
            finally:
                with self.lock:
                    self.events.pop(key, None)
                    self.results.pop(key, None)
        except (OSError, ValueError, EOFError, TimeoutError):
            try:
                client.sendall(b'{"ok":false,"code":70,"data":""}\n')
            except OSError:
                pass
        finally:
            close_socket(client)


def socket_wire(connection):
    return Wire(connection.recv, connection.send)


def serve_listener(listener, callback):
    while True:
        connection, _ = listener.accept()
        threading.Thread(target=callback, args=(connection,), daemon=True).start()


def guest_main():
    assert os.geteuid() == 0
    assert subprocess.check_output(['systemd-detect-virt', '--vm']).strip() == b'kvm'
    assert not subprocess.check_output(['ip', 'route', 'show', 'default']).strip()
    assert not any((entry / 'device').exists() for entry in Path('/sys/class/net').iterdir())
    descriptors = [os.open('/dev/virtio-ports/' + name, os.O_RDWR | os.O_NOCTTY)
                   for name in ['wd-qa-http', 'wd-qa-control']]
    wires = [Wire(lambda size, fd=fd: os.read(fd, size), lambda data, fd=fd: os.write(fd, data)) for fd in descriptors]
    wires[0].send({'kind': 'reset', 'epoch': uuid.uuid4().hex})
    threading.Thread(target=guest_control, args=(wires[1],), daemon=True).start()
    HttpRelay(wires[0], guest=True).run()


def host_main(lab):
    os.chdir(lab)
    channels = []
    for name in ['http.serial.sock', 'control.serial.sock']:
        deadline = time.monotonic() + 60
        while True:
            connection = socket.socket(socket.AF_UNIX)
            try:
                connection.connect(name)
                channels.append(connection)
                break
            except OSError:
                connection.close()
                if time.monotonic() >= deadline:
                    raise TimeoutError('QA_SERIAL_NOT_READY')
                time.sleep(.1)
    relay = HttpRelay(socket_wire(channels[0]))
    control = HostControl(socket_wire(channels[1]))
    threading.Thread(target=control.read, daemon=True).start()
    listeners = []
    for local, target in [(29680, 8080), (29681, 8081)]:
        listener = socket.socket()
        listener.bind(('127.0.0.1', local))
        listener.listen(32)
        listeners.append(listener)
        threading.Thread(target=serve_listener, args=(listener, lambda c, port=target: relay.accept(c, port)), daemon=True).start()
    path = Path('control-client.sock')
    assert not path.exists()
    listener = socket.socket(socket.AF_UNIX)
    listener.bind(str(path))
    os.chmod(path, 0o600)
    listener.listen(2)
    threading.Thread(target=serve_listener, args=(listener, control.serve), daemon=True).start()
    print('QA_OFFLINE_SERIAL_BRIDGE_READY', flush=True)
    relay.run()


def control_main(lab, verb):
    if verb not in VERBS:
        raise ValueError('QA_CONTROL_REFUSED')
    descriptor = os.open(lab, os.O_RDONLY | os.O_DIRECTORY)
    try:
        with socket.socket(socket.AF_UNIX) as client:
            client.settimeout(120)
            client.connect('/proc/self/fd/' + str(descriptor) + '/control-client.sock')
            client.sendall(json.dumps({'verb': verb}).encode() + b'\n')
            result = json.loads(client.makefile('rb').readline(MAX_FRAME + 1))
            output = decode(result, MAX_CONTROL)
            if result.get('ok') is not True or result.get('code') != 0:
                raise ValueError('QA_NATIVE_REFUSED')
            sys.stdout.buffer.write(output)
    finally:
        os.close(descriptor)


if __name__ == '__main__':
    try:
        if sys.argv[1:] == ['guest']:
            guest_main()
        elif len(sys.argv) == 3 and sys.argv[1] == 'host':
            host_main(sys.argv[2])
        elif len(sys.argv) == 4 and sys.argv[1] == 'control':
            control_main(sys.argv[2], sys.argv[3])
        else:
            raise ValueError('QA_ARGUMENTS_REFUSED')
    except EOFError:
        if len(sys.argv) == 3 and sys.argv[1] == 'host':
            print('QA_OFFLINE_SERIAL_VM_CLOSED', flush=True)
        else:
            print('QA_OFFLINE_BRIDGE_FAILED=EOFError', file=sys.stderr, flush=True)
            sys.exit(1)
    except (OSError, ValueError, TimeoutError, AssertionError) as error:
        print('QA_OFFLINE_BRIDGE_FAILED=' + type(error).__name__, file=sys.stderr, flush=True)
        sys.exit(1)
