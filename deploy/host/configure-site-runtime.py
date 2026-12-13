#!/usr/bin/env python3
"""Explicit Root installation policy; never called by an HTTP request.

Only absent/disabled registrations may be initialized. An enabled registration
is preserved byte-for-byte or rejected, never replaced with a new operation.
No pull, service restart, port opening, runtime adoption or content change.
"""
import argparse
import ctypes
import fcntl
import grp
import importlib.util
import ipaddress
import json
import os
from pathlib import Path
import platform
import pwd
import re
import stat
import subprocess
import sys
import uuid

sys.dont_write_bytecode = True

DIRECTORY = Path('/etc/whaledeck')
STATE = Path('/var/lib/whaledeck-agent/sites')
FIELDS = {'schemaVersion', 'enabled', 'resourceId', 'imageId', 'runtimeUser', 'operationId', 'allocation', 'protectedListeners'}
LIMIT = 65536
OPEN = os.O_RDONLY | os.O_NOFOLLOW | os.O_CLOEXEC | os.O_NONBLOCK


class Rejected(ValueError):
    pass


def unique(pairs):
    result = {}
    for key, value in pairs:
        if key in result: raise Rejected('WEBSITE_INSTALL_DUPLICATE_FIELD')
        result[key] = value
    return result


def directory(path):
    # Reject aliases in every component, including a symlinked parent.
    if not path.is_absolute() or path != Path(os.path.normpath(path)):
        raise Rejected('WEBSITE_INSTALL_PATH_INVALID')
    fd = os.open('/', OPEN | os.O_DIRECTORY)
    try:
        for part in path.parts[1:]:
            child = os.open(part, OPEN | os.O_DIRECTORY, dir_fd=fd); os.close(fd); fd = child
        return fd
    except BaseException:
        os.close(fd); raise


def read(parent, name, *, owners=(0,), modes=(0o600, 0o640, 0o644), missing=False, limit=LIMIT):
    try: fd = os.open(name, OPEN, dir_fd=parent)
    except FileNotFoundError:
        if missing: return None
        raise
    try:
        before = os.fstat(fd)
        if not stat.S_ISREG(before.st_mode) or before.st_uid not in owners or before.st_nlink != 1 or stat.S_IMODE(before.st_mode) not in modes or not 0 < before.st_size <= limit:
            raise Rejected('WEBSITE_INSTALL_METADATA_UNSAFE')
        raw = os.read(fd, limit + 1); after = os.fstat(fd)
        if len(raw) != before.st_size or identity(before) != identity(after): raise Rejected('WEBSITE_INSTALL_METADATA_CHANGED')
        return raw, before
    finally: os.close(fd)


def identity(info):
    return info.st_dev, info.st_ino, info.st_uid, info.st_gid, info.st_mode, info.st_nlink, info.st_size, info.st_mtime_ns, info.st_ctime_ns


def listeners(value):
    if type(value) is not list or not 1 <= len(value) <= 128: raise Rejected('WEBSITE_INSTALL_ALLOCATION_INVALID')
    result = []
    for item in value:
        if type(item) is not dict or set(item) != {'address', 'port'} or type(item['port']) is not int or not 1 <= item['port'] <= 65535 or type(item['address']) is not str or '%' in item['address']:
            raise Rejected('WEBSITE_INSTALL_ALLOCATION_INVALID')
        address = ipaddress.ip_address(item['address'])
        if address.version == 6 and address.ipv4_mapped or address.is_multicast or address.version == 4 and str(address) != item['address']:
            raise Rejected('WEBSITE_INSTALL_ALLOCATION_INVALID')
        result.append({'address': str(address), 'port': item['port']})
    for index, item in enumerate(result):
        address = ipaddress.ip_address(item['address'])
        for other in result[:index]:
            peer = ipaddress.ip_address(other['address'])
            if item['port'] == other['port'] and address.version == peer.version and (address == peer or address.is_unspecified or peer.is_unspecified):
                raise Rejected('WEBSITE_INSTALL_ALLOCATION_OVERLAP')
    return sorted(result, key=lambda value: (ipaddress.ip_address(value['address']).version, int(ipaddress.ip_address(value['address'])), value['port']))


