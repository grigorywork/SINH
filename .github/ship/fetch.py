# Grab exact artifact zip from GitHub. Refuse ambiguous, expired or changed uploads.
from pathlib import Path
import hashlib, json, os, re, sys, subprocess, zipfile
run, sha, name, dest = sys.argv[1:]
def api(url, **kw):
    return subprocess.run(['gh','api','repos/grigorywork/SINH/actions/'+url],check=True,**kw)
info = json.loads(api('runs/'+run,stdout=subprocess.PIPE).stdout)
assert info['head_sha']==sha and info['status']=='completed' and info['conclusion']=='success'
data = json.loads(api('runs/'+run+'/artifacts?per_page=100',stdout=subprocess.PIPE).stdout)
matches=[a for a in data['artifacts'] if a['name']==name and not a['expired']]
assert len(matches)==1, [a['name'] for a in data['artifacts']]
artifact=matches[0]
assert artifact['workflow_run']['head_sha']==sha and artifact['workflow_run']['id']==int(run)
target = Path(dest)
target.parent.mkdir(exist_ok=True,parents=True)
z=target.with_suffix('.zip')
target.with_suffix('.metadata.json').write_text(json.dumps(artifact,indent=2))
print(run,artifact['id'],name,artifact['size_in_bytes'],artifact['digest'],flush=True)
if not z.exists():
    with z.with_suffix('.partial').open('wb') as f:
        api('artifacts/'+str(artifact['id'])+'/zip',stdout=f,stderr=subprocess.DEVNULL)
    z.with_suffix('.partial').rename(z)
with z.open('rb') as f: digest = 'sha256:'+hashlib.file_digest(f,'sha256').hexdigest()
assert z.stat().st_size==artifact['size_in_bytes'] and digest==artifact['digest'],digest
with zipfile.ZipFile(z) as bundle:
    assert not bundle.testzip()
    assert not target.exists() or not list(target.iterdir())
    for item in bundle.namelist():
        assert not item.startswith('/') and '..' not in Path(item).parts and '\\' not in item
    bundle.extractall(target)
print('Verified',digest,target)
