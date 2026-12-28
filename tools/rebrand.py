# One-off rebrand helper: CleanView -> LookView, 干净看图软件 -> 专业看图.
# Run from the repository root on a checkout of CleanView's content.
import os

exts = {'.cs', '.axaml', '.csproj', '.slnx', '.props', '.config', '.md', '.ps1', '.yml', '.yaml', '.svg', '.json', '.manifest'}
repl = [
    ('CleanView', 'LookView'),
    ('cleanview', 'lookview'),
    ('CLEANVIEW', 'LOOKVIEW'),
    ('干净看图软件', '专业看图'),
    ('干净看图', '专业看图'),
    ('干净、轻快、开源无广告的看图器', '专业、轻快、开源无广告的看图器'),
]

def skip(dp):
    norm = dp.replace(os.sep, '/')
    return '.git' in dp.split(os.sep) or '.github/workflows' in norm

for dp, dn, fn in os.walk('.'):
    if skip(dp):
        continue
    for f in fn:
        p = os.path.join(dp, f)
        if f == '.gitignore' or os.path.splitext(f)[1].lower() in exts:
            try:
                s = open(p, encoding='utf-8').read()
            except UnicodeDecodeError:
                continue
            o = s
            for a, b in repl:
                s = s.replace(a, b)
            if s != o:
                open(p, 'w', encoding='utf-8', newline='').write(s)

names = []
for dp, dn, fn in os.walk('.'):
    if skip(dp):
        continue
    for n in dn + fn:
        if 'CleanView' in n:
            names.append(os.path.join(dp, n))
for p in sorted(names, key=lambda x: -x.count(os.sep)):
    new = os.path.join(os.path.dirname(p), os.path.basename(p).replace('CleanView', 'LookView'))
    os.rename(p, new)
    print('renamed', p, '->', new)

bp = 'build.ps1'
s = open(bp, encoding='utf-8').read()
anchor = '$iconSvg = Join-Path $root "assets\\app-icon.svg"'
assert anchor in s, 'icon anchor not found'
inject = anchor + '\n# Assets 目录可能不存在（app.ico/app.png 不入库），先生成目录再写入图标\nNew-Item -ItemType Directory -Force -Path (Split-Path $iconIco -Parent) | Out-Null'
if 'New-Item -ItemType Directory -Force -Path (Split-Path $iconIco -Parent)' not in s:
    s = s.replace(anchor, inject, 1)
    open(bp, 'w', encoding='utf-8', newline='').write(s)
print('rebrand done')
