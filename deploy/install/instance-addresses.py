#!/usr/bin/env python3
"""Public instance addresses shared by bootstrap, provisioning and host setup.

Only whitelisted public settings are parsed from a private runtime file. Never
emit or execute credentials. Existing runtime addresses take
precedence; a new installation selects one host, with an optional second host.
"""
import argparse
import grp
import ipaddress
import json
import os
from pathlib import Path
import re
import shlex
import socket
import stat
import subprocess
import sys
from urllib.parse import urlsplit, urlunsplit


class AddressConfigurationError(ValueError):
    """Only fixed, source-controlled explanations may be shown by the CLI."""


ADDRESS_FIELDS = frozenset(('schemaVersion', 'internalPanelOrigin', 'externalPanelOrigin',
                            'internalAuthority', 'externalAuthority'))
ENV_FIELDS = frozenset(('WHALEDECK_PANEL_INTERNAL_ORIGIN', 'WHALEDECK_PANEL_EXTERNAL_ORIGIN',
                        'WHALEDECK_OIDC_INTERNAL_AUTHORITY', 'WHALEDECK_OIDC_EXTERNAL_AUTHORITY'))


def address_host(value):
    if not isinstance(value, str) or not 1 <= len(value) <= 253 or value != value.strip():
        raise AddressConfigurationError('Invalid instance host.')
    host = value[1:-1] if value.startswith('[') and value.endswith(']') else value
    if '%' in host or host.endswith('.'):
        raise AddressConfigurationError('Invalid instance host.')
    try:
        address = ipaddress.ip_address(host)
    except ValueError:
        if re.fullmatch(r'[0-9.]+', host) or any(not re.fullmatch(r'[a-zA-Z0-9](?:[a-zA-Z0-9-]{0,61}[a-zA-Z0-9])?', part) for part in host.split('.')):
            raise AddressConfigurationError('Invalid instance host.') from None
        return host.lower()
    if address.is_unspecified or address.is_multicast or (getattr(address, 'ipv4_mapped', None) and address.ipv4_mapped.is_unspecified):
        raise AddressConfigurationError('A concrete instance host is required.')
    return '[' + str(address) + ']' if address.version == 6 else str(address)


def address_uri(value, path=''):
    if (not isinstance(value, str) or not 1 <= len(value) <= 512 or '\\' in value
            or any(ord(char) < 33 or ord(char) > 126 for char in value)):
        raise AddressConfigurationError('Invalid public instance address.')
    parsed = urlsplit(value)
    if (parsed.scheme not in ('http', 'https') or not parsed.hostname or parsed.username is not None
            or parsed.password is not None or parsed.query or parsed.fragment or '?' in value or '#' in value
            or parsed.path != path or parsed.port == 0 or parsed.netloc.endswith(':')):
        raise AddressConfigurationError('Invalid public instance address.')
    address_host(parsed.hostname)
    return parsed


def profile_from_json(raw):
    if not isinstance(raw, str) or not 1 <= len(raw.encode()) <= 4096:
        raise AddressConfigurationError('A bounded instance address profile is required.')
    def unique(pairs):
        result = {}
        for key, value in pairs:
            if key in result:
                raise AddressConfigurationError('Duplicate instance address field.')
            result[key] = value
        return result
    value = json.loads(raw, object_pairs_hook=unique)
    if (not isinstance(value, dict) or set(value) != ADDRESS_FIELDS
            or type(value['schemaVersion']) is not int or value['schemaVersion'] != 1):
        raise AddressConfigurationError('Invalid instance address profile.')
    for name in ('internal', 'external'):
        address_uri(value[name + 'PanelOrigin'])
        address_uri(value[name + 'Authority'], '/application/o/whaledeck-' + name + '/')
    return value


def read_runtime_addresses(path):
    if path is None or not path.exists() and not path.is_symlink():
        return None
    descriptor = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK | os.O_CLOEXEC)
    try:
        before = os.fstat(descriptor)
        if (not stat.S_ISREG(before.st_mode) or before.st_nlink != 1 or before.st_mode & 0o077
                or before.st_uid not in (0, os.getuid(), path.parent.stat().st_uid) or before.st_size > 1048576):
            raise AddressConfigurationError('Runtime environment must be a private regular file.')
        raw = os.read(descriptor, 1048577)
        after = os.fstat(descriptor)
        if len(raw) > 1048576 or (before.st_size, before.st_mtime_ns) != (after.st_size, after.st_mtime_ns):
            raise AddressConfigurationError('Runtime environment changed during inspection.')
    finally:
        os.close(descriptor)
    values = {}
    for line in raw.decode('utf-8').splitlines():
        key = line.split('=', 1)[0]
        if key not in ENV_FIELDS:
            continue
        fields = shlex.split(line, comments=True)
        if len(fields) != 1 or key in values:
            raise AddressConfigurationError('Invalid or duplicated runtime address setting.')
        values[key] = fields[0].split('=', 1)[1]
    return values


