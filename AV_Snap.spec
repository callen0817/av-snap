# Build on the target OS: python -m PyInstaller --noconfirm AV_Snap.spec
import os
import sys
from PyInstaller.utils.hooks import collect_all, collect_submodules

datas=[('logos','logos')]
binaries=[]
hiddenimports=collect_submodules('src')
for package in ['open3d','ifcopenshell','pye57','pyqtgraph','OpenGL','laspy','lazrs','pyproj']:
    data, binary, hidden = collect_all(package, filter_submodules=lambda name: not any(part in name.split(".") for part in ["examples", "tests", "ml"]))
    datas += data
    binaries += binary
    hiddenimports += hidden

a=Analysis(['launch.py'],pathex=['.'],binaries=binaries,datas=datas,hiddenimports=hiddenimports,
    excludes=['torch','tensorflow','tensorboard','bpy','PySide6','PyQt6','pytest','IPython','jupyterlab','notebook'],noarchive=False)

if sys.platform == 'win32':
    # PyQt5-Qt5 bundles an older 2020 msvcp140.dll that breaks Open3D's VS 2022 pybind DLL initialization.
    # Replace stale Qt5 copies with the modern System32 VC++ runtime and remove duplicate Qt5/bin CRT copies.
    _crt_dlls = {'msvcp140.dll', 'msvcp140_1.dll', 'msvcp140_2.dll', 'vcruntime140.dll', 'vcruntime140_1.dll', 'concrt140.dll', 'vcomp140.dll'}
    _sys32 = os.path.join(os.environ.get('SystemRoot', r'C:\Windows'), 'System32')
    _fixed_binaries = []
    for dest, src, kind in a.binaries:
        base = os.path.basename(dest).lower()
        dest_norm = dest.replace('\\', '/').lower()
        if base in _crt_dlls:
            if 'pyqt5/qt5/bin/' in dest_norm:
                continue
            sys_candidate = os.path.join(_sys32, os.path.basename(dest))
            if os.path.exists(sys_candidate):
                src = sys_candidate
        _fixed_binaries.append((dest, src, kind))
    a.binaries = _fixed_binaries

pyz=PYZ(a.pure)
_is_win = sys.platform == 'win32'
exe=EXE(pyz,a.scripts,[],exclude_binaries=True,name='AV_Snap',debug=False,
    icon='logos/av_snap.ico' if _is_win else 'logos/av_snap-01.png',
    bootloader_ignore_signals=False,strip=False,upx=False,console=not _is_win,disable_windowed_traceback=False)
coll=COLLECT(exe,a.binaries,a.datas,strip=False,upx=False,name='AV_Snap')
