#!/usr/bin/env python3
"""Retain signed Ubuntu runner sources, including architecture-specific targets."""
import json
import os
from pathlib import Path
import re
import shlex
import stat
import sys
from urllib.parse import urlsplit

sys.dont_write_bytecode = True
OWNER = 0
KEYRING = '/usr/share/keyrings/ubuntu-archive-keyring.gpg'
MIRROR = 'mirror+file:/etc/apt/apt-mirrors.txt'


def require(value):
    if not value: raise ValueError('CI_UBUNTU_SOURCE_INVALID')


def read_owned(path):
    try: descriptor=os.open(path,os.O_RDONLY|os.O_CLOEXEC|os.O_NOFOLLOW|os.O_NONBLOCK)
    except FileNotFoundError:return ''
    try:
        info=os.fstat(descriptor)
        require(path.resolve(strict=True)==path and stat.S_ISREG(info.st_mode) and info.st_uid==OWNER
                and info.st_nlink==1 and not info.st_mode&0o022 and 0<info.st_size<=65536)
        raw=os.read(descriptor,65537);require(len(raw)==info.st_size)
        return raw.decode('utf-8')
    finally:os.close(descriptor)


def ubuntu_uri(value):
    parsed=urlsplit(value);host=parsed.hostname or ''
    return (parsed.scheme in ('https','http') and not parsed.username and not parsed.password
            and not parsed.query and not parsed.fragment and parsed.port in (None,80,443)
            and (host in ('archive.ubuntu.com','security.ubuntu.com','ports.ubuntu.com')
                 or host.endswith('.archive.ubuntu.com')) and parsed.path.rstrip('/') in ('/ubuntu','/ubuntu-ports'))


def allowed_uri(value, mirror_reader):
    if value!=MIRROR:return ubuntu_uri(value)
    lines=[line.split('#',1)[0].strip() for line in mirror_reader().splitlines()]
    records=[line.split()[0] for line in lines if line]
    return bool(records) and all(ubuntu_uri(record) for record in records)


def deb822(text, mirror_reader):
    retained=[]
    for stanza in re.split(r'\n[ \t]*\n',text.strip()):
        fields={};previous=None
        for line in stanza.splitlines():
            if not line.strip() or line.lstrip().startswith('#'):continue
            if line[0].isspace():
                require(previous is not None);fields[previous]+=' '+line.strip();continue
            key,separator,value=line.partition(':');key=key.lower()
            require(separator and key not in fields);fields[key]=value.strip();previous=key
        if not fields:continue
        uris=fields.get('uris','').split()
        if (uris and all(allowed_uri(uri,mirror_reader) for uri in uris)
                and fields.get('signed-by')==KEYRING and 'deb' in fields.get('types','').split()):
            # Preserve the original fields/architecture/targets verbatim. The
            # hosted image may have installed amd64v3 packages that cannot be
            # replaced by an amd64-only list without forced downgrades.
            retained.append(stanza)
    return retained


def legacy(text, mirror_reader):
    retained=[]
    for line in text.splitlines():
        tokens=shlex.split(line,comments=True)
        if not tokens or tokens[0]!='deb':continue
        options={};index=1
        if index<len(tokens) and tokens[index].startswith('['):
            option=[]
            while index<len(tokens):
                part=tokens[index];option.append(part);index+=1
                if part.endswith(']'):break
            joined=' '.join(option);require(joined.endswith(']'))
            for item in joined[1:-1].split():
                key,separator,value=item.partition('=');require(separator and key not in options);options[key]=value
        require(len(tokens)>=index+3)
        uri,suite,*components=tokens[index:]
        if not allowed_uri(uri,mirror_reader):continue
        require(set(options)<= {'arch','signed-by'} and options.get('signed-by',KEYRING)==KEYRING)
        value='Types: deb\nURIs: '+uri+'\nSuites: '+suite+'\nComponents: '+' '.join(components)+'\nSigned-By: '+KEYRING
        if 'arch' in options:value+='\nArchitectures: '+options['arch'].replace(',',' ')
        retained.append(value)
    return retained


def collect(root=Path('/etc/apt')):
    require(root.resolve(strict=True)==root)
    parent=root.stat();require(parent.st_uid==OWNER and not parent.st_mode&0o022)
    directory=root/'sources.list.d';info=directory.stat();require(directory.resolve(strict=True)==directory and info.st_uid==OWNER and not info.st_mode&0o022)
    mirror_reader=lambda:read_owned(root/'apt-mirrors.txt')
    result=legacy(read_owned(root/'sources.list'),mirror_reader)
    for path in sorted(directory.iterdir()):
        if path.suffix=='.sources':result+=deb822(read_owned(path),mirror_reader)
        elif path.suffix=='.list':result+=legacy(read_owned(path),mirror_reader)
    require(result)
    return '\n\n'.join(result)+'\n'


if __name__=='__main__':
    try:
        require(len(sys.argv)==1 and os.environ.get('GITHUB_ACTIONS')=='true'
                and os.environ.get('RUNNER_ENVIRONMENT')=='github-hosted' and os.environ.get('RUNNER_OS')=='Linux')
        print(collect(),end='')
    except (OSError,ValueError,UnicodeError):
        print(json.dumps(dict(code='CI_UBUNTU_SOURCE_INVALID')),file=sys.stderr);raise SystemExit(2) from None
