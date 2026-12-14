#!/bin/bash
set -Eeuo pipefail
umask 077
finish() { r=$?; trap - EXIT; echo SITE_MAINTENANCE_VM_REBOOT_EXIT=$r; sync; systemctl poweroff --no-block; exit "$r"; }
trap finish EXIT
export DOTNET_ROOT=/opt/site-dotnet DOTNET_EnableDiagnostics=0
[[ $EUID == 0 && $(systemd-detect-virt --vm) == kvm && -z $(ip route show default) ]]
[[ $(find /sys/bus/pci/devices -name class -exec cat {} \; | grep -c '^0x02' || true) == 0 ]]
[[ $(cat /proc/sys/kernel/random/boot_id) != $(cat /srv/site-qa/maintenance.boot.first) ]]
runuser -u site-client -- /opt/site-dotnet/dotnet /opt/site-observe/SiteRuntimeProvisionProbe.dll installed-inspect /srv/site-qa/client /run/whaledeck/agent.sock /etc/whaledeck/agent-capability.key | tee /srv/site-qa/maintenance-reboot.json
sha256sum -c /srv/site-qa/policy.SHA256SUMS
python3 -B - <<'VERIFY'
import pathlib,json,hashlib,subprocess
q=pathlib.Path('/srv/site-qa');root=pathlib.Path('/var/lib/whaledeck-agent/sites');r=json.loads((q/'runtime.json').read_text());c=json.loads(subprocess.check_output(['docker','inspect',r['id']]))[0]
assert c['Id']==r['id'] and c['Image']==r['image'] and c['State']['Running'] and next(iter(c['NetworkSettings']['Networks'].values()))['NetworkID']==r['network']
metadata=json.loads((pathlib.Path('/var/lib/docker/containers')/r['id']/'config.v2.json').read_text());assert not metadata['HasBeenManuallyStopped']
def snapshot():return {str(p.relative_to(root)):hashlib.sha256(p.read_bytes()).hexdigest() for p in root.rglob('*') if p.is_file()}
before=json.loads((q/'maintenance-state.json').read_text());assert snapshot()==before
for p,h in json.loads((q/'state.json').read_text()).items():assert hashlib.sha256(pathlib.Path(p).read_bytes()).hexdigest()==h
assert json.loads((q/'maintenance-reboot.json').read_text())['receipt']==json.loads((q/'first.json').read_text())['receipt']
path=q/'maintenance.second.json';confirm=json.loads(path.read_text())['ConfirmationSha256'];helper='/usr/local/libexec/whaledeck-site-runtime.py'
for action in ['observe','complete','resume']:
 command=[helper,action,'--plan',str(path)]+(['--confirm',confirm] if action!='observe' else [])
 p=subprocess.run(command,capture_output=True,text=True,timeout=65);assert p.returncode==0,(action,p.stdout,p.stderr);assert json.loads(p.stdout)['Outcome']=='Completed';assert snapshot()==before
assert pathlib.Path('/var/lib/whaledeck-agent/maintenance-qa-start-count').read_text().splitlines()==['start']
assert pathlib.Path('/srv/site-repos/whale-deck/.env').read_bytes()==b'OTHER=preserved-synthetic\nWHALEDECK_WEBSITES_ENABLED=true\n'
assert hashlib.sha256(pathlib.Path('/etc/systemd/system/whaledeck-agent.service').read_bytes()).hexdigest()==hashlib.sha256(pathlib.Path('/srv/site-source/deploy/host/whaledeck-agent.service').read_bytes()).hexdigest()
print('SITE_MAINTENANCE_REBOOT_ORIGINAL_CONTAINER_NETWORK_RECEIPTS_ROOT_BYTES_RPC_HTTP_AND_NO_REPEAT_VERIFIED')
VERIFY
systemctl show whaledeck-agent -p InvocationID -p MainPID -p User -p Group
echo SITE_MAINTENANCE_VM_REBOOT_PASS
