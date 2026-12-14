#!/bin/bash
set -Eeuo pipefail
exec > >(tee /dev/ttyS0) 2>&1
finish() { r=$?; trap - EXIT; echo SITE_INSTALL_DIAGNOSTIC_EXIT=$r; sync; systemctl poweroff --no-block; exit "$r"; }
trap finish EXIT
export DOTNET_ROOT=/opt/site-dotnet DOTNET_EnableDiagnostics=0
[[ $(systemd-detect-virt --vm) == kvm && -z $(ip route show default) ]]
[[ $(find /sys/bus/pci/devices -name class -exec cat {} \; | grep -c '^0x02' || true) == 0 ]]
cp -a /mnt/site-diag/probe /opt/site-observe; chmod -R a+rX /opt/site-observe
cd /mnt/site-diag; sha256sum -c SHA256SUMS >/dev/null
systemctl show whaledeck-agent -p MainPID -p InvocationID -p ActiveState -p User -p Group
python3 -B - <<'BEFORE'
import pathlib,hashlib,json,subprocess
q=pathlib.Path('/srv/site-qa');r=json.loads((q/'runtime.json').read_text());c=json.loads(subprocess.check_output(['docker','inspect',r['id']]))[0]
print('READONLY_DOCKER '+json.dumps({'id':c['Id'],'running':c['State']['Running'],'state':c['State'],'restartPolicy':c['HostConfig']['RestartPolicy'],'restartCount':c['RestartCount'],'contentFingerprint':c['Config']['Labels']['io.whaledeck.site-host.content'],'network':next(iter(c['NetworkSettings']['Networks'].values()))['NetworkID']}))
assert c['Id']==r['id']
metadata=json.loads((pathlib.Path('/var/lib/docker/containers')/r['id']/'config.v2.json').read_text());print('PERSISTED_RESTART_FLAGS '+json.dumps({key:metadata.get(key) for key in ['HasBeenStartedBefore','HasBeenManuallyStopped','RestartCount','RestartPolicy']}))
state=json.loads((q/'state.json').read_text());assert all(hashlib.sha256(pathlib.Path(p).read_bytes()).hexdigest()==h for p,h in state.items())
print('PERSISTED_ROOT_STATE_BYTES_MATCH_FIRST_BOOT')
BEFORE
runuser -u whaledeck-agent -- /opt/site-dotnet/dotnet /opt/site-observe/SiteRuntimeProvisionProbe.dll policy-observe
runuser -u whaledeck-agent -- /opt/site-dotnet/dotnet /opt/site-observe/SiteRuntimeProvisionProbe.dll policy-plan-stopped | tee /srv/site-qa/resume-plan.first.json
runuser -u whaledeck-agent -- /opt/site-dotnet/dotnet /opt/site-observe/SiteRuntimeProvisionProbe.dll policy-plan-stopped | tee /srv/site-qa/resume-plan.second.json
python3 -B - <<'PLAN_VERIFY'
import pathlib,json,hashlib,subprocess
q=pathlib.Path('/srv/site-qa');one=json.loads((q/'resume-plan.first.json').read_text());two=json.loads((q/'resume-plan.second.json').read_text());assert one==two and one['noRuntimeStarted'];plan=one['stoppedResumePlan'];r=json.loads((q/'runtime.json').read_text());assert plan['ContainerId']==r['id'] and plan['NetworkId']==r['network'] and len(plan['PlanSha256'])==64
state=json.loads((q/'state.json').read_text());assert all(hashlib.sha256(pathlib.Path(p).read_bytes()).hexdigest()==h for p,h in state.items());c=json.loads(subprocess.check_output(['docker','inspect',r['id']]))[0];assert not c['State']['Running'];print('STOPPED_PLAN_EXACT_REPLAY_ORIGINAL_STATE_KEPT_NO_START_VERIFIED')
PLAN_VERIFY
python3 -B - <<'EXECUTION'
import pathlib,json,subprocess,os,pwd,grp,time,signal,hashlib
q=pathlib.Path('/srv/site-qa');root=pathlib.Path('/var/lib/whaledeck-agent/sites');registered=json.loads((q/'runtime.json').read_text());cid=registered['id'];gid=grp.getgrnam('whaledeck').gr_gid;events=[]
client=['runuser','-u','whaledeck-agent','--','/opt/site-dotnet/dotnet','/opt/site-observe/SiteRuntimeProvisionProbe.dll']
def call(mode,path=None):
 p=subprocess.run(client+[mode]+([str(path)] if path else []),capture_output=True,text=True,timeout=70);assert p.returncode==0,(mode,p.returncode,p.stderr);return json.loads(p.stdout)