def local_addresses():
    # Linux getifaddrs includes secondary addresses; no fixed interface names or IPs.
    class Address(ctypes.Structure):
        pass
    Address._fields_ = [('next', ctypes.POINTER(Address)), ('name', ctypes.c_void_p), ('flags', ctypes.c_uint), ('address', ctypes.c_void_p), ('netmask', ctypes.c_void_p), ('union', ctypes.c_void_p), ('data', ctypes.c_void_p)]
    libc = ctypes.CDLL(None, use_errno=True); first = ctypes.POINTER(Address)()
    libc.getifaddrs.argtypes = [ctypes.POINTER(ctypes.POINTER(Address))]; libc.getifaddrs.restype = ctypes.c_int
    libc.freeifaddrs.argtypes = [ctypes.POINTER(Address)]; libc.freeifaddrs.restype = None
    if libc.getifaddrs(ctypes.byref(first)) != 0: raise Rejected('WEBSITE_INSTALL_LOCAL_ADDRESSES_UNAVAILABLE')
    result = set(); current = first; count = 0
    try:
        while current:
            count += 1
            if count > 4096: raise Rejected('WEBSITE_INSTALL_LOCAL_ADDRESS_LIMIT')
            address = current.contents.address
            if address:
                family = ctypes.c_ushort.from_address(address).value
                if family in (2, 10): result.add(ipaddress.ip_address(ctypes.string_at(address + (4 if family == 2 else 8), 4 if family == 2 else 16)))
            current = current.contents.next
        return result
    finally: libc.freeifaddrs(first)


def occupied_ports():
    ports = set()
    for name in ('tcp', 'tcp6'):
        path = Path('/proc/net') / name
        if not path.exists() and name == 'tcp6': continue
        with path.open('rb') as stream: raw = stream.read(4 * 1024**2 + 1)
        if len(raw) > 4 * 1024**2: raise Rejected('WEBSITE_INSTALL_SOCKET_LIMIT')
        for line in raw.decode('ascii').splitlines()[1:]:
            fields = line.split()
            if len(fields) < 4: raise Rejected('WEBSITE_INSTALL_SOCKETS_INVALID')
            if fields[3] == '0A':
                port = int(fields[1].rsplit(':', 1)[1], 16)
                if not 1 <= port <= 65535: raise Rejected('WEBSITE_INSTALL_SOCKETS_INVALID')
                ports.add(port)
    return ports


def mandatory_ports(profile):
    module_path = Path(__file__).resolve().parent.parent / 'install/instance-addresses.py'
    spec = importlib.util.spec_from_file_location('website_install_addresses', module_path)
    module = importlib.util.module_from_spec(spec); spec.loader.exec_module(module)
    value = module.profile_from_json(profile)
    ports = {22, 80, 443, 8082, 18080, 18081}
    for field in ('internalPanelOrigin', 'externalPanelOrigin', 'internalAuthority', 'externalAuthority'):
        address = module.address_uri(value[field], '/application/o/whaledeck-' + ('internal' if field.startswith('internal') else 'external') + '/' if field.endswith('Authority') else '')
        ports.add(address.port or (443 if address.scheme == 'https' else 80))
    return ports


def image_identity(reference):
    native = re.fullmatch(r'whaledeck-release/site_runtime_image:([a-f0-9]{64})', reference)
    if not native and not re.fullmatch(r'nginx:[A-Za-z0-9._-]+@sha256:[a-f0-9]{64}', reference): raise Rejected('WEBSITE_INSTALL_IMAGE_REFERENCE_INVALID')
    template = '{"id":{{json .Id}},"os":{{json .Os}},"architecture":{{json .Architecture}},"labels":{{json .Config.Labels}}}'
    process = subprocess.run(['/usr/bin/docker', 'image', 'inspect', '--format', template, reference], capture_output=True, timeout=20, check=False)
    architecture = {'x86_64': 'amd64', 'aarch64': 'arm64'}.get(platform.machine())
    if process.returncode or len(process.stdout) > LIMIT or architecture is None: raise Rejected('WEBSITE_INSTALL_IMAGE_UNAVAILABLE')
    value = json.loads(process.stdout, object_pairs_hook=unique)
    if type(value) is not dict or set(value) != {'id','os','architecture','labels'} or not re.fullmatch(r'sha256:[a-f0-9]{64}', value['id']) or value['os'] != 'linux' or value['architecture'] != architecture or native and value['id'] != 'sha256:' + native[1]:
        raise Rejected('WEBSITE_INSTALL_IMAGE_IDENTITY_INVALID')
    labels = {} if value['labels'] is None else value['labels']
    if type(labels) is not dict or any(key.startswith('com.docker.compose.') for key in labels) or labels.get('org.opencontainers.image.source') == 'https://github.com/leng125172-code/whale-deck':
        raise Rejected('WEBSITE_INSTALL_APPLICATION_IMAGE_REFUSED')
    return value['id']


