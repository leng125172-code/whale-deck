"""Fixed native observations for the real HTTPS workflow in an owned QA guest."""
from pathlib import Path
import hashlib,http.client,importlib.util,json,os,re,socket,ssl,stat,sys,uuid

MEDIA=Path('/mnt/wd-tavern-proof')
ROOT=Path('/var/lib/whaledeck-qa-website-tls')
DISPLAY='本机HTTPS验证'
CERTIFICATE='本机HTTPS验证证书'
HOST='tls-qa.test'
BODY=b'<!doctype html><meta charset="utf-8"><title>WhaleDeck HTTPS QA</title><p>whaledeck-https-business-proof-v1</p>\n'

def module(name,file):
    path=MEDIA/file;info=path.lstat();assert stat.S_ISREG(info.st_mode) and info.st_uid==0 and not info.st_mode&0o022
    spec=importlib.util.spec_from_file_location(name,path);value=importlib.util.module_from_spec(spec);spec.loader.exec_module(value);return value

HTTP=module('fixed_http_business','installed_website_business.py')
CERT=module('fixed_certificate_business','installed_website_certificates.py')

def write(name,value):
    path=ROOT/(name+'.json')
    with path.open('x') as output:json.dump(value,output,sort_keys=True);output.write('\n')
    path.chmod(0o600)

def rows():
    return HTTP.sql("""
      SELECT COALESCE(json_agg(json_build_object(
        'siteId',d.id,'ownerHash',encode(sha256(convert_to(d.owner_subject,'UTF8')),'hex'),
        'version',d.version,'state',d.state,'deletedAtUtc',d.deleted_at_utc,
        'certificateId',d.certificate_id,'certificateVersion',d.certificate_version,'publicSha256',d.certificate_public_sha256,
        'active',COALESCE(p.is_active,false),'publishedVersion',p.version,'lastIntentId',p.last_intent_id,
        'snapshot',r.snapshot_json::json,'generation',i.target_generation,'intentState',i.state,'action',i.action,
        'intents',(SELECT count(*) FROM website_publication_intents x WHERE x.site_id=d.id),
        'tlsListeners',(SELECT json_agg(json_build_object('address',l.address,'port',l.port) ORDER BY l.address,l.port)
                        FROM website_draft_listeners l WHERE l.site_id=d.id AND l.uses_tls)
      )), '[]'::json)
      FROM website_drafts d LEFT JOIN website_published_sites p ON p.site_id=d.id
      LEFT JOIN website_draft_revisions r ON r.id=p.draft_revision_id
      LEFT JOIN website_publication_intents i ON i.id=p.last_intent_id WHERE d.display_name='本机HTTPS验证';
    """)

def certificate():
    found=HTTP.sql("""
      SELECT COALESCE(json_agg(json_build_object('id',id,'version',version,'state',state,
        'ownerHash',encode(sha256(convert_to(owner_subject,'UTF8')),'hex'),'publicSha256',public_sha256,
        'information',information_json::json,'keyBytes',octet_length(protected_key),
        'keySha256',encode(sha256(protected_key),'hex'))),'[]'::json)
      FROM website_certificates WHERE display_name='本机HTTPS验证证书';
    """)
    assert len(found)==1;return found[0]

def content(row):
    site=uuid.UUID(row['siteId']);root=Path(json.loads(HTTP.POLICY[3].read_bytes())['dataRoot'])/'sites'
    registry=next(item for item in json.loads(HTTP.POLICY[2].read_bytes()) if item['id']=='whaledeck.files.sites')
    assert registry['path']==str(root)
    files={}
    for path,mode in [(root/site.hex,0o755),(root/site.hex/'public',0o755),(root/site.hex/'public/index.html',0o644)]:
        info=HTTP.metadata(path);assert (info['uid'],info['gid'],info['mode'])==(registry['ownerUid'],registry['ownerGid'],mode)
        files[str(path.relative_to(root))]=info
    assert (root/site.hex/'public/index.html').read_bytes()==BODY
    return files

def stamp():
    result={}
    for path in HTTP.RUNTIME.rglob('*'):
        if path.is_file():
            assert not path.is_symlink();result[str(path.relative_to(HTTP.RUNTIME))]=hashlib.sha256(path.read_bytes()).hexdigest()
    return result