def discover_install_host():
    # Netlink inspection only: neither command sends a packet or changes a NIC.
    result = subprocess.run(['ip', '-j', 'address', 'show', 'up'], capture_output=True, timeout=3, check=False)
    if result.returncode != 0 or len(result.stdout) > 131072:
        raise AddressConfigurationError('Specify --host for this installation.')
    addresses = set()
    for interface in json.loads(result.stdout):
        if interface['ifname'].startswith(('lo', 'docker', 'br-', 'veth', 'virbr', 'cni', 'tun', 'tap')):
            continue
        for item in interface.get('addr_info', []):
            if item.get('scope') != 'global':
                continue
            address = ipaddress.ip_address(item['local'])
            if not address.is_loopback and not address.is_link_local and not address.is_multicast and not address.is_unspecified:
                addresses.add(str(address))
    if len(addresses) == 1:
        return address_host(addresses.pop())
    route = subprocess.run(['ip', '-j', 'route', 'get', '192.0.2.1'], capture_output=True, timeout=3, check=False)
    if route.returncode == 0 and len(route.stdout) <= 131072:
        preferred = {item.get('prefsrc') for item in json.loads(route.stdout)} & addresses
        if len(preferred) == 1:
            return address_host(preferred.pop())
    raise AddressConfigurationError('No unique host address; specify --host, including for a guest without a network adapter.')


def resolve_profile(environment, runtime=None):
    existing = read_runtime_addresses(runtime)
    values = existing if existing is not None else environment
    internal = values.get('WHALEDECK_OIDC_INTERNAL_AUTHORITY', '')
    external = values.get('WHALEDECK_OIDC_EXTERNAL_AUTHORITY', '')
    selected = environment.get('WHALEDECK_INSTALL_HOST', '')
    secondary = environment.get('WHALEDECK_INSTALL_EXTERNAL_HOST', '')
    if internal or external:
        if not internal or not external:
            raise AddressConfigurationError('Both existing identity authorities are required.')
        for authority, name in ((internal, 'internal'), (external, 'external')):
            address_uri(authority, '/application/o/whaledeck-' + name + '/')
        origins = [values.get('WHALEDECK_PANEL_' + name.upper() + '_ORIGIN') or
                   'http://' + address_host(urlsplit(authority).hostname) + ':8080'
                   for name, authority in (('internal', internal), ('external', external))]
        for origin, chosen in zip(origins, (selected, secondary)):
            if chosen and address_host(chosen) != address_host(address_uri(origin).hostname):
                raise AddressConfigurationError('Existing addresses cannot be retargeted by an installation host flag.')
    else:
        if existing is not None:
            raise AddressConfigurationError('Existing runtime environment is missing identity addresses.')
        host = address_host(selected) if selected else discover_install_host()
        other = address_host(secondary) if secondary else host
        origins = ['http://' + host + ':8080', 'http://' + other + ':8080']
        internal = 'http://' + host + ':8081/application/o/whaledeck-internal/'
        external = 'http://' + other + ':8081/application/o/whaledeck-external/'
    return profile_from_json(json.dumps({'schemaVersion': 1, 'internalPanelOrigin': origins[0],
        'externalPanelOrigin': origins[1], 'internalAuthority': internal, 'externalAuthority': external}))


def public_environment(profile):
    hosts = {address_host(urlsplit(profile[name + 'PanelOrigin']).hostname) for name in ('internal', 'external')}
    hosts.update(('localhost', '127.0.0.1', '[::1]'))
    local_name = socket.gethostname()
    try:
        local_name = address_host(local_name)
        hosts.add(local_name)
        if '.' not in local_name and ':' not in local_name:
            hosts.add(local_name + '.local')
    except ValueError:
        pass
    identity = address_uri(profile['internalAuthority'], '/application/o/whaledeck-internal/')
    panel = address_uri(profile['internalPanelOrigin'])
    return {'WHALEDECK_INSTANCE_ADDRESS_PROFILE': json.dumps(profile, separators=(',', ':')),
            'WHALEDECK_PANEL_INTERNAL_ORIGIN': profile['internalPanelOrigin'],
            'WHALEDECK_PANEL_EXTERNAL_ORIGIN': profile['externalPanelOrigin'],
            'WHALEDECK_OIDC_INTERNAL_AUTHORITY': profile['internalAuthority'],
            'WHALEDECK_OIDC_EXTERNAL_AUTHORITY': profile['externalAuthority'],
            'WHALEDECK_ALLOWED_HOSTS': ';'.join(sorted(hosts)),
            'WHALEDECK_AUTHENTIK_URL': urlunsplit((identity.scheme, identity.netloc, '', '', '')),
            'WHALEDECK_GITLAB_URL': 'http://' + address_host(panel.hostname) + ':8082'}


