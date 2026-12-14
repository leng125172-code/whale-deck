#!/bin/bash
set -Eeuo pipefail
umask 077
exec > >(tee /dev/ttyS0) 2>&1
finish() { r=$?; trap - EXIT; echo SITE_MAINTENANCE_VM_EXIT=$r; sync; systemctl poweroff --no-block; exit "$r"; }
trap finish EXIT
export DOTNET_ROOT=/opt/site-dotnet DOTNET_EnableDiagnostics=0
[[ $EUID == 0 && $(systemd-detect-virt --vm) == kvm && -z $(ip route show default) ]]
[[ $(find /sys/bus/pci/devices -name class -exec cat {} \; | grep -c '^0x02' || true) == 0 ]]
cd /mnt/site-diag; sha256sum -c SHA256SUMS >/dev/null
systemctl stop whaledeck-agent
cp -a /mnt/site-diag/agent/. /opt/whaledeck-agent/
# This fixture uses framework-dependent build output. Install its frozen .NET
# runtime beside it, at the same fixed DOTNET_ROOT used by the operator command.
cp -a /opt/site-dotnet/host /opt/site-dotnet/shared /opt/whaledeck-agent/
chmod -R a+rX /opt/whaledeck-agent
cp -a /mnt/site-diag/probe /opt/site-observe; chmod -R a+rX /opt/site-observe
install -o root -g root -m 0750 /mnt/site-diag/host/whaledeck-site-runtime.py /usr/local/libexec/whaledeck-site-runtime.py
python3 -B -W error::ResourceWarning -m unittest discover -s /mnt/site-diag/validation -p test_site_runtime_maintenance.py -v
python3 -B - <<'EXECUTION'
import pathlib,json,subprocess,os,time,signal,hashlib
q=pathlib.Path('/srv/site-qa');root=pathlib.Path('/var/lib/whaledeck-agent/sites');registered=json.loads((q/'runtime.json').read_text());cid=registered['id'];helper='/usr/local/libexec/whaledeck-site-runtime.py'
def snapshot():return {str(p.relative_to(root)):hashlib.sha256(p.read_bytes()).hexdigest() for p in root.rglob('*') if p.is_file()}
def state():return json.loads(subprocess.check_output(['docker','inspect',cid]))[0]
def original():
 assert all(hashlib.sha256(pathlib.Path(p).read_bytes()).hexdigest()==h for p,h in json.loads((q/'state.json').read_text()).items());s=state();assert s['Id']==cid and s['Image']==registered['image'] and next(iter(s['NetworkSettings']['Networks'].values()))['NetworkID']==registered['network']
def command(mode,path=None,confirmation=None):
 result=[helper,mode]
 if path is not None:result+=['--plan',str(path)]
 if confirmation is not None:result+=['--confirm',confirmation]
 return result
def call(mode,path=None,confirmation=None,exit=0):
 env=dict(os.environ,Agent__WebsiteRuntimeRegistrationFile='/root/must-not-be-read',Agent__SocketPath='/root/must-not-be-created')
 p=subprocess.run(command(mode,path,confirmation),capture_output=True,text=True,timeout=65,env=env);assert p.returncode==exit,(mode,p.returncode,p.stdout,p.stderr);return json.loads(p.stdout)
def save(name,value):
 p=q/name;p.write_text(json.dumps(value));p.chmod(0o600);return p
def probe():
 p=subprocess.run(['runuser','-u','site-client','--','/opt/site-dotnet/dotnet','/opt/site-observe/SiteRuntimeProvisionProbe.dll','installed-inspect','/srv/site-qa/client','/run/whaledeck/agent.sock','/etc/whaledeck/agent-capability.key'],capture_output=True,text=True,timeout=75);assert p.returncode==0,(p.stdout,p.stderr);assert json.loads(p.stdout)['runtimeId']==cid
original();assert not state()['State']['Running'];before=snapshot();socket=pathlib.Path('/run/whaledeck/agent.sock')
def socket_identity():
 info=socket.stat() if socket.exists() else None
 return (info.st_dev,info.st_ino) if info else None