def revision(binding,runtime):
    identifier=uuid.UUID(binding['certificateId']);version=binding['certificateVersion'];digest=binding['publicSha256']
    assert str(identifier)==binding['certificateId'] and type(version) is int and version>0 and re.fullmatch('[a-f0-9]{64}',digest)
    path=HTTP.RUNTIME/'tls'/identifier.hex/(str(version)+'-'+digest);uid,gid=map(int,runtime['runtimeUser'].split(':'))
    info=path.lstat();assert stat.S_ISDIR(info.st_mode) and (info.st_uid,info.st_gid,stat.S_IMODE(info.st_mode))==(uid,gid,0o700)
    value={}
    for name in ['fullchain.pem','privkey.pem']:
        file=path/name;info=file.lstat();assert stat.S_ISREG(info.st_mode) and info.st_nlink==1
        assert (info.st_uid,info.st_gid,stat.S_IMODE(info.st_mode))==(uid,gid,0o600)
        value[name]={'sha256':hashlib.sha256(file.read_bytes()).hexdigest(),'uid':info.st_uid,'gid':info.st_gid,'mode':stat.S_IMODE(info.st_mode)}
    return path,value

def https(path,protocol):
    # Trust only in this request context; never install a certificate into guest trust.
    context=ssl.create_default_context(cafile=str(path/'fullchain.pem'))
    context.minimum_version=context.maximum_version=protocol
    with socket.create_connection(('127.0.0.1',19088),timeout=5) as raw:
        with context.wrap_socket(raw,server_hostname=HOST) as stream:
            leaf=hashlib.sha256(stream.getpeercert(binary_form=True)).hexdigest();stream.sendall(b'GET / HTTP/1.1\r\nHost: tls-qa.test\r\nConnection: close\r\n\r\n')
            response=http.client.HTTPResponse(stream);response.begin();body=response.read(65537);assert len(body)<=65536
            return {'status':response.status,'leafSha256':leaf,'bodySha256':hashlib.sha256(body).hexdigest(),
                    'generation':response.getheader('X-WhaleDeck-Site-Generation'),'protocol':stream.version()}