def write(parent, name, payload, previous, uid, gid, mode, *, limit=LIMIT):
    temporary = '.site-runtime-' + uuid.uuid4().hex
    fd = os.open(temporary, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW | os.O_CLOEXEC, 0o600, dir_fd=parent)
    try:
        with os.fdopen(fd, 'wb') as output:
            output.write(payload); output.flush(); os.fchown(output.fileno(), uid, gid); os.fchmod(output.fileno(), mode); os.fsync(output.fileno())
        current = read(parent, name, owners=(uid,), modes=(mode, 0o600, 0o640, 0o644), missing=True, limit=limit)
        if (previous is None) != (current is None) or previous and (previous[0] != current[0] or identity(previous[1]) != identity(current[1])):
            raise Rejected('WEBSITE_INSTALL_METADATA_CHANGED')
        os.replace(temporary, name, src_dir_fd=parent, dst_dir_fd=parent); os.fsync(parent)
    finally:
        try: os.unlink(temporary, dir_fd=parent)
        except FileNotFoundError: pass


def preflight(allocation_json, image_reference, address_profile):
    if not 0 < len(allocation_json.encode()) <= 16384: raise Rejected('WEBSITE_INSTALL_ALLOCATION_INVALID')
    allocation = listeners(json.loads(allocation_json, object_pairs_hook=unique))
    local = local_addresses()
    if any(not (ipaddress.ip_address(item['address']).is_unspecified or ipaddress.ip_address(item['address']).is_loopback or ipaddress.ip_address(item['address']) in local) for item in allocation):
        raise Rejected('WEBSITE_INSTALL_ADDRESS_NOT_LOCAL')
    ports = mandatory_ports(address_profile)
    if any(item['port'] in ports for item in allocation): raise Rejected('WEBSITE_INSTALL_PROTECTED_LISTENER')
    image = image_identity(image_reference)
    return allocation, ports, image


