#!/usr/bin/env python3
"""Build only the three reviewed sample trees. Export plain OCI archives without installing them."""
import argparse
from contextlib import contextmanager, nullcontext
from hashlib import file_digest, sha256
import re
from uuid import uuid4
import json
from pathlib import Path
import shutil
import subprocess
import tarfile
from tempfile import TemporaryDirectory

ROOT = Path(__file__).resolve().parent
TEMPLATES = json.loads((ROOT.parents[2] / 'src/WhaleDeck.Contracts/Applications/site-examples.json').read_text())
VUE = ROOT.parents[2] / 'web/node_modules/vue'
FILES = {'dotnet': ['Packing.csproj', 'Program.cs'], 'node': ['app.mjs'], 'python': ['app.py']}
VUE_ASSETS = {
    'dist/vue.runtime.esm-browser.prod.js': ('public/vue.js', '41cd1dce54e6396e7aa3fa8a4b60182f383ef73ae448d3f4a352522199dc4a44'),
    'LICENSE': ('vue.LICENSE', '1bb85cc9b13b81ef41c81c51866172fc345e0503c86726a6755b796590b70175')
}


def stage(name, context):
    sources = {filename: ROOT / name / filename for filename in ['Dockerfile', *FILES[name]]}
    for filename in ['index.html', 'app.css', 'app.js']:
        directory = name if name == 'node' and filename == 'app.js' else 'public'
        sources['public/' + filename] = ROOT / directory / filename
    if name == 'node':
        for origin, (target, digest) in VUE_ASSETS.items():
            if sha256((VUE / origin).read_bytes()).hexdigest() != digest:
                raise ValueError('Use the pinned Vue runtime and its license from the web lockfile.')
            sources[target] = VUE / origin
    (context / 'public').mkdir(parents=True)
    for target, original in sources.items():
        if original.is_symlink() or not original.is_file():
            raise ValueError('Expected regular source files')
        path = context / target
        shutil.copyfile(original, path)
        path.chmod(0o644)
    context.chmod(0o755)
    (context / 'public').chmod(0o755)


def inspect_image(ref):
    image, = json.loads(subprocess.check_output(['docker', 'image', 'inspect', ref]))
    return image


@contextmanager
def local_bases(context):
    """The Docker builder can contact a registry even for cached digest references."""
    tags = {}
    args = []
    try:
        for line in (context / 'Dockerfile').read_text().splitlines():
            if not line.startswith('ARG '):
                continue
            key, digest = re.fullmatch(r'ARG (SDK|BASE)=[^@ ]+@(sha256:[0-9a-f]{64})', line).groups()
            image = inspect_image(digest)
            if (image['Id'] != digest or image['Os'] + '/' + image['Architecture'] != TEMPLATES['platform']
                    or not any(ref.endswith('@' + digest) for ref in image['RepoDigests'])):
                raise ValueError('Local base does not match ' + digest)
            tag = 'wd-site-build-' + uuid4().hex + ':local'
            subprocess.run(['docker', 'tag', digest, tag], check=True)
            tags[tag] = digest
            if inspect_image(tag)['Id'] != digest:
                raise ValueError('Local tag changed')
            args.extend(['--build-arg', key + '=' + tag])
        yield args
    finally:
        for tag, digest in tags.items():
            if inspect_image(tag)['Id'] == digest:
                subprocess.run(['docker', 'image', 'rm', tag], stdout=subprocess.DEVNULL, check=True)


def verify(name, archive):
    spec = TEMPLATES['images'][name]
    with archive.open('rb') as stream:
        actual = file_digest(stream, 'sha256').hexdigest()
    if actual != spec['archiveSha256']:
        raise ValueError(f'{name} archive differs from site-examples.json ({actual})')
    with tarfile.open(archive, 'r:') as bundle:
        entry, = json.load(bundle.extractfile('index.json'))['manifests']
        if (entry['digest'] != spec['manifest']
                or entry['mediaType'] != 'application/vnd.oci.image.manifest.v1+json'
                or entry['platform'] != {'os': 'linux', 'architecture': 'amd64'}):
            raise ValueError('Unexpected OCI manifest or platform')

        def read_blob(description):
            path = 'blobs/sha256/' + description['digest'].removeprefix('sha256:')
            data = bundle.extractfile(path).read()
            if len(data) != description['size'] or 'sha256:' + sha256(data).hexdigest() != description['digest']:
                raise ValueError('Invalid OCI blob')
            return json.loads(data)

        manifest = read_blob(entry)
        config = read_blob(manifest['config'])['config']
        if (config['User'] != '1000:1000' or config['Entrypoint'] != spec['entrypoint'] or config.get('Cmd')
                or config['Healthcheck']['Test'] != ['CMD', *spec['entrypoint'], '--health']
                or f"{TEMPLATES['port']}/tcp" not in config['ExposedPorts']
                or f"{name.upper()}_VERSION={spec['version']}" not in config['Env']):
            raise ValueError('Unexpected runtime configuration')


def export(name, target, local):
    with TemporaryDirectory(dir=target.parent) as temporary:
        context = Path(temporary) / 'context'
        stage(name, context)
        with (local_bases(context) if local else nullcontext([])) as args:
            subprocess.run(['docker', 'buildx', 'build', *args, '--platform', TEMPLATES['platform'],
                            '--network', 'none', '--provenance=false', '--sbom=false',
                            '--build-arg', 'SOURCE_DATE_EPOCH=1796083200',
                            '--output', 'type=oci,dest=image.tar,rewrite-timestamp=true', 'context'],
                           cwd=temporary, check=True)
        result = Path(temporary) / 'image.tar'
        verify(name, result)
        target.hardlink_to(result)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('output', type=Path)
    parser.add_argument('--local', action='store_true', help='Use the pinned bases in the local Docker image store')
    args = parser.parse_args()
    args.output.mkdir(mode=0o700, parents=True, exist_ok=True)
    targets = {name: args.output / (name + '.oci.tar') for name in FILES}
    for target in targets.values():
        if target.exists() or target.is_symlink():
            raise FileExistsError(target)
    with TemporaryDirectory(dir=args.output) as temporary:
        for name, target in targets.items():
            export(name, Path(temporary) / target.name, args.local)
            print(name, TEMPLATES['images'][name]['manifest'], flush=True)
        for target in targets.values():
            target.hardlink_to(Path(temporary) / target.name)


if __name__ == '__main__':
    main()
