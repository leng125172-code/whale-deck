"""Fixed read-only checks for certificate operations in an owned QA VM."""
from pathlib import Path
import hashlib,json,os,re,stat,subprocess,sys

ROOT=Path('/var/lib/whaledeck-qa-certificate-business')
DISPLAY='本机证书验证'

def run(args,input=None):
    result=subprocess.run(args,input=input,capture_output=True,timeout=40)
    assert result.returncode==0,'CERTIFICATE_QA_NATIVE_COMMAND_FAILED'
    return result.stdout

def write(name,value):
    path=ROOT/(name+'.json')
    with path.open('x') as stream:json.dump(value,stream,sort_keys=True);stream.write('\n')
    path.chmod(0o600)

def rows():
    query="""
    SELECT COALESCE(json_agg(json_build_object(
      'id',c.id,'ownerHash',encode(sha256(convert_to(c.owner_subject,'UTF8')),'hex'),
      'state',c.state,'version',c.version,'origin',c.origin,
      'publicSha256',c.public_sha256,'keyBytes',octet_length(c.protected_key),
      'keySha256',encode(sha256(c.protected_key),'hex'),
      'changes',(SELECT count(*) FROM website_certificate_changes h WHERE h.certificate_id=c.id),
      'audits',(SELECT count(*) FROM audit_events a WHERE a.target_type='website-certificate' AND a.target_id=c.id::text),
      'chainHasPrivateKey',position('PRIVATE KEY' in c.certificate_chain_pem)>0,
      'historyHasPrivateKey',EXISTS(SELECT 1 FROM website_certificate_changes h WHERE h.certificate_id=c.id AND position('PRIVATE KEY' in h.snapshot_json)>0)
    ) ORDER BY c.id),'[]'::json) FROM website_certificates c WHERE c.display_name='本机证书验证';
    """
    return json.loads(run(['docker','exec','-i','-u','postgres','database-platform-postgres','psql','-XAt','--set=ON_ERROR_STOP=1','-d','whaledeck'],query.encode()))

def keyring():
    api=json.loads(run(['docker','inspect','whaledeck-api']))[0]
    mounts=[m for m in api['Mounts'] if m['Destination']=='/var/lib/whaledeck/data-protection']
    assert len(mounts)==1 and mounts[0]['Type']=='volume' and mounts[0]['RW']
    directory=Path(mounts[0]['Source']);assert directory.is_absolute() and not directory.is_symlink()
    keys={}
    for path in sorted(directory.glob('key-*.xml')):
        info=path.lstat();assert stat.S_ISREG(info.st_mode) and info.st_nlink==1 and not info.st_mode&0o007
        keys[path.name]={'sha256':hashlib.sha256(path.read_bytes()).hexdigest(),'uid':info.st_uid,'gid':info.st_gid,'mode':stat.S_IMODE(info.st_mode)}
    assert keys,'PERSISTED_DATA_PROTECTION_KEYS_REQUIRED'
    return {'volume':mounts[0]['Name'],'keys':keys}

def main():
    assert os.geteuid()==0 and len(sys.argv)==2 and run(['systemd-detect-virt','--vm']).strip()==b'kvm'
    revisions=Path('/mnt/wd-tavern-proof/revisions');info=revisions.stat();assert info.st_uid==0 and not info.st_mode&0o022
    expected=revisions.read_text().splitlines();assert len(expected)==3 and all(re.fullmatch('[a-f0-9]{40}',s) for s in expected)
    source=run(['git','--no-optional-locks','-C','/data/GitRepos/whale-deck','rev-parse','HEAD']).decode().strip();assert source==expected[1]
    action=sys.argv[1];assert action in ('setup','imported','replaced','postboot','deleted')
    value={'source':source,'bootId':Path('/proc/sys/kernel/random/boot_id').read_text().strip(),'keyring':keyring(),'rows':rows()}
    if action=='setup':
        assert not ROOT.exists() and not value['rows'];ROOT.mkdir(mode=0o700);write(action,value)
    else:
        setup=json.loads((ROOT/'setup.json').read_text());assert value['keyring']==setup['keyring']
        assert len(value['rows'])==1;row=value['rows'][0]
        assert not row['chainHasPrivateKey'] and not row['historyHasPrivateKey']
        assert row['changes']==row['audits']=={'imported':1,'replaced':2,'postboot':2,'deleted':3}[action]
        assert row['version']=={'imported':1,'replaced':2,'postboot':2,'deleted':3}[action]
        assert row['state']==('Deleted' if action=='deleted' else 'Active')
        assert row['origin']==('Imported' if action=='imported' else 'SelfSigned')
        if action=='deleted':assert row['keyBytes'] is None and row['keySha256'] is None
        else:assert 0<row['keyBytes']<=32768 and re.fullmatch('[a-f0-9]{64}',row['keySha256'])
        if action=='replaced':
            before=json.loads((ROOT/'imported.json').read_text())['rows'][0]
            assert row['id']==before['id'] and row['ownerHash']==before['ownerHash']
            assert row['keySha256']!=before['keySha256'] and row['publicSha256']!=before['publicSha256']
        if action in ('postboot','deleted'):
            before=json.loads((ROOT/'replaced.json').read_text());assert value['bootId']!=before['bootId']
            if action=='postboot':assert value['rows']==before['rows']
            else:
                for key in ('id','ownerHash','publicSha256'):assert row[key]==before['rows'][0][key]
        write(action,value)
    print(json.dumps({'passed':True,'action':action,**value},separators=(',',':')))

if __name__=='__main__':
    try:main()
    except Exception as error:
        print(json.dumps({'failed':True,'type':type(error).__name__}));sys.exit(1)