def save(name,data):
 p=q/name;p.write_text(json.dumps(data));os.chown(p,0,gid);p.chmod(0o640);return p
def state():return json.loads(subprocess.check_output(['docker','inspect',cid]))[0]
def snapshot():return {str(p.relative_to(root)):hashlib.sha256(p.read_bytes()).hexdigest() for p in root.rglob('*') if p.is_file()}
def original():
 assert all(hashlib.sha256(pathlib.Path(p).read_bytes()).hexdigest()==h for p,h in json.loads((q/'state.json').read_text()).items());s=state();assert s['Id']==cid and s['Image']==registered['image'] and next(iter(s['NetworkSettings']['Networks'].values()))['NetworkID']==registered['network']
first=save('resume.first.plan.json',json.loads((q/'resume-plan.first.json').read_text()));original();assert not state()['State']['Running']
assert call('policy-resume-observe',first)['resumeObservation']['Outcome']=='NoRecord'
assert call('policy-resume-complete',first)['observedCode']=='SITE_RUNTIME_RESUME_NOT_ATTEMPTED'
bad=json.loads(first.read_text());bad['stoppedResumePlan']['PlanSha256']='a'*64;wrong=save('resume.wrong.plan.json',bad)
assert call('policy-resume-confirmed',wrong)['observedCode']=='SITE_RUNTIME_RESUME_PLAN_CHANGED';assert not state()['State']['Running'] and not (root/'resume-intent.json').exists()
normal=call('policy-resume-confirmed',first)['resumeReceipt'];assert normal['SchemaVersion']==1 and normal['Outcome']=='Completed' and not (root/'resume-intent.json').exists();original();assert state()['State']['Running']
started=state()['State']['StartedAt'];before=snapshot();assert call('policy-resume-confirmed',first)['resumeReceipt']==normal;assert call('policy-resume-observe',first)['resumeObservation']['Outcome']=='Completed';assert snapshot()==before and state()['State']['StartedAt']==started
print('RESUME_NORMAL_COMPLETED_AND_EXACT_REPLAY_NO_SECOND_START')
# Update this disposable guest's Agent from the same frozen candidate; original service unit stays.
subprocess.run(['systemctl','stop','whaledeck-agent'],check=True)
subprocess.run(['cp','-a','/mnt/site-diag/agent/.','/opt/whaledeck-agent/'],check=True);subprocess.run(['chmod','-R','a+rX','/opt/whaledeck-agent'],check=True)
subprocess.run(['systemctl','start','whaledeck-agent'],check=True)
probe=['runuser','-u','site-client','--','/opt/site-dotnet/dotnet','/opt/site-observe/SiteRuntimeProvisionProbe.dll','installed-inspect','/srv/site-qa/client','/run/whaledeck/agent.sock','/etc/whaledeck/agent-capability.key']
p=subprocess.run(probe,capture_output=True,text=True,timeout=75);assert p.returncode==0,p.stderr;assert json.loads(p.stdout)['runtimeId']==cid
subprocess.run(['systemctl','stop','whaledeck-agent'],check=True);subprocess.run(['docker','stop','--time','5',cid],check=True,stdout=subprocess.DEVNULL);original()
second=save('resume.second.plan.json',call('policy-plan-stopped'));assert json.loads(second.read_text())['stoppedResumePlan']['PlanSha256']!=json.loads(first.read_text())['stoppedResumePlan']['PlanSha256']
# Owned guest-only command response hold, after Docker has started the exact target.
real=pathlib.Path('/usr/bin/docker.resume-qa-real');assert not real.exists();os.rename('/usr/bin/docker',real)
held=pathlib.Path('/var/lib/whaledeck-agent/resume-qa-held');count=pathlib.Path('/var/lib/whaledeck-agent/resume-qa-start-count');assert not held.exists() and not count.exists()
script=f'''#!/bin/sh
set -eu
if [ "$1" = start ] && [ "$2" = "{cid}" ]; then
 /usr/bin/docker.resume-qa-real "$@"
 echo start >> {count}
 echo held > {held}
 while :; do sleep 1; done
fi
exec /usr/bin/docker.resume-qa-real "$@"
'''
pathlib.Path('/usr/bin/docker').write_text(script);pathlib.Path('/usr/bin/docker').chmod(0o755)
p=None
try:
 with (q/'resume-held.stdout').open('w') as out,(q/'resume-held.stderr').open('w') as err:
  p=subprocess.Popen(client+['policy-resume-confirmed',str(second)],stdout=out,stderr=err,start_new_session=True)
  deadline=time.monotonic()+25
  while not held.exists():
   assert p.poll() is None,(p.returncode,(q/'resume-held.stderr').read_text());assert time.monotonic()<deadline;time.sleep(.05)
  assert state()['State']['Running'] and (root/'resume-intent.json').exists();prepared=snapshot();started=state()['State']['StartedAt'];os.killpg(p.pid,signal.SIGKILL);assert p.wait(timeout=10)==-9
