#!/usr/bin/env python3
"""Actual installation CLI -> default-path nonroot C# policy reader, owned roles.

Uses real NSS fixture files, local Docker image inspection and root filesystem
semantics. No host account/service/network changes or real credentials. It does
not start a website runtime, the installed BFF, Worker or Authentik.
"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import tempfile
import uuid

ROOT = Path(__file__).resolve().parents[2]
INIT = r'''
import json,os,pathlib
metadata=pathlib.Path('/etc/whaledeck');state=pathlib.Path('/var/lib/whaledeck-agent/sites')
metadata.chmod(0o750);os.chown(metadata,0,65534);state.chmod(0o700);os.chown(state,65534,65534)
values={
 'resources.json':[{'id':'whaledeck.sites','type':'SiteHost','externalId':'whaledeck-sites','protectionLevel':'ControlPlane','path':str(state),'allowedActions':['site-runtime-create','site-publish']}],
 'site-runtime.json':{'schemaVersion':1,'enabled':False},
 'managed-paths.json':{'schemaVersion':1,'dataRoot':'/site-data'},
 'file-roots.json':[{'id':'whaledeck.files.sites','type':'FileRoot','externalId':'website files','protectionLevel':'Managed','path':'/site-data/sites','ownerUid':0,'ownerGid':0,'allowedActions':['files-stat','files-download','files-upload']}],
 'repositories.json':{'schemaVersion':1,'sourceRepository':'/qa/repos/whale-deck','databaseRepository':'/qa/repos/database-platform'}}
for name,value in values.items():
 path=metadata/name;path.write_text(json.dumps(value)+'\n');os.chown(path,0,65534);path.chmod(0o640)
data=pathlib.Path('/site-data');data.chmod(0o755);os.chown(data,0,0)
sites=data/'sites';sites.mkdir();sites.chmod(0o755);os.chown(sites,0,0)
(sites/'root-owned.txt').write_bytes(b'actual-install-policy-source\n');(sites/'root-owned.txt').chmod(0o644)
for name in ['whale-deck','database-platform']: (pathlib.Path('/qa/repos')/name).mkdir()
path=pathlib.Path('/qa/repos/whale-deck/.env');path.write_bytes(b'OIDC_CLIENT_SECRET=synthetic-only-not-an-account\nWHALEDECK_WEBSITES_ENABLED=false\nOTHER=literal-value\n');path.chmod(0o600)
'''


def run(command, *, check=True, timeout=60):
    return subprocess.run(command, capture_output=True, check=check, timeout=timeout)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--python-image', required=True)
    parser.add_argument('--dotnet-image', required=True)
    parser.add_argument('--site-image-reference', required=True)
    parser.add_argument('--output-parent', type=Path, required=True)
    args = parser.parse_args()
    if os.geteuid() == 0 or not args.output_parent.is_dir() or any(not re.fullmatch('sha256:[a-f0-9]{64}', image) for image in (args.python_image,args.dotnet_image)):
        parser.error('Use a non-root owner, existing immutable images and an existing output parent.')
    assert shutil.disk_usage(args.output_parent).free > 20*1024**3
    for image in (args.python_image,args.dotnet_image): assert run(['docker','image','inspect','--format','{{.Id}}',image]).stdout.decode().strip()==image
    expected_image = run(['docker','image','inspect','--format','{{.Id}}',args.site_image_reference]).stdout.decode().strip()
    assert re.fullmatch('sha256:[a-f0-9]{64}',expected_image)
    lab = Path(tempfile.mkdtemp(prefix='website-install-native.',dir=args.output_parent.resolve()))
    for name in ['metadata','state','data','repos']: (lab/name).mkdir(mode=0o755)
    source=lab/'source';hashes={}
    paths=[path for folder in ('src','deploy/validation/SiteRuntimeProvisionProbe') for path in (ROOT/folder).rglob('*') if path.is_file() and not {'bin','obj'}&set(path.relative_to(ROOT).parts) and path.suffix in ('.cs','.proto','.csproj','.json')]
    paths += [ROOT/name for name in ['deploy/host/configure-site-runtime.py','deploy/host/whaledeck-repository-paths.py','deploy/install/instance-addresses.py','Directory.Build.props','global.json','deploy/sites/run-nginx.sh']]
    paths.append(Path(__file__).resolve())
    for path in sorted(set(paths)):
        relative=path.relative_to(ROOT);target=source/relative;target.parent.mkdir(parents=True,exist_ok=True);shutil.copy2(path,target);hashes[str(relative)]=hashlib.sha256(path.read_bytes()).hexdigest()
    (lab/'passwd').write_text('root:x:0:0:root:/root:/bin/sh\nwhaledeck-agent:x:65534:65534:qa service:/nonexistent:/usr/sbin/nologin\n')
    (lab/'group').write_text('root:x:0:\nwhaledeck:x:65534:\n')
    profile=json.dumps({'schemaVersion':1,'internalPanelOrigin':'http://127.0.0.1:8080','externalPanelOrigin':'https://panel.example.test',
        'internalAuthority':'http://127.0.0.1:8081/application/o/whaledeck-internal/','externalAuthority':'https://identity.example.test/application/o/whaledeck-external/'})
    token=uuid.uuid4().hex;owned=[];producer=None
    report={'scope':'actual Root installation CLI and default-path nonroot C# registration reader only, no installed services/AuthenTik/runtime readiness claim','sourceHashes':hashes,'roles':owned,'dockerSocketOnlyOnRootInstallationRole':True,'steps':[]}
    def create(role,image,extra,command,user):
        cmd=['docker','create','--name','wd-site-install-'+token[:16]+'-'+role,'--label','io.whaledeck.qa.site-install='+token,'--user',user,'--read-only','--network','none','--cap-drop','ALL','--security-opt','no-new-privileges:true','--memory','512m','--cpus','2','--pids-limit','96','--tmpfs','/tmp:rw,nosuid,nodev,size=64m',
            '--mount',f'type=bind,src={lab/"metadata"},dst=/etc/whaledeck'+('' if role=='root' else ',readonly'),
            '--mount',f'type=bind,src={lab/"state"},dst=/var/lib/whaledeck-agent/sites'+('' if role=='root' else ',readonly'),
            '--mount',f'type=bind,src={lab/"data"},dst=/site-data'+('' if role=='root' else ',readonly'),*extra,image,*command]
        cid=run(cmd).stdout.decode().strip();record={'role':role,'id':cid};owned.append(record)
        item=json.loads(run(['docker','inspect',cid]).stdout)[0];assert item['Config']['Labels']['io.whaledeck.qa.site-install']==token and item['HostConfig']['NetworkMode']=='none' and item['HostConfig']['ReadonlyRootfs'] and not item['HostConfig']['PortBindings']
        record['config']={'user':item['Config']['User'],'network':item['HostConfig']['NetworkMode'],'readOnlyRoot':item['HostConfig']['ReadonlyRootfs'],'mounts':item['Mounts']}
        run(['docker','start',cid]);return cid
    def execute(command,name):
        result=run(command,check=False);(lab/(name+'.stdout')).write_bytes(result.stdout);(lab/(name+'.stderr')).write_bytes(result.stderr)
        report['steps'].append({'name':name,'actualExitCode':result.returncode,'stdoutSha256':hashlib.sha256(result.stdout).hexdigest(),'stderrSha256':hashlib.sha256(result.stderr).hexdigest()})
        if result.returncode: raise subprocess.CalledProcessError(result.returncode,command)
        return result
    def policy_bytes(name):
        return execute(['docker','exec',producer,'python3','-B','-c',"from pathlib import Path;import sys;sys.stdout.buffer.write(Path('/etc/whaledeck/site-runtime.json').read_bytes())"],name).stdout
    try:
        result=execute(['dotnet','build',str(ROOT/'deploy/validation/SiteRuntimeProvisionProbe/SiteRuntimeProvisionProbe.csproj'),'-c','Release','--disable-build-servers','-m:1'],'build');report['buildExitCode']=result.returncode
        producer=create('root',args.python_image,['--cap-add','CHOWN','--cap-add','DAC_OVERRIDE','--cap-add','FOWNER',
            '--mount',f'type=bind,src={source},dst=/source,readonly','--mount',f'type=bind,src={lab/"repos"},dst=/qa/repos',
            '--mount',f'type=bind,src={lab/"passwd"},dst=/etc/passwd,readonly','--mount',f'type=bind,src={lab/"group"},dst=/etc/group,readonly',
            '--mount','type=bind,src=/usr/bin/docker,dst=/usr/bin/docker,readonly','--mount','type=bind,src=/var/run/docker.sock,dst=/var/run/docker.sock',
            '--env','PYTHONDONTWRITEBYTECODE=1','--entrypoint','python3'],['-B','-c','import time;time.sleep(3600)'],'0:0')
        execute(['docker','exec',producer,'python3','-B','-c',INIT],'initialize')
        command=['docker','exec','--env','WHALEDECK_SITE_ALLOCATION_JSON=[{"address":"127.0.0.1","port":19087}]','--env','WHALEDECK_INSTANCE_ADDRESS_PROFILE='+profile,producer,'python3','-B','-I','/source/deploy/host/configure-site-runtime.py','register','--image-reference',args.site_image_reference]
        execute(command,'register');before=policy_bytes('registered-policy');value=json.loads(before)
        assert value['runtimeUser']=='65534:65534' and value['imageId']==expected_image
        execute(command,'register-replay');assert policy_bytes('replayed-policy')==before
        flag=['docker','exec',producer,'python3','-B','-I','/source/deploy/host/configure-site-runtime.py','enable-api']
        execute(flag,'enable-api');execute(flag,'enable-api-replay')
        private=execute(['docker','exec',producer,'python3','-B','-c',"from pathlib import Path;p=Path('/qa/repos/whale-deck/.env');assert p.read_bytes()==b'OIDC_CLIENT_SECRET=synthetic-only-not-an-account\\nWHALEDECK_WEBSITES_ENABLED=true\\nOTHER=literal-value\\n';assert p.stat().st_mode&0o777==0o600;print('PRIVATE_BYTES_AND_FLAG_VERIFIED')"],'private-bytes');assert b'PRIVATE_BYTES_AND_FLAG_VERIFIED' in private.stdout
        probe=ROOT/'deploy/validation/SiteRuntimeProvisionProbe/bin/Release/net10.0'
        readable=lab/'reader';shutil.copytree(probe,readable)
        for path in [readable,*readable.rglob('*')]: path.chmod(0o755 if path.is_dir() else 0o644)
        report['probeBinaryHashes']={str(path.relative_to(readable)):hashlib.sha256(path.read_bytes()).hexdigest() for path in readable.rglob('*') if path.is_file()}
        consumer=create('reader',args.dotnet_image,['--mount',f'type=bind,src={readable},dst=/probe,readonly','--entrypoint','dotnet'],['/probe/SiteRuntimeProvisionProbe.dll','policy-defaults'],'65534:65534')
        result=run(['docker','wait',consumer])
        output=run(['docker','logs',consumer]);(lab/'reader.stdout').write_bytes(output.stdout);(lab/'reader.stderr').write_bytes(output.stderr)
        owned[-1]['actualContainerExitCode']=json.loads(run(['docker','inspect',consumer]).stdout)[0]['State']['ExitCode']
        assert result.stdout.strip()==b'0'
        evidence=json.loads(output.stdout);assert evidence['defaultRootOwnerPassed'] and evidence['defaultMetadataPathsPassed'] and evidence['policyReadOnlyReplay'] and evidence['runtimeNotCreatedByRead'] and evidence['runtimeUser']=='65534:65534' and evidence['imageId']==expected_image and evidence['profileSha256']==hashlib.sha256(before).hexdigest()
        assert evidence['runtimeNotCreatedByRead'] and policy_bytes('after-reader-policy')==before
        report['defaultCSharpReader']=evidence;report['rootCliCalls']=4;report['privateEnvironmentOtherBytesKept']=True
        for path,digest in hashes.items():assert hashlib.sha256((ROOT/path).read_bytes()).hexdigest()==digest and hashlib.sha256((source/path).read_bytes()).hexdigest()==digest
        report['sourcesAndBackupsRehashed']=True
    finally:
        if producer is not None:
            result=run(['docker','exec',producer,'python3','-B','-c',f"import os;from pathlib import Path;roots=[Path('/etc/whaledeck'),Path('/var/lib/whaledeck-agent/sites'),Path('/site-data'),Path('/qa/repos')];[(os.chown(p,{os.geteuid()},{os.getegid()}),os.chmod(p,0o700 if p.is_dir() else 0o600)) for root in roots for p in [*root.rglob('*'),root]]"],check=False)
            report['fixtureOwnershipRestoredExitCode']=result.returncode
        for item in reversed(owned):
            run(['docker','rm','-f',item['id']]);gone=run(['docker','inspect',item['id']],check=False);assert gone.returncode!=0 and b'no such object' in gone.stderr.lower();item['exactContainerAbsent']=True
        (lab/'report.json').write_text(json.dumps(report,indent=2)+'\n')
    assert report['sourcesAndBackupsRehashed'] and report['fixtureOwnershipRestoredExitCode']==0
    print(json.dumps({'lab':str(lab),'actualRootCliCalls':4,'defaultNonrootCSharpReader':True,'sourceCount':len(hashes),'twoExactContainersAbsent':True}))


if __name__ == '__main__': main()