socket_before=socket_identity()
first=call('plan');assert first==call('plan') and before==snapshot();path=save('maintenance.first.json',first);confirm=first['ConfirmationSha256']
assert call('observe',path)['Outcome']=='NoRecord'
assert call('complete',path,confirm,1)['Code']=='SITE_RUNTIME_RESUME_NOT_ATTEMPTED'
assert call('resume',path,'f'*64,1)['Code']=='SITE_MAINTENANCE_CONFIRMATION_CHANGED'
changed=dict(first,RegistrationSha256='f'*64);bad=save('maintenance.changed.json',changed)
assert call('resume',bad,confirm,1)['Code']=='SITE_MAINTENANCE_CONFIRMATION_CHANGED';assert before==snapshot() and not state()['State']['Running']
normal=call('resume',path,confirm);assert normal['SchemaVersion']==1 and normal['Outcome']=='Completed';original();started=state()['State']['StartedAt'];before=snapshot()
assert call('resume',path,confirm)==normal and call('observe',path)['Outcome']=='Completed' and snapshot()==before and state()['State']['StartedAt']==started
assert socket_identity()==socket_before and not pathlib.Path('/root/must-not-be-created').exists()
denied=subprocess.run(['runuser','-u','site-client','--',helper,'plan'],capture_output=True,text=True,timeout=10);assert denied.returncode!=0
subprocess.run(['systemctl','start','whaledeck-agent'],check=True);probe();subprocess.run(['systemctl','stop','whaledeck-agent'],check=True)
subprocess.run(['docker','stop','--time','5',cid],check=True,stdout=subprocess.DEVNULL);second=call('plan');path=save('maintenance.second.json',second);confirm=second['ConfirmationSha256'];assert first['Plan']['PlanSha256']!=second['Plan']['PlanSha256']
real=pathlib.Path('/usr/bin/docker.maintenance-qa-real');assert not real.exists();os.rename('/usr/bin/docker',real)
held=pathlib.Path('/var/lib/whaledeck-agent/maintenance-qa-held');count=pathlib.Path('/var/lib/whaledeck-agent/maintenance-qa-start-count');assert not held.exists() and not count.exists()
script=f'''#!/bin/sh
set -eu
if [ "$1" = start ] && [ "$2" = "{cid}" ]; then
 /usr/bin/docker.maintenance-qa-real "$@"
 echo start >> {count}
 echo held > {held}
 while :; do sleep 1; done
fi
exec /usr/bin/docker.maintenance-qa-real "$@"
'''
pathlib.Path('/usr/bin/docker').write_text(script);pathlib.Path('/usr/bin/docker').chmod(0o755);p=None
try:
 with (q/'maintenance-held.stdout').open('w') as out,(q/'maintenance-held.stderr').open('w') as err:
  p=subprocess.Popen(command('resume',path,confirm),stdout=out,stderr=err,start_new_session=True);deadline=time.monotonic()+25
  while not held.exists():
   assert p.poll() is None,(p.returncode,(q/'maintenance-held.stderr').read_text());assert time.monotonic()<deadline;time.sleep(.05)
  assert state()['State']['Running'] and (root/'resume-intent.json').exists();prepared=snapshot();started=state()['State']['StartedAt'];os.killpg(p.pid,signal.SIGKILL);assert p.wait(timeout=10)==-9
finally:
 if p is not None and p.poll() is None:os.killpg(p.pid,signal.SIGKILL);p.wait(timeout=10)
 pathlib.Path('/usr/bin/docker').unlink();os.rename(real,'/usr/bin/docker')
assert call('resume',path,confirm,1)['Code']=='SITE_RUNTIME_RESUME_UNRESOLVED';assert prepared==snapshot()
observed=call('observe',path);assert observed['Outcome']=='RunningVerified' and observed['Receipt']['Outcome']=='Prepared';assert snapshot()==prepared and state()['State']['StartedAt']==started
settled=call('complete',path,confirm);assert settled['SchemaVersion']==1 and settled['Outcome']=='Completed';assert not (root/'resume-intent.json').exists();before=snapshot()
assert call('complete',path,confirm)==settled and call('resume',path,confirm)==settled and call('observe',path)['Outcome']=='Completed';assert before==snapshot() and count.read_text().splitlines()==['start'] and state()['State']['StartedAt']==started;original()
subprocess.run(['systemctl','start','whaledeck-agent'],check=True);probe();assert len(list((root/'resume-receipts').glob('*.json')))==2
(q/'maintenance-state.json').write_text(json.dumps(snapshot()));(q/'maintenance.boot.first').write_bytes(pathlib.Path('/proc/sys/kernel/random/boot_id').read_bytes())
assert hashlib.sha256(pathlib.Path('/etc/systemd/system/whaledeck-agent.service').read_bytes()).hexdigest()==hashlib.sha256(pathlib.Path('/srv/site-source/deploy/host/whaledeck-agent.service').read_bytes()).hexdigest()
print('SITE_MAINTENANCE_INSTALLED_EXPLICIT2_KILLED_HELPER_OBSERVE_COMPLETE_NO_REPEAT_ROOT_BYTES_RPC_HTTP_VERIFIED')
EXECUTION
install -o root -g root -m 0750 /mnt/site-diag/reboot.sh /srv/site-qa/maintenance-reboot.sh
[[ $(readlink /etc/systemd/system/site-install-proof.service) == /dev/null ]]
unlink /etc/systemd/system/site-install-proof.service
cat >/etc/systemd/system/site-install-proof.service <<'UNIT'
[Unit]
Description=Owned QA website maintenance independent reboot proof
After=docker.service whaledeck-agent.service
Requires=docker.service whaledeck-agent.service
[Service]
Type=oneshot
ExecStart=/srv/site-qa/maintenance-reboot.sh
StandardOutput=journal+console
StandardError=journal+console
TimeoutStartSec=180
[Install]
WantedBy=multi-user.target
UNIT
systemctl daemon-reload
systemctl enable site-install-proof.service
touch /srv/site-qa/maintenance-reboot.ready
echo SITE_MAINTENANCE_VM_PREPARED_FOR_INDEPENDENT_REBOOT