def install_maintenance_settings(profile, directory=Path('/etc/whaledeck'), *, owner=0, service_gid):
    if os.geteuid() != owner:
        raise AddressConfigurationError('Instance settings installation requires the approved owner.')
    parent = os.open(directory, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW | os.O_CLOEXEC)
    temporary = None
    try:
        info = os.fstat(parent)
        if info.st_uid != owner or info.st_mode & 0o022:
            raise AddressConfigurationError('Unsafe instance settings directory.')
        payload = {'schemaVersion': 1, 'Maintenance': {'Oidc': {
            'InternalIssuer': profile['internalAuthority'], 'ExternalIssuer': profile['externalAuthority']}}}
        name = 'instance-addresses.json'
        try:
            current = os.open(name, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK | os.O_CLOEXEC, dir_fd=parent)
        except FileNotFoundError:
            current = None
        if current is not None:
            try:
                previous = os.fstat(current)
                if (not stat.S_ISREG(previous.st_mode) or previous.st_uid != owner or previous.st_nlink != 1
                        or previous.st_mode & 0o022 or previous.st_size > 4096):
                    raise AddressConfigurationError('Unsafe existing instance settings file.')
                old = json.loads(os.read(current, 4097))
                if set(old) != {'schemaVersion', 'Maintenance'} or type(old['schemaVersion']) is not int or old['schemaVersion'] != 1 or set(old['Maintenance']) != {'Oidc'} or set(old['Maintenance']['Oidc']) != {'InternalIssuer', 'ExternalIssuer'}:
                    raise AddressConfigurationError('Unrecognized instance settings require review.')
                address_uri(old['Maintenance']['Oidc']['InternalIssuer'], '/application/o/whaledeck-internal/')
                address_uri(old['Maintenance']['Oidc']['ExternalIssuer'], '/application/o/whaledeck-external/')
                if old == payload and stat.S_IMODE(previous.st_mode) == 0o640 and previous.st_gid == service_gid:
                    return False
            finally:
                os.close(current)
        temporary = '.instance-addresses-' + os.urandom(12).hex()
        fd = os.open(temporary, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o600, dir_fd=parent)
        with os.fdopen(fd, 'wb') as stream:
            stream.write((json.dumps(payload, indent=2) + '\n').encode())
            os.fchown(stream.fileno(), owner, service_gid)
            os.fchmod(stream.fileno(), 0o640)
            stream.flush()
            os.fsync(stream.fileno())
        os.replace(temporary, name, src_dir_fd=parent, dst_dir_fd=parent)
        temporary = None
        os.fsync(parent)
        return True
    finally:
        if temporary is not None:
            os.unlink(temporary, dir_fd=parent)
        os.close(parent)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('operation', choices=('environment', 'profile', 'provisioning-source', 'install-maintenance'))
    parser.add_argument('--runtime-env', type=Path)
    parser.add_argument('--script', type=Path)
    args = parser.parse_args()
    if args.operation == 'provisioning-source':
        source = Path(__file__).read_text()
        marker = '\nif __name__ == "__main__":\n'
        if source.count(marker) != 1 or args.script is None:
            raise AddressConfigurationError('Invalid provisioning source inputs.')
        print(source.split(marker)[0] + '\n' + args.script.read_text())
        return
    raw = os.environ.get('WHALEDECK_INSTANCE_ADDRESS_PROFILE')
    profile = profile_from_json(raw) if raw else resolve_profile(os.environ, args.runtime_env)
    for entry, key in (('internal', 'WHALEDECK_INSTALL_HOST'), ('external', 'WHALEDECK_INSTALL_EXTERNAL_HOST')):
        chosen = os.environ.get(key, '')
        if chosen and address_host(chosen) != address_host(address_uri(profile[entry + 'PanelOrigin']).hostname):
            raise AddressConfigurationError('Explicit host differs from the resolved instance profile.')
    if raw and read_runtime_addresses(args.runtime_env) is not None and profile != resolve_profile(os.environ, args.runtime_env):
        raise AddressConfigurationError('Resolved profile differs from existing runtime addresses.')
    if args.operation == 'install-maintenance':
        install_maintenance_settings(profile, service_gid=grp.getgrnam('whaledeck').gr_gid)
        return
    if args.operation == 'profile':
        print(json.dumps(profile, separators=(',', ':')))
    else:
        for key, value in public_environment(profile).items():
            print(key + '\t' + value)


if __name__ == "__main__":
    try:
        main()
    except Exception as error:
        reason = str(error) if isinstance(error, AddressConfigurationError) else type(error).__name__
        print('Instance address configuration failed: ' + reason +
              ' Existing credentials are preserved.', file=sys.stderr)
        raise SystemExit(1) from None
