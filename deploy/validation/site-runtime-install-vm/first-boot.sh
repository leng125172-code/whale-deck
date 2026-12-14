#!/bin/bash
set -Eeuo pipefail
umask 077
exec > >(tee /dev/ttyS0) 2>&1
finish() { r=$?; trap - EXIT; echo SITE_INSTALL_VM_EXIT=$r; sync; systemctl poweroff --no-block; exit "$r"; }
trap finish EXIT
trap 'echo SITE_INSTALL_VM_FAILED_LINE=$LINENO; journalctl -u whaledeck-agent -n 30 --no-pager || true' ERR
[[ $EUID == 0 && $(systemd-detect-virt --vm) == kvm && $(ls /sys/class/net) == lo && -z $(ip route show default) ]]
. /etc/os-release
[[ $ID == ubuntu && $VERSION_ID == 26.04 && $(dpkg --print-architecture) == amd64 ]]
mkdir -p /tmp/site-apt/sources /tmp/site-apt/lists; touch /tmp/site-apt/sources.list
DEBIAN_FRONTEND=noninteractive apt-get --no-install-recommends --no-remove -y -o Dir::Etc::sourcelist=/tmp/site-apt/sources.list -o Dir::Etc::sourceparts=/tmp/site-apt/sources -o Dir::State::lists=/tmp/site-apt/lists install /mnt/site-media/packages/*.deb
install -d -m 0755 /srv/site-source /opt/site-dotnet /opt/site-probe /opt/whaledeck-agent /srv/site-qa /etc/whaledeck /etc/docker /data/WhaleDeck/apps /var/lib/whaledeck-release-scan /var/lib/whaledeck-release-audits
cp -a /mnt/site-media/source/. /srv/site-source/
cp -a /mnt/site-media/dotnet/. /opt/site-dotnet/
cp -a /mnt/site-media/probe/. /opt/site-probe/
cp -a /mnt/site-media/agent/. /opt/whaledeck-agent/
chmod -R a+rX /srv/site-source /opt/site-dotnet /opt/site-probe /opt/whaledeck-agent
ln -s /opt/site-dotnet/dotnet /usr/local/bin/dotnet
export DOTNET_ROOT=/opt/site-dotnet DOTNET_EnableDiagnostics=0
cd /mnt/site-media; sha256sum -c SOURCE.SHA256SUMS >/dev/null
python3 -B -m unittest discover -s /srv/site-source/deploy/validation -p test_site_runtime_install.py -v
systemctl start docker; docker info >/dev/null
docker load --input /mnt/site-media/site-image.tar >/dev/null
image=sha256:5616878291a2eed594aee8db4dade5878cf7edcb475e59193904b198d9b830de
reference=whaledeck-release/site_runtime_image:${image#sha256:}
[[ $(docker image inspect --format '{{.Id}}' "$image") == "$image" ]]
docker tag "$image" "$reference"
groupadd --system whaledeck
useradd --system --gid whaledeck --groups docker,systemd-journal --home-dir /var/lib/whaledeck-agent --no-create-home --shell /usr/sbin/nologin whaledeck-agent
useradd --uid 12345 --gid whaledeck --no-create-home --shell /usr/sbin/nologin site-client
install -d -o whaledeck-agent -g whaledeck -m 0750 /var/lib/whaledeck-agent
install -d -o whaledeck-agent -g whaledeck -m 0700 /var/lib/whaledeck-agent/sites
chown root:whaledeck /etc/whaledeck; chmod 0750 /etc/whaledeck
install -d -o site-client -g whaledeck -m 0750 /srv/site-qa/client
python3 -B - <<'CONFIG'
import grp,json,os,pathlib
p=pathlib.Path('/etc/whaledeck');gid=grp.getgrnam('whaledeck').gr_gid
values={'resources.json':[{'id':'whaledeck.sites','type':'SiteHost','externalId':'whaledeck-sites','protectionLevel':'ControlPlane','path':'/var/lib/whaledeck-agent/sites','allowedActions':['site-runtime-create','site-publish']}],
 'managed-paths.json':{'schemaVersion':1,'dataRoot':'/srv/site-data'},
 'file-roots.json':[{'id':'whaledeck.files.sites','type':'FileRoot','externalId':'site files','protectionLevel':'Managed','path':'/srv/site-data/sites','ownerUid':0,'ownerGid':0,'allowedActions':['files-stat','files-download','files-upload']}],
 'repositories.json':{'schemaVersion':1,'sourceRepository':'/srv/site-repos/whale-deck','databaseRepository':'/srv/site-repos/database-platform'},
 'site-runtime.json':{'schemaVersion':1,'enabled':False}}
for name,value in values.items():
 path=p/name;path.write_text(json.dumps(value)+'\n');os.chown(path,0,gid);path.chmod(0o640)
key=p/'agent-capability.key';key.write_bytes(os.urandom(32));os.chown(key,0,gid);key.chmod(0o640)
for name in ['whale-deck','database-platform']:(pathlib.Path('/srv/site-repos')/name).mkdir(parents=True)
env=pathlib.Path('/srv/site-repos/whale-deck/.env');env.write_bytes(b'OTHER=preserved-synthetic\nWHALEDECK_WEBSITES_ENABLED=false\n');env.chmod(0o600)
content=pathlib.Path('/srv/site-data/sites/11111111111141118111111111111111/public');content.mkdir(parents=True)
(content/'index.html').write_text('actual-production-agent-site\n')
for path in [pathlib.Path('/srv/site-data'),*pathlib.Path('/srv/site-data').rglob('*')]:path.chmod(0o755 if path.is_dir() else 0o644)
(p/'agent.env').write_text('Agent__AllowedPeerGid='+str(gid)+'\nAgent__RequireResourceRegistry=true\nDOTNET_ROOT=/opt/site-dotnet\nDOTNET_EnableDiagnostics=0\n');os.chown(p/'agent.env',0,gid);(p/'agent.env').chmod(0o640)
CONFIG
export WHALEDECK_SITE_ALLOCATION_JSON='[{"address":"127.0.0.1","port":19087}]'
export WHALEDECK_INSTANCE_ADDRESS_PROFILE='{"schemaVersion":1,"internalPanelOrigin":"http://127.0.0.1:8080","externalPanelOrigin":"https://panel.example.test","internalAuthority":"http://127.0.0.1:8081/application/o/whaledeck-internal/","externalAuthority":"https://identity.example.test/application/o/whaledeck-external/"}'
helper=/srv/site-source/deploy/host/configure-site-runtime.py
python3 -B -I "$helper" preflight --image-reference "$reference"
python3 -B -I "$helper" register --image-reference "$reference"
sha256sum /etc/whaledeck/site-runtime.json >/srv/site-qa/policy.SHA256SUMS
python3 -B -I "$helper" register --image-reference "$reference"
python3 -B -I "$helper" enable-api
python3 -B -I "$helper" enable-api
sha256sum -c /srv/site-qa/policy.SHA256SUMS
runuser -u whaledeck-agent -- /opt/site-dotnet/dotnet /opt/site-probe/SiteRuntimeProvisionProbe.dll policy-defaults
install -m 0644 /srv/site-source/deploy/host/whaledeck-agent.service /etc/systemd/system/whaledeck-agent.service
systemctl daemon-reload; systemctl enable --now whaledeck-agent
client() { runuser -u site-client -- /opt/site-dotnet/dotnet /opt/site-probe/SiteRuntimeProvisionProbe.dll "$1" /srv/site-qa/client /run/whaledeck/agent.sock /etc/whaledeck/agent-capability.key; }
client installed-apply | tee /srv/site-qa/first.json
systemctl show whaledeck-agent -p InvocationID -p MainPID -p User -p Group -p ProtectSystem -p PrivateTmp -p CapabilityBoundingSet >/srv/site-qa/first-unit.txt
python3 -B - <<'SNAPSHOT'
import hashlib,json,pathlib,subprocess
state=pathlib.Path('/var/lib/whaledeck-agent/sites');hashes={str(p):hashlib.sha256(p.read_bytes()).hexdigest() for p in state.rglob('*') if p.is_file()};pathlib.Path('/srv/site-qa/state.json').write_text(json.dumps(hashes))
r=json.loads(pathlib.Path('/srv/site-qa/first.json').read_text());c=json.loads(subprocess.check_output(['docker','inspect',r['runtimeId']]))[0]
pathlib.Path('/srv/site-qa/runtime.json').write_text(json.dumps({'id':c['Id'],'image':c['Image'],'network':next(iter(c['NetworkSettings']['Networks'].values()))['NetworkID']}))
metadata=json.loads((pathlib.Path('/var/lib/docker/containers')/c['Id']/'config.v2.json').read_text());assert metadata['HasBeenStartedBefore'] and not metadata['HasBeenManuallyStopped'];print('POST_PUBLICATION_DOCKER_RESTART_FLAG_FALSE')
SNAPSHOT
old=$(systemctl show whaledeck-agent -p InvocationID --value)
systemctl kill --kill-whom=main --signal=SIGKILL whaledeck-agent
for retry in {1..100}; do new=$(systemctl show whaledeck-agent -p InvocationID --value); if [[ $new != "$old" && $(systemctl is-active whaledeck-agent) == active ]]; then break; fi; sleep 0.2; done
[[ $new != "$old" && $(systemctl is-active whaledeck-agent) == active ]]
client installed-inspect | tee /srv/site-qa/restart.json
sha256sum -c /srv/site-qa/policy.SHA256SUMS
cp /mnt/site-media/reboot.sh /srv/site-qa/reboot.sh; chmod 0700 /srv/site-qa/reboot.sh
cat >/etc/systemd/system/site-install-proof.service <<'UNIT'
[Unit]
After=local-fs.target docker.service whaledeck-agent.service
Wants=docker.service whaledeck-agent.service
[Service]
Type=oneshot
ExecStart=/srv/site-qa/reboot.sh
StandardOutput=journal+console
StandardError=journal+console
[Install]
WantedBy=multi-user.target
UNIT
cat /proc/sys/kernel/random/boot_id >/srv/site-qa/boot.first
systemctl daemon-reload; systemctl enable site-install-proof
printf 'LABEL=WD_SITE_INSTALL /mnt/site-media iso9660 ro 0 0\n' >>/etc/fstab
echo SITE_INSTALL_VM_FIRST_PASS
sync
trap - EXIT
systemctl reboot