finally:
 if p is not None and p.poll() is None:os.killpg(p.pid,signal.SIGKILL);p.wait(timeout=10)
 pathlib.Path('/usr/bin/docker').unlink();os.rename(real,'/usr/bin/docker')
assert call('policy-resume-confirmed',second)['observedCode']=='SITE_RUNTIME_RESUME_UNRESOLVED';assert snapshot()==prepared
assert call('policy-plan-stopped')['observedCode']=='SITE_RUNTIME_RESUME_UNRESOLVED'
observed=call('policy-resume-observe',second)['resumeObservation'];assert observed['Outcome']=='RunningVerified' and observed['Receipt']['SchemaVersion']==1 and observed['Receipt']['Outcome']=='Prepared';assert snapshot()==prepared and state()['State']['StartedAt']==started
settled=call('policy-resume-complete',second)['resumeReceipt'];assert settled['SchemaVersion']==1 and settled['Outcome']=='Completed' and not (root/'resume-intent.json').exists();original();assert state()['State']['StartedAt']==started
before=snapshot();assert call('policy-resume-observe',second)['resumeObservation']['Outcome']=='Completed';assert call('policy-resume-complete',second)['resumeReceipt']==settled;assert call('policy-resume-confirmed',second)['resumeReceipt']==settled;assert snapshot()==before and count.read_text().splitlines()==['start']
subprocess.run(['systemctl','start','whaledeck-agent'],check=True);p=subprocess.run(probe,capture_output=True,text=True,timeout=75);assert p.returncode==0,p.stderr;assert json.loads(p.stdout)['runtimeId']==cid
assert len(list((root/'resume-receipts').glob('*.json')))==2
print('RESUME_EXECUTION_VERIFIED '+json.dumps({'sameRuntime':True,'normalExplicitStart':1,'heldResponseExplicitStart':1,'actualHelperKilled':-9,'readonlyObservationKeptIntent':True,'explicitCompletionWithoutStart':True,'lateRetriesNeverStart':True,'receipts':2,'originalPublicationBytesKept':True,'installedAgentPrivateRpcAndHttpAfterEachResume':True}))
EXECUTION
journalctl -b -u whaledeck-agent --no-pager | tail -n 16
journalctl -b -u docker --no-pager | tail -n 25
echo SITE_RUNTIME_RESUME_EXECUTION_COMPLETE