def main():
    assert os.geteuid()==0 and len(sys.argv)==2 and HTTP.run(['systemd-detect-virt','--vm']).strip()==b'kvm'
    assert HTTP.run(['git','--no-optional-locks','-C','/data/GitRepos/whale-deck','rev-parse','HEAD']).decode().strip()==HTTP.SOURCE
    action=sys.argv[1];assert action in ('setup','published','replaced','rotated','postboot','unpublished','deleted')
    runtime=HTTP.runtime();container=json.loads(HTTP.run(['docker','inspect',runtime['containerId']]))[0]
    assert container['HostConfig']['PortBindings']=={'20000/tcp':[{'HostIp':'127.0.0.1','HostPort':'19087'}],'20001/tcp':[{'HostIp':'127.0.0.1','HostPort':'19088'}]}
    boot=Path('/proc/sys/kernel/random/boot_id').read_text().strip();keyring=CERT.keyring()
    if action=='setup':
        assert not ROOT.exists() and not rows();before=json.loads((HTTP.ROOT/'republished.json').read_text());actual=HTTP.request()
        assert before['source']==HTTP.SOURCE and before['nativeHttp']==actual and actual['status']==200
        ROOT.mkdir(mode=0o700);value={'passed':True,'source':HTTP.SOURCE,'runtime':runtime,'keyring':keyring,'bootId':boot,'originalHttp':actual};write(action,value);print(json.dumps(value,separators=(',',':')));return
    info=ROOT.lstat();assert stat.S_ISDIR(info.st_mode) and info.st_uid==0 and stat.S_IMODE(info.st_mode)==0o700
    setup=json.loads((ROOT/'setup.json').read_text());assert runtime==setup['runtime'] and keyring==setup['keyring']
    found=rows();assert len(found)==1;row=found[0];cert=certificate();site=uuid.UUID(row['siteId'])
    assert row['ownerHash']==cert['ownerHash'] and row['certificateId']==cert['id'] and row['tlsListeners']==[{'address':'127.0.0.1','port':19088}]
    assert row['snapshot']['siteId']==row['siteId'];binding=row['snapshot']['tls'];path,cache=revision(binding,runtime)
    actual_http=HTTP.request();assert actual_http['status']==200 and actual_http['bodySha256']==setup['originalHttp']['bodySha256']
    active=action in ('published','replaced','rotated','postboot');assert row['active']==active
    assert row['intentState']=='Applied' and row['action']==('Publish' if active else 'Unpublish')
    assert row['intents']==(1 if action in ('published','replaced') else 2 if action in ('rotated','postboot') else 3)
    expected_cert_version=1 if action=='published' else 3 if action=='deleted' else 2
    assert cert['version']==expected_cert_version and cert['state']==('Deleted' if action=='deleted' else 'Active')
    if action=='deleted':assert cert['keyBytes'] is None and cert['keySha256'] is None
    else:assert 0<cert['keyBytes']<=32768 and re.fullmatch('[a-f0-9]{64}',cert['keySha256'])
    expected_binding=1 if action in ('published','replaced') else 2;assert binding['certificateVersion']==expected_binding
    assert row['certificateVersion']==expected_binding and row['publicSha256']==binding['publicSha256']
    native=[]
    if active:
        for version,label in [(ssl.TLSVersion.TLSv1_2,'TLSv1.2'),(ssl.TLSVersion.TLSv1_3,'TLSv1.3')]:
            result=https(path,version);assert result['status']==200 and result['protocol']==label and result['generation']==row['generation']
            assert result['bodySha256']==hashlib.sha256(BODY).hexdigest()
            expected=json.loads((ROOT/'published.json').read_text())['nativeTls'][0]['leafSha256'] if action=='replaced' else cert['information']['Sha256'].lower()
            assert result['leafSha256']==expected;native.append(result)
        assert actual_http['generation']==row['generation']
    else:
        assert actual_http==setup['originalHttp'] and '/srv/whaledeck/sites/'+site.hex+'/public' not in (HTTP.RUNTIME/'current.conf').read_text()
        for version in [ssl.TLSVersion.TLSv1_2,ssl.TLSVersion.TLSv1_3]:
            try:result=https(path,version)
            except (ssl.SSLError,ConnectionError,TimeoutError,http.client.HTTPException):continue
            assert result['status']!=200 or result['bodySha256']!=hashlib.sha256(BODY).hexdigest()
    value={'passed':True,'source':HTTP.SOURCE,'bootId':boot,'runtime':runtime,'keyring':keyring,'site':row,'content':content(row),'certificate':cert,'cache':cache,'nativeTls':native,'originalHttpStillServed':actual_http,'runtimeStamp':stamp(),'wholeTlsFeatureAccepted':False}
    if action=='replaced':
        before=json.loads((ROOT/'published.json').read_text());assert value['runtimeStamp']==before['runtimeStamp'] and value['cache']==before['cache'] and cert['keySha256']!=before['certificate']['keySha256']
    if action in ('rotated','postboot','unpublished','deleted'):
        first=json.loads((ROOT/'published.json').read_text());_,old_cache=revision(first['site']['snapshot']['tls'],runtime);assert old_cache==first['cache'];value['oldPrivateRevisionUnchanged']=True
    if action=='rotated':assert native[0]['leafSha256']!=json.loads((ROOT/'published.json').read_text())['nativeTls'][0]['leafSha256']
    if action=='postboot':
        before=json.loads((ROOT/'rotated.json').read_text());assert boot!=before['bootId']
        for field in ['runtime','keyring','site','content','certificate','cache','nativeTls','originalHttpStillServed','runtimeStamp']:assert value[field]==before[field],field
    if action=='deleted':
        assert row['state']=='DeletedDraft' and row['deletedAtUtc'] is not None
        assert value['content']==json.loads((ROOT/'rotated.json').read_text())['content']
    else:assert row['state']=='Draft' and row['deletedAtUtc'] is None
    write(action,value);print(json.dumps(value,separators=(',',':')))

if __name__=='__main__':
    try:main()
    except Exception as error:
        print(json.dumps({'failed':True,'type':type(error).__name__}),flush=True);sys.exit(1)