def configure(allocation_json, image_reference, address_profile):
    if os.geteuid() != 0: raise Rejected('WEBSITE_INSTALL_ROOT_REQUIRED')
    allocation, ports, image = preflight(allocation_json, image_reference, address_profile)
    account = pwd.getpwnam('whaledeck-agent'); service_gid = grp.getgrnam('whaledeck').gr_gid
    if not 0 < account.pw_uid < 2**31 or not 0 < service_gid < 2**31 or account.pw_gid != service_gid: raise Rejected('WEBSITE_INSTALL_ACCOUNT_INVALID')
    state = directory(STATE)
    try:
        info = os.fstat(state)
        if (info.st_uid, info.st_gid, stat.S_IMODE(info.st_mode)) != (account.pw_uid, service_gid, 0o700): raise Rejected('WEBSITE_INSTALL_STATE_INVALID')
    finally: os.close(state)
    parent = directory(DIRECTORY); lock = None
    try:
        info = os.fstat(parent)
        if info.st_uid != 0 or info.st_gid != service_gid or info.st_mode & 0o022 or info.st_mode & 0o050 != 0o050: raise Rejected('WEBSITE_INSTALL_DIRECTORY_UNSAFE')
        lock = os.open('.site-runtime.lock', os.O_RDWR | os.O_CREAT | os.O_NOFOLLOW | os.O_CLOEXEC | os.O_NONBLOCK, 0o600, dir_fd=parent)
        info = os.fstat(lock)
        if not stat.S_ISREG(info.st_mode) or info.st_uid != 0 or info.st_nlink != 1 or stat.S_IMODE(info.st_mode) != 0o600: raise Rejected('WEBSITE_INSTALL_LOCK_UNSAFE')
        fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        resources = read(parent, 'resources.json'); values = json.loads(resources[0], object_pairs_hook=unique)
        if type(values) is not list or not 1 <= len(values) <= 128: raise Rejected('WEBSITE_INSTALL_RESOURCE_INVALID')
        if any(type(item) is not dict or type(item.get('id')) is not str for item in values) or len({item['id'] for item in values}) != len(values): raise Rejected('WEBSITE_INSTALL_RESOURCE_INVALID')
        matching = [item for item in values if item.get('id') == 'whaledeck.sites']
        if len(matching) != 1 or matching[0].get('type') != 'SiteHost' or matching[0].get('protectionLevel') != 'ControlPlane' or matching[0].get('path') != str(STATE) or not {'site-publish', 'site-runtime-create'} <= set(matching[0].get('allowedActions', [])):
            raise Rejected('WEBSITE_INSTALL_RESOURCE_INVALID')
        previous = read(parent, 'site-runtime.json', missing=True)
        if previous:
            value = json.loads(previous[0], object_pairs_hook=unique)
            if type(value) is dict and set(value) == {'schemaVersion', 'enabled'} and type(value['schemaVersion']) is int and value['schemaVersion'] == 1 and value['enabled'] is False: pass
            elif type(value) is dict and set(value) == FIELDS and type(value['schemaVersion']) is int and value['schemaVersion'] == 1 and value['enabled'] is True:
                old_protected = listeners(value['protectedListeners'])
                protected_ports = {item['port'] for item in old_protected if item['address'] == '::'}
                if value['resourceId'] != 'whaledeck.sites' or value['imageId'] != image or value['runtimeUser'] != f'{account.pw_uid}:{service_gid}' or not re.fullmatch('[a-f0-9]{32}', value['operationId']) or int(value['operationId'], 16) == 0 or listeners(value['allocation']) != allocation or not ports <= protected_ports:
                    raise Rejected('WEBSITE_INSTALL_EXISTING_POLICY_MISMATCH')
                for item in allocation:
                    address = ipaddress.ip_address(item['address'])
                    for other in old_protected:
                        peer = ipaddress.ip_address(other['address'])
                        if item['port'] == other['port'] and (peer == ipaddress.ip_address('::') or address.version == peer.version and (address == peer or address.is_unspecified or peer.is_unspecified)):
                            raise Rejected('WEBSITE_INSTALL_PROTECTED_LISTENER')
                return False
            else: raise Rejected('WEBSITE_INSTALL_EXISTING_POLICY_INVALID')
        ports |= occupied_ports()
        if len(ports) > 128 or any(item['port'] in ports for item in allocation): raise Rejected('WEBSITE_INSTALL_PROTECTED_LISTENER')
        value = {'schemaVersion': 1, 'enabled': True, 'resourceId': 'whaledeck.sites', 'imageId': image, 'runtimeUser': f'{account.pw_uid}:{service_gid}', 'operationId': uuid.uuid4().hex,
                 'allocation': allocation, 'protectedListeners': [{'address': '::', 'port': port} for port in sorted(ports)]}
        if read(parent, 'resources.json')[0] != resources[0]: raise Rejected('WEBSITE_INSTALL_METADATA_CHANGED')
        write(parent, 'site-runtime.json', (json.dumps(value, separators=(',', ':')) + '\n').encode(), previous, 0, service_gid, 0o640)
        return True
    finally:
        if lock is not None: os.close(lock)
        os.close(parent)


def registered_source():
    path = Path(__file__).resolve().parent / 'whaledeck-repository-paths.py'
    spec = importlib.util.spec_from_file_location('website_install_repositories', path)
    module = importlib.util.module_from_spec(spec); spec.loader.exec_module(module)
    return Path(module.load()['sourceRepository'])


