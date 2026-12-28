"""Run only after both audit reports and both paired stages have been independently verified."""
import hashlib, json, os, re, sys, tarfile, zipfile
from pathlib import Path
src, win_id, perf_id = sys.argv[1:]
assert re.fullmatch('[a-f0-9]{40}',src) and win_id.isnumeric() and perf_id.isnumeric()
win=Path("windows")
checks=Path("windows-checks/windows-validation")
linux=Path("final-packages")
for z, expected in [('windows','SITHI-1.0-win-x64'), ('windows-checks','windows-validation')]:
    a=json.loads(Path(z+'.metadata.json').read_text())
    assert a['name']==expected and a['workflow_run']['head_sha']==src and str(a['workflow_run']['id'])==win_id
    with open(z+'.zip','rb') as f: assert 'sha256:'+hashlib.file_digest(f,'sha256').hexdigest()==a['digest']
    with zipfile.ZipFile(z+'.zip') as b:
        for i in b.infolist():
            if not i.is_dir(): assert (Path(z)/i.filename).read_bytes()==b.read(i)
        assert set(p.relative_to(z).as_posix() for p in Path(z).rglob('*') if p.is_file())=={i.filename for i in b.infolist() if not i.is_dir()}
def digest(p):
    with p.open('rb') as f: return hashlib.file_digest(f,'sha256').hexdigest()
assert digest(win/'SITHI.exe')==json.loads((checks/'portable.json').read_text(encoding="utf-8-sig"))["Hash"].lower()
assert (win/'SITHI.exe').read_bytes()[:2]==b'MZ'
assert '93/93 passed' in (checks/'engine.log').read_text(encoding='utf-8-sig')
assert (checks/'wpf.log').read_text(encoding='utf-8-sig').count('PASS ')>=37
v=json.loads((checks/'version.json').read_text(encoding="utf-8-sig"))
assert v['ProductName']=='SITHI' and v['ProductVersion'].split('+')[0]=='1.0'
files={'Windows-x64/'+p.relative_to(win).as_posix():p for p in win.rglob('*') if p.is_file()}
assert (linux/'commit.txt').read_text().strip()==src
for dest,stem,ext in [('Fedora-46','sithi-1.0-fedora46-x86_64','.rpm'),('NixOS','SITHI-1.0-NixOS-x86_64','.tar.gz'),('Linux-x64','SITHI-1.0-linux-x64','.tar.gz')]:
    artifact=linux/(stem+ext)
    assert (linux/(stem+'.sha256')).read_text().strip()==digest(artifact)+'  '+artifact.name
    files[dest+'/'+artifact.name]=artifact
with tarfile.open(linux/'SITHI-1.0-NixOS-x86_64.tar.gz') as n:
    member=n.extractfile("SITHI-NixOS/SITHI-1.0-linux-x64.tar.gz")
    assert hashlib.file_digest(member,'sha256').hexdigest()==digest(linux/'SITHI-1.0-linux-x64.tar.gz')
    assert n.getmember("SITHI-NixOS/flake.lock").size
with tarfile.open(linux/'SITHI-1.0-linux-x64.tar.gz') as t:
    assert t.getmember('SITHI/SITHI').mode & 0o111
    doc=t.extractfile('SITHI/README.md').read()
manifest=f"""SITHI • 1.0 • x86_64
Распакуйте ZIP и выберите одну папку. Сборки без цифровой подписи.
Закройте предыдущий экземпляр. Для первой проверки используйте две временные папки.

Windows-x64  Запустите SITHI.exe из распакованной папки, оставив Assets рядом.
Linux-x64    Распакуйте tar.gz и запустите ./SITHI/SITHI
Fedora-46    sudo dnf install ./sithi-1.0-fedora46-x86_64.rpm
             Запуск через меню или командой sithi. Проверено на Rawhide.
NixOS        Распакуйте tar.gz и откройте каталог SITHI-NixOS.
             С включёнными flakes выполните nix profile add . и запустите sithi.
             Для первого запуска нужен интернет. Используются пакеты NixOS 26.11.

В Linux нужны X11 или XWayland. Подробности в Linux.md.
Приложение хранит настройки отдельно от каталога программы. Не удаляйте их при обновлении.
Настройки Windows можно экспортировать и импортировать. Перед запуском укажите пути Linux.

Исходник https://github.com/grigorywork/SINH/tree/{src}
Windows https://github.com/grigorywork/SINH/actions/runs/{win_id}
Linux https://github.com/grigorywork/SINH/actions/runs/{perf_id}
"""
extra={'README.txt':manifest.encode('utf-8-sig'),'Linux.md':doc}
sums={k:digest(f) for k,f in files.items()}
sums.update({k:hashlib.sha256(v).hexdigest() for k,v in extra.items()})
extra['SHA256SUMS.txt']=''.join(f'{v}  {k}\n' for k,v in sorted(sums.items())).encode()
out=Path('assets/SITHI-1.0-all-platforms-x64.zip')
out.parent.mkdir(parents=True,exist_ok=True)
assert not out.exists()
temp=out.with_suffix('.partial')
with zipfile.ZipFile(temp,'w') as archive:
    for name,file in sorted(files.items()):
        item=zipfile.ZipInfo(name, (2026,12,28,0,0,0))
        item.compress_type=zipfile.ZIP_DEFLATED if name.startswith('Windows-x64/') else zipfile.ZIP_STORED
        item.external_attr=0o100644 << 16
        with archive.open(item, 'w') as dst, file.open('rb') as f:
            import shutil
            shutil.copyfileobj(f,dst)
    for name,body in extra.items(): archive.writestr(zipfile.ZipInfo(name, (2026,12,28,0,0,0)),body)
with zipfile.ZipFile(temp) as archive:
    assert len(archive.namelist())==len(sums)+1
    for name,sha in sums.items():
        with archive.open(name) as f: assert hashlib.file_digest(f,'sha256').hexdigest()==sha
temp.rename(out)
line=f'{digest(out)}  {out.name}\n'
out.with_suffix('.sha256').write_text(line)
print(out, out.stat().st_size, line)
