#!/usr/bin/env python3
"""Fixed 7b1e13e5 bundled-template proof, root only inside a disposable QA VM."""
import importlib.util
import json
from pathlib import Path

SPEC = importlib.util.spec_from_file_location('portable_bundled_qa_base',
    Path(__file__).with_name('installed_portable_application_fixture.py'))
PORTABLE = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(PORTABLE)
PORTABLE.SOURCE = '7b1e13e51783cf7349ea14925c34ad80cf86a1af'
ORIGINAL_INSPECT = PORTABLE.inspect


def require_bundled_mount(value):
    mounts = value['Mounts']
    data = [mount for mount in mounts if mount['Destination'] == '/var/lib/purchase-list-generator']
    if (len(data) != 1 or data[0]['Type'] != 'volume' or data[0]['Name'] != PORTABLE.VOLUME or not data[0]['RW']
            or any(mount is not data[0] and (mount['Type'] != 'tmpfs' or mount['Destination'] != '/tmp') for mount in mounts)
            or len(mounts) > 2):
        raise ValueError('The bundled application has an unexpected data or host mount')
    host = value['HostConfig']
    if (not host['ReadonlyRootfs'] or host['CapDrop'] != ['ALL']
            or 'no-new-privileges:true' not in host['SecurityOpt'] or '/tmp' not in host['Tmpfs']
            or host['Memory'] != 384 * 1024**2 or host['NanoCpus'] != 1000000000 or host['PidsLimit'] != 64):
        raise ValueError('The bundled application resource or isolation settings differ')


def inspect():
    actual = ORIGINAL_INSPECT()
    value = json.loads(PORTABLE.run('/usr/bin/docker', 'inspect', PORTABLE.PROJECT))[0]
    require_bundled_mount(value)
    manifest = json.loads((PORTABLE.directory() / 'manifest.json').read_text())
    if (manifest.get('bundledApplicationId') != 'purchase-list-generator'
            or manifest.get('templateId') != 'bundled-purchase-list-generator'
            or manifest.get('templateVersion') != '1' or manifest.get('autoUpdate') is not False
            or manifest.get('displayName') != '普通主机页面安装验证'):
        raise ValueError('The initial installation did not use the fixed bundled template')
    return {**actual, 'bundledTemplateIdentityProven': True, 'automaticDataVolumeProven': True,
            'persistentDataMountProven': True, 'volume': PORTABLE.VOLUME,
            'displayNameFromManifest': manifest['displayName'], 'displayNamePersistedInManifest': True}


PORTABLE.require_data_mount = require_bundled_mount
PORTABLE.inspect = inspect

if __name__ == '__main__':
    try:
        PORTABLE.main()
    except ValueError:
        raise SystemExit('The fixed bundled application QA operation was refused.') from None
