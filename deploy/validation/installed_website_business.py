"""Fixed read-only native checks for an owned VM's real website UI workflow."""
from pathlib import Path
import hashlib,http.client,json,os,pwd,grp,re,stat,subprocess,sys,uuid

REVISIONS=Path('/mnt/wd-tavern-proof/revisions')
assert REVISIONS.stat().st_uid==0 and not REVISIONS.stat().st_mode & 0o022
EXPECTED=REVISIONS.read_text().splitlines()
assert len(EXPECTED)==3 and all(re.fullmatch('[a-f0-9]{40}',value) for value in EXPECTED)
SOURCE=EXPECTED[1]
DISPLAY='本机网站验证'
HOST='website-qa.test'
BODY=b'<!doctype html><html lang="zh-CN"><meta charset="utf-8"><title>WhaleDeck website QA</title><p>whaledeck-website-business-proof-v1</p></html>\n'
ROOT=Path('/var/lib/whaledeck-qa-website-business')
RUNTIME=Path('/var/lib/whaledeck-agent/sites')
POLICY=[Path('/etc/whaledeck')/name for name in ['site-runtime.json','resources.json','file-roots.json','managed-paths.json']]

def run(args,input=None):
 p=subprocess.run(args,input=input,capture_output=True,timeout=40)
 assert p.returncode==0,'WEBSITE_QA_NATIVE_COMMAND_FAILED'
 return p.stdout

def write(name,value):
 p=ROOT/name;assert not p.exists();p.write_text(json.dumps(value,sort_keys=True)+'\n');p.chmod(0o600)

def metadata(path):
 s=path.lstat();assert not path.is_symlink()
 return {'uid':s.st_uid,'gid':s.st_gid,'mode':stat.S_IMODE(s.st_mode),'inode':s.st_ino,'device':s.st_dev,'sha256':hashlib.sha256(path.read_bytes()).hexdigest() if path.is_file() else None}

def sql(query):
 return json.loads(run(['docker','exec','-i','-u','postgres','database-platform-postgres','psql','-XAt','--set=ON_ERROR_STOP=1','-d','whaledeck'],input=query.encode()))

def rows(include_deleted=False):
 # Fixed synthetic name; neither the browser nor an SSH argument can supply SQL.
 where="" if include_deleted else " AND d.deleted_at_utc IS NULL"
 return sql("SELECT COALESCE(json_agg(json_build_object('siteId',d.id,'version',d.version,'state',d.state,'deletedAtUtc',d.deleted_at_utc,'contentRootId',d.content_root_id,'active',COALESCE(s.is_active,false),'publishedVersion',s.version,'lastIntentId',s.last_intent_id,'hostVersion',s.host_published_version,'generation',i.target_generation,'intentState',i.state,'action',i.action)), '[]'::json) FROM website_drafts d LEFT JOIN website_published_sites s ON s.site_id=d.id LEFT JOIN website_publication_intents i ON i.id=s.last_intent_id WHERE d.display_name='本机网站验证'"+where+";\n")

def runtime():
 receipt=json.loads((RUNTIME/'runtime-receipt.json').read_bytes());assert receipt['Outcome']=='Ready'
 p=json.loads(POLICY[0].read_bytes())
 http={'address':'127.0.0.1','port':19087}
 tls={'address':'127.0.0.1','port':19088}
 expected=[http,tls] if Path(__file__).with_name('installed_website_tls.py').is_file() else [http]
 assert p['enabled'] and p['allocation']==expected
 c=json.loads(run(['docker','inspect',receipt['ContainerId']]))[0];assert c['Id']==receipt['ContainerId'] and c['Image']==p['imageId'] and c['State']['Running'] and not c['State']['Restarting'] and not c['State']['OOMKilled']
 assert c['Config']['User']==p['runtimeUser'] and c['HostConfig']['ReadonlyRootfs'] and c['HostConfig']['RestartPolicy']['Name']=='unless-stopped'
 network=json.loads(run(['docker','network','inspect',receipt['NetworkId']]))[0];assert set(network['Containers'])=={c['Id']}
 run(['docker','exec',c['Id'],'/usr/sbin/nginx','-t','-c','/runtime/current.conf'])
 manual=json.loads((Path('/var/lib/docker/containers')/c['Id']/'config.v2.json').read_bytes());assert manual['HasBeenManuallyStopped'] is False
 return {'containerId':c['Id'],'networkId':network['Id'],'imageId':c['Image'],'runtimeUser':p['runtimeUser'],'rootPolicy':{str(path):metadata(path) for path in POLICY}}

