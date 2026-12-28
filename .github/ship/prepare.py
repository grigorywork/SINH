"""Re-validate test records on the runner before uploading files to an unpublished draft."""
import hashlib, json, os, shutil, subprocess, sys, tarfile, zipfile
from pathlib import Path
src = os.environ["SITHI_SOURCE"]
win = os.environ["SITHI_BUILD_RUN"]
perf = os.environ["SITHI_PERF_RUN"]
repo = Path(os.environ["GITHUB_WORKSPACE"])
tools = Path(__file__).parent.resolve()
assets = Path("assets")
assets.mkdir()
linux = Path("final-packages")
linux.mkdir()

def call(*args, **kw):
    subprocess.run(args, check=True, **kw)

def digest(path):
    with path.open('rb') as f: return hashlib.file_digest(f,'sha256').hexdigest()

def fetch(run, artifact, name):
    call(sys.executable, tools/'fetch.py',run,src,artifact,name)

fetch(win,'SITHI-1.0-win-x64','windows')
fetch(win,'windows-validation','windows-checks')
assert digest(Path("windows/SITHI.exe")) == os.environ["SITHI_EXE_SHA"]
for p in ('fedora46','nixos'):
    fetch(perf,'sithi-1.0-measurements-'+p,'metrics-'+p)
    folder=Path("metrics-"+p)
    call(sys.executable,repo/'scripts/verify-groups.py',folder,p,src)
    fetch(perf,'SITHI-1.0-packages-'+p,'packages-'+p)
    package=Path("packages-"+p)
    assert (package/'commit.txt').read_text().strip()==src
    shutil.copyfile(package/'commit.txt',linux/'commit.txt')
    stems=['sithi-1.0-fedora46-x86_64'] if p=='fedora46' else ['SITHI-1.0-NixOS-x86_64','SITHI-1.0-linux-x64']
    for stem in stems:
        name=stem+('.rpm' if p=='fedora46' else '.tar.gz')
        assert (package/(stem+'.sha256')).read_bytes()==(folder/(stem+'.sha256')).read_bytes()
        assert digest(package/name)+'  '+name==(folder/(stem+'.sha256')).read_text().strip()
        for f in [name,stem+'.sha256']: shutil.copyfile(package/f,linux/f)
        shutil.copyfile(linux/name,assets/name)
    if p=='nixos':
        with tarfile.open(linux/'SITHI-1.0-linux-x64.tar.gz') as t:
            for entry in (folder/'installed.sha256').read_text().splitlines():
                sha,filename=entry.split()
                with t.extractfile("SITHI/"+filename) as f: assert hashlib.file_digest(f,'sha256').hexdigest()==sha

call(sys.executable, tools/'bundle.py',src,win,perf)
# Distribute a plain SHA256SUMS.txt covering the complete collection, including the combined zip.
(assets/'SITHI-1.0-all-platforms-x64.sha256').unlink()
call('git','-C',repo,'archive','--format=zip','--prefix=SITHI-1.0/','--output='+str((assets/'SITHI-1.0-source.zip').resolve()),src)
shutil.copyfile(Path("windows/SITHI.exe"),assets/'SITHI.exe')
portable=assets/'SITHI-1.0-win-x64.zip'
with zipfile.ZipFile(portable,'w',compression=zipfile.ZIP_DEFLATED) as z:
    for f in sorted(Path('windows').rglob('*')):
        if f.is_file():
            info=zipfile.ZipInfo(f.relative_to('windows').as_posix(),(2026,12,28,0,0,0))
            info.compress_type=zipfile.ZIP_DEFLATED
            info.external_attr=0o100644 << 16
            with f.open('rb') as source, z.open(info,'w') as dest: shutil.copyfileobj(source,dest)
with zipfile.ZipFile(portable) as z:
    assert z.testzip() is None
    with z.open('SITHI.exe') as exe: assert hashlib.file_digest(exe,'sha256').hexdigest()==os.environ['SITHI_EXE_SHA']
    assert any(n.startswith('Assets/Licenses/') for n in z.namelist())
with zipfile.ZipFile(assets/'SITHI-1.0-source.zip') as z:
    assert z.testzip() is None
    assert b'<Version>1.0</Version>' in z.read('SITHI-1.0/Directory.Build.props')
assert len(list(assets.iterdir()))==7
sums=''.join(digest(path)+'  '+path.name+'\n' for path in sorted(assets.iterdir()))
(assets/'SHA256SUMS.txt').write_text(sums)
print(sums)
