#!/bin/bash
set -Eeuo pipefail
umask 077
finish() { r=$?; trap - EXIT; echo SITE_INSTALL_VM_REBOOT_EXIT=$r; sync; systemctl poweroff --no-block; exit "$r"; }
trap finish EXIT
trap 'echo SITE_INSTALL_VM_REBOOT_FAILED_LINE=$LINENO; journalctl -u whaledeck-agent -n 30 --no-pager || true' ERR
export DOTNET_ROOT=/opt/site-dotnet DOTNET_EnableDiagnostics=0
[[ $(cat /proc/sys/kernel/random/boot_id) != $(cat /srv/site-qa/boot.first) && -z $(ip route show default) ]]
[[ $(find /sys/bus/pci/devices -name class -exec cat {} \; | grep -c '^0x02' || true) == 0 ]]
runuser -u site-client -- /opt/site-dotnet/dotnet /opt/site-probe/SiteRuntimeProvisionProbe.dll installed-inspect /srv/site-qa/client /run/whaledeck/agent.sock /etc/whaledeck/agent-capability.key | tee /srv/site-qa/reboot.json
sha256sum -c /srv/site-qa/policy.SHA256SUMS
python3 -B - <<'VERIFY'
import hashlib,json,pathlib,subprocess
q=pathlib.Path('/srv/site-qa');state=json.loads((q/'state.json').read_text());assert all(hashlib.sha256(pathlib.Path(p).read_bytes()).hexdigest()==h for p,h in state.items())
r=json.loads((q/'runtime.json').read_text());c=json.loads(subprocess.check_output(['docker','inspect',r['id']]))[0];assert c['Id']==r['id'] and c['Image']==r['image'] and c['State']['Running'] and next(iter(c['NetworkSettings']['Networks'].values()))['NetworkID']==r['network']
assert pathlib.Path('/srv/site-repos/whale-deck/.env').read_bytes()==b'OTHER=preserved-synthetic\nWHALEDECK_WEBSITES_ENABLED=true\n'
metadata=json.loads((pathlib.Path('/var/lib/docker/containers')/r['id']/'config.v2.json').read_text());assert not metadata['HasBeenManuallyStopped'];print('REBOOT_DOCKER_RESTART_FLAG_FALSE')
for name in ['restart','reboot']:assert json.loads((q/(name+'.json')).read_text())['receipt']==json.loads((q/'first.json').read_text())['receipt']
assert hashlib.sha256(pathlib.Path('/etc/systemd/system/whaledeck-agent.service').read_bytes()).hexdigest()==hashlib.sha256(pathlib.Path('/srv/site-source/deploy/host/whaledeck-agent.service').read_bytes()).hexdigest()
print('SITE_INSTALL_VM_DEFAULT_CLI_SYSTEMD_KILL_REBOOT_SAME_RUNTIME_RECEIPT_ROOT_BYTES_VERIFIED')
VERIFY
systemctl show whaledeck-agent -p InvocationID -p MainPID -p NRestarts -p User -p Group -p ProtectSystem
journalctl -b -u whaledeck-agent --no-pager | tail -n 12
echo SITE_INSTALL_VM_REBOOT_PASS