def enable_api():
    """Explicit one-way flag change, after registration; every other byte stays.

    The installer restarts services later through its normal path. A crash
    between policy and flag leaves registration unavailable or disabled, never
    authorizes a publication or resets its operation. Reapply resumes the pair.
    """
    if os.geteuid() != 0: raise Rejected('WEBSITE_INSTALL_ROOT_REQUIRED')
    parent = directory(DIRECTORY); source = None
    try:
        info = os.fstat(parent)
        if info.st_uid != 0 or info.st_mode & 0o022: raise Rejected('WEBSITE_INSTALL_DIRECTORY_UNSAFE')
        profile = read(parent, 'site-runtime.json'); value = json.loads(profile[0], object_pairs_hook=unique)
        if type(value) is not dict or set(value) != FIELDS or type(value['schemaVersion']) is not int or value['schemaVersion'] != 1 or value['enabled'] is not True:
            raise Rejected('WEBSITE_INSTALL_REGISTRATION_REQUIRED')
        source = directory(registered_source()); owner = os.fstat(source).st_uid
        previous = read(source, '.env', owners=(0, owner), modes=(0o600,), limit=1024**2)
        lines = previous[0].splitlines(keepends=True)
        indices = [index for index, line in enumerate(lines) if re.match(rb'^[ \t]*(?:export[ \t]+)?WHALEDECK_WEBSITES_ENABLED[ \t]*=', line)]
        if len(indices) > 1: raise Rejected('WEBSITE_INSTALL_FLAG_DUPLICATE')
        if indices:
            index = indices[0]; line = lines[index]; raw = line.split(b'=', 1)[1].strip()
            matched = re.fullmatch(rb'''(["']?)(true|false)\1(?:[ \t]*(?:\#.*)?)?''', raw)
            if not matched: raise Rejected('WEBSITE_INSTALL_FLAG_INVALID')
            if matched[2] == b'true': return False
            ending = b'\r\n' if line.endswith(b'\r\n') else b'\n' if line.endswith(b'\n') else b''
            lines[index] = b'WHALEDECK_WEBSITES_ENABLED=true' + ending
            payload = b''.join(lines)
        else:
            payload = previous[0] + (b'' if previous[0].endswith(b'\n') else b'\n') + b'WHALEDECK_WEBSITES_ENABLED=true\n'
        if read(parent, 'site-runtime.json')[0] != profile[0]: raise Rejected('WEBSITE_INSTALL_METADATA_CHANGED')
        write(source, '.env', payload, previous, previous[1].st_uid, previous[1].st_gid, 0o600, limit=1024**2)
        return True
    finally:
        if source is not None: os.close(source)
        os.close(parent)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    operations = parser.add_subparsers(dest='operation', required=True)
    operations.add_parser('register').add_argument('--image-reference', required=True)
    operations.add_parser('preflight').add_argument('--image-reference', required=True)
    operations.add_parser('enable-api')
    args = parser.parse_args()
    try:
        if args.operation == 'preflight':
            preflight(os.environ.get('WHALEDECK_SITE_ALLOCATION_JSON', ''), args.image_reference, os.environ.get('WHALEDECK_INSTANCE_ADDRESS_PROFILE', ''))
            print('Read-only website inputs and local image verified; no installation files changed.')
        elif args.operation == 'register':
            configure(os.environ.get('WHALEDECK_SITE_ALLOCATION_JSON', ''), args.image_reference, os.environ.get('WHALEDECK_INSTANCE_ADDRESS_PROFILE', ''))
            print('Website policy registered; existing operation retained. Runtime readiness must be verified after service startup.')
        else:
            enable_api(); print('Website API/Worker flag explicitly enabled; other private settings retained. Services restart through normal installation.')
    except BaseException as error:
        code = str(error) if isinstance(error, Rejected) and re.fullmatch('WEBSITE_INSTALL_[A-Z_]+', str(error)) else 'WEBSITE_INSTALL_INPUT_OR_DEPENDENCY_INVALID'
        print('WEBSITE_RUNTIME_INSTALL_REJECTED: ' + code, file=sys.stderr); raise SystemExit(2) from None


if __name__ == '__main__': main()
