#!/usr/bin/env python3
"""Tạo gói cập nhật từng tệp: make_packs.py <publish_dir> <edition> <version> <main_exe> <out_dir> <has_mcp>
Sinh: files_<edition>.json, <Ed>_app_<ver>.zip (tệp AnCAD + thư viện NuGet, nhẹ),
      AnCad_runtime_<hash>.zip (runtime .NET/WPF nặng, hiếm khi đổi), <Ed>_Full.zip (cài lần đầu)."""
import sys, os, re, json, hashlib, zipfile
src, edition, ver, main_exe, out, has_mcp = sys.argv[1:7]
has_mcp = has_mcp.lower() == 'true'
os.makedirs(out, exist_ok=True)
RT = re.compile(r'^(System\.|Microsoft\.(CSharp|VisualBasic|Win32|NETCore|Extensions|Bcl)|mscorlib|netstandard|WindowsBase|Presentation|UIAutomation|ReachFramework|D3DCompiler|PenImc|wpfgfx|vcruntime|msvcp|api-ms|ucrtbase|clr|coreclr|hostfxr|hostpolicy|mscor|createdump|Accessibility|DirectWriteForwarder|Windows\.|ucrt|concrt|vcomp|dbgshim|WindowsFormsIntegration|System$)', re.I)
def sha(p):
    h = hashlib.sha256()
    with open(p, 'rb') as f:
        for b in iter(lambda: f.read(1 << 20), b''): h.update(b)
    return h.hexdigest()
files = []
for root, _, names in os.walk(src):
    for n in names:
        full = os.path.join(root, n)
        rel = os.path.relpath(full, src).replace(os.sep, '/')
        if n.endswith('.pdb'): continue
        pack = 'runtime' if (RT.match(n) and not n.lower().startswith('ancad')) else 'app'
        files.append({'path': rel, 'size': os.path.getsize(full), 'sha256': sha(full), 'pack': pack})
files.sort(key=lambda f: f['path'])
rt_hash = hashlib.sha256(''.join(f"{f['path']}:{f['sha256']}" for f in files if f['pack']=='runtime').encode()).hexdigest()[:10]
ed_name = 'Standard' if edition == 'standard' else 'AI_MCP'
names = {'app': f'AnCad_{ed_name}_app_{ver}.zip', 'runtime': f'AnCad_runtime_{rt_hash}.zip'}
packs = []
for key in ('app', 'runtime'):
    zp = os.path.join(out, names[key])
    with zipfile.ZipFile(zp, 'w', zipfile.ZIP_DEFLATED, compresslevel=6) as z:
        for f in files:
            if f['pack'] == key: z.write(os.path.join(src, f['path']), f['path'])
    for f in files:
        if f['pack'] == key: f['pack'] = names[key]
    packs.append({'name': names[key], 'size': os.path.getsize(zp), 'sha256': sha(zp)})
with zipfile.ZipFile(os.path.join(out, f'AnCAD_{ed_name}_Full_Setup.zip'), 'w', zipfile.ZIP_DEFLATED, compresslevel=6) as z:
    for f in files: z.write(os.path.join(src, f['path']), f"AnCAD_{ed_name}/{f['path']}")
json.dump({'version': ver, 'edition': edition, 'hasMcp': has_mcp, 'mainExe': main_exe, 'packs': packs, 'files': files},
          open(os.path.join(out, f'files_{edition}.json'), 'w'), indent=1)
print(edition, 'files', len(files), [(p['name'], p['size']) for p in packs])