def request(host=HOST, *, missing=False):
 connection=http.client.HTTPConnection('127.0.0.1',19087,timeout=5)
 try:
  path = '/missing-traffic-marker?traffic-marker=1' if missing else '/'
  connection.request('GET',path,headers={'Host':host,'Connection':'close'});response=connection.getresponse();body=response.read(65537);assert len(body)<=65536
  if missing:
   assert host == HOST and response.status == 404 and len(body) > 0
   return {'status':response.status, 'bodyBytes':len(body), 'generation':response.getheader('X-WhaleDeck-Site-Generation')}
  return {'status':response.status,'bodySha256':hashlib.sha256(body).hexdigest(),'generation':response.getheader('X-WhaleDeck-Site-Generation')}
 except (ConnectionRefusedError,ConnectionResetError,BrokenPipeError,http.client.RemoteDisconnected) as error:
  return {'status':None,'errorType':type(error).__name__}
 finally:connection.close()

def context():
 value=json.loads((ROOT/'setup.json').read_bytes());assert runtime()==value['runtime'];return value

def transfer_limits(runtime, row, active):
 generations = re.findall(r'(?m)^include /runtime/generations/([a-f0-9]{64})/sites[.]conf;$',
                          (runtime / 'current.conf').read_text())
 assert len(generations) == 1
 generation = generations[0]
 config = (runtime / 'generations' / generation / 'sites.conf').read_text()
 site = uuid.UUID(row['siteId']).hex
 blocks = [part.split('\n  }', 1)[0] for part in config.split('  server {')[1:]]
 owned = [block for block in blocks if 'set $site_id ' + site + ';' in block]
 if not active:
  assert not owned and '/srv/whaledeck/sites/' + site + '/public' not in config
  return None
 assert generation == row['generation'] and len(owned) == 1
 assert config.count('limit_conn_zone $site_id zone=website_requests:128k;') == 1
 block = owned[0]
 assert 'root /srv/whaledeck/sites/' + site + '/public;' in block
 for directive in ('limit_conn website_requests 8;', 'limit_conn_status 429;', 'limit_rate 1024k;'):
  assert block.count(directive) == 1
 return {'maxConcurrentRequests': 8, 'downloadKiBPerSecond': 1024}

def check_site(deleted=False):
 context();found=rows(include_deleted=deleted);assert len(found)==1;row=found[0];site=uuid.UUID(row['siteId']);assert str(site)==row['siteId'] and row['contentRootId']=='whaledeck.files.sites' and row['state']==('DeletedDraft' if deleted else 'Draft')
 assert (row['deletedAtUtc'] is not None)==deleted
 root=Path(json.loads(POLICY[3].read_bytes())['dataRoot'])/'sites';registry=next(x for x in json.loads(POLICY[2].read_bytes()) if x['id']==row['contentRootId']);assert registry['path']==str(root)
 files={}
 for p,mode in [(root/site.hex,0o755),(root/site.hex/'public',0o755),(root/site.hex/'public/index.html',0o644)]:
  m=metadata(p);assert (m['uid'],m['gid'],m['mode'])==(registry['ownerUid'],registry['ownerGid'],mode);files[str(p.relative_to(root))]=m
 assert (root/site.hex/'public/index.html').read_bytes()==BODY
 return row,files

