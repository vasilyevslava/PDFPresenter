"""Check both native build directories and prepare a local review kit after ISCC."""
import hashlib
import json
from pathlib import Path
import re
import shutil
import struct
import subprocess

root = Path(__file__).resolve().parents[2]
src = root / 'artifacts/native'
out = root / 'Релизы/ПСИ-0.2.0'
dump = src / 'llvm-mingw-20261215-ucrt-macos-universal/bin/llvm-objdump'
setup = src / 'PDFPresenter-0.2.0-Windows-Setup.exe'
allowed = {'advapi32', 'gdi32', 'kernel32', 'shell32', 'user32', 'comdlg32', 'dwmapi', 'ole32'}


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def inspect(path, machine):
    data = path.read_bytes()
    pe = struct.unpack_from('<I', data, 60)[0]
    opt = pe + 24
    if (data[pe:pe+4] != b'PE\0\0' or struct.unpack_from('<H', data, pe+4)[0] != machine
            or struct.unpack_from('<H', data, opt)[0] != 0x20b
            or any(data[opt+112+14*8:opt+112+15*8])):
        raise ValueError(f'Unexpected PE architecture or CLR header in {path}')
    headers = subprocess.check_output([dump, '-p', path], text=True)
    deps = re.findall(r'DLL Name:\s*(\S+)', headers.partition('Export Table:')[0].lower(), re.I)
    if not deps or any(name.removesuffix('.dll') not in allowed and
                       not name.startswith('api-ms-win-crt-') for name in deps):
        raise ValueError(f'Unexpected imports in {path}: {deps}')
    print(path.relative_to(src), len(data), 'bytes, native,', len(deps), 'system imports')
    return [{'alg': 'SHA-256', 'content': digest(path)}]


reports = {}
for cpu, machine in [('x64', 0x8664), ('arm64', 0xaa64)]:
    folder = src / cpu
    app = dict(type='application', name='PDFPresenter', version='0.2.0',
               hashes=inspect(folder / 'PdfPresenter.exe', machine))
    app['bom-ref'] = 'app-' + cpu
    pdf = dict(type='library', name='pdfium.dll', version='160.0.8193',
               purl='pkg:nuget/bblanchon.PDFium.Win32@160.0.8193',
               hashes=inspect(folder / 'pdfium.dll', machine))
    pdf['bom-ref'] = 'pdfium-' + cpu
    toolchain = {'type': 'library', 'name': 'LLVM-MinGW static libraries',
                 'version': '20261215', 'bom-ref': 'llvm-mingw',
                 'description': 'libc++, libc++abi, compiler-rt, libunwind, MinGW-w64 CRT'}
    reports[cpu] = dict(bomFormat='CycloneDX', specVersion='1.6', version=1,
                        metadata=dict(component=app, properties=[
                            dict(name='installer:sha256', value=digest(setup)),
                            dict(name='installer:compiler', value='Inno Setup 6.7.4')]),
                        components=[pdf, toolchain],
                        dependencies=[{'ref': app['bom-ref'], 'dependsOn': [pdf['bom-ref'], 'llvm-mingw']}])

notices = src / 'notices'
if any(f.suffix.lower() != '.txt' for f in notices.rglob('*') if f.is_file()):
    raise ValueError('Unexpected notice payload')
out.mkdir(parents=True, exist_ok=True)
shutil.copy2(setup, out / setup.name)
shutil.copytree(notices, out / 'notices', dirs_exist_ok=True)
for cpu, report in reports.items():
    (out / f'SBOM-win-{cpu}.cdx.json').write_text(json.dumps(report, indent=2) + '\n')
shutil.copy2(Path(__file__).with_name('NATIVE.md'), out / 'ПСИ.md')
sums = out / 'SHA256SUMS.txt'
sums.write_text(''.join(f'{digest(f)}  {f.relative_to(out)}\n' for f in sorted(out.rglob('*'))
                        if f.is_file() and f != sums))
print(setup.name, digest(setup))