def packing_calculations():
 # Only the three examples installed by this QA workflow, on their fixed guest loopback ports.
 def fetch(port,path,status):
  client=http.client.HTTPConnection('127.0.0.1',port,timeout=3)
  try:
   client.request('GET',path)
   response=client.getresponse()
   data=response.read(4097)
   if response.status!=status or len(data)>4096:
    raise ValueError('UNEXPECTED_PACKING_RESPONSE')
   return data
  finally:
   client.close()

 result=[]
 for name,port,label in [('dotnet',18771,'.NET / C#'),('node',18772,'Node / Vue'),('python',18773,'Python')]:
  if fetch(port,'/healthz',200)!=b'ok':
   raise ValueError('PACKING_NOT_HEALTHY')
  samples=[]
  for pieces,boxes,last in [(125,5,25),(126,6,1)]:
   actual=json.loads(fetch(port,'/api/packing?pieces='+str(pieces),200))
   expected={'runtime':label,'pieces':pieces,'capacity':25,'boxes':boxes,'lastBox':last}
   if actual!=expected or any(type(actual[k]) is not type(v) for k,v in expected.items()):
    raise ValueError('PACKING_CALCULATION_MISMATCH')
   samples.append({'pieces':pieces,'boxes':boxes,'lastBox':last})
  if json.loads(fetch(port,'/api/packing?pieces=0',400))!={'error':'invalid_quantity'}:
   raise ValueError('PACKING_INVALID_QUANTITY_ACCEPTED')
  result.append({'id':'packing-'+name,'port':port,'capacity':25,'samples':samples,'invalidQuantityStatus':400})
 return result


def main():
 assert os.geteuid()==0 and len(sys.argv)==2 and run(['systemd-detect-virt','--vm']).strip()==b'kvm'
 assert run(['git','--no-optional-locks','-C','/data/GitRepos/whale-deck','rev-parse','HEAD']).decode().strip()==SOURCE
 action=sys.argv[1]
 if action=='examples':
  boot=Path('/proc/sys/kernel/random/boot_id').read_text().strip()
  before=context()
  assert before['source']==SOURCE and before['bootId']!=boot
  value={'source':SOURCE,'bootId':boot,'calculations':packing_calculations()}
  write('examples.json',value)
  print(json.dumps(value,separators=(',',':')))
  return
 if action=='setup':
  assert not ROOT.exists() and rows()==[];ROOT.mkdir(mode=0o700);value={'source':SOURCE,'runtime':runtime(),'bootId':Path('/proc/sys/kernel/random/boot_id').read_text().strip()};write('setup.json',value);print(json.dumps({'prepared':True,'source':SOURCE}));return
 row,files=check_site(deleted=action=='deleted');actual=request();active=action in ('published','republished','postboot')
 assert action in ('content','published','unpublished','republished','postboot','retiring','deleted')
 assert row['active']==active
 limits=transfer_limits(RUNTIME,row,active)
 if active:
  assert actual['status']==200 and actual['bodySha256']==hashlib.sha256(BODY).hexdigest() and actual['generation']==row['generation'] and row['intentState']=='Applied' and row['action']=='Publish'
  unmatched=request('unmatched-website-qa.test');assert unmatched['status']==404
 else:
  assert actual['status'] in (None,404) and ('/srv/whaledeck/sites/'+row['siteId'].replace('-','')+'/public') not in (RUNTIME/'current.conf').read_text()
  if action in ('unpublished','retiring','deleted'):assert row['intentState']=='Applied' and row['action']=='Unpublish'
 value={'transferLimits':limits,'source':SOURCE,'siteId':row['siteId'],'publication':row,'content':files,'nativeHttp':actual,'runtime':runtime(),'bootId':Path('/proc/sys/kernel/random/boot_id').read_text().strip(),'realWebsiteNativeCheck':True,'wholeWebsiteFeatureAccepted':False}
 if active:
  missing=request(missing=True)
  assert missing['status']==404 and missing['generation']==row['generation']
  value['missingRequest']=missing
 if action=='postboot':
  before=json.loads((ROOT/'republished.json').read_bytes());assert before['bootId']!=value['bootId']
  for key in ['source','siteId','publication','content','nativeHttp','runtime']:assert before[key]==value[key],key
 if action=='deleted':
  before=json.loads((ROOT/'republished.json').read_bytes());assert rows()==[]
  for key in ['source','siteId','content','runtime']:assert before[key]==value[key],key
 write(action+'.json',value);print(json.dumps(value,separators=(',',':')))

if __name__=='__main__':
 try:main()
 except Exception as error:
  print(json.dumps({'failed':True,'type':type(error).__name__}),flush=True);sys.exit(1)
