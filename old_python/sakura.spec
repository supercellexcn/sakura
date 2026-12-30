# -*- mode: python ; coding: utf-8 -*-

import os

# -OneFile 由 build.ps1 通过环境变量传入，让本文件保持为唯一构建配置来源。
onefile = os.environ.get('SAKURA_ONEFILE') == '1'

# 本机 Python 3.12 与其它 AI 项目共用环境，装着 torch / cv2 / onnxruntime 等。
# scipy、skimage 的可选兼容层会被 PyInstaller 静态扫到，hooks 进而把这些包
# 全量收进产物（约 600 MB），而 sakura 一行都没用到。项目实际只依赖
# Pillow / numpy / scipy / scikit-image / ImageHash / PyWavelets。
excluded_modules = [
    'torch', 'torchvision', 'torchaudio', 'functorch',
    'cv2', 'onnxruntime',
    'numba', 'llvmlite',
    'imageio', 'imageio_ffmpeg', 'moviepy',
    'matplotlib', 'mpl_toolkits',
    'tensorboard', 'tensorflow', 'pandas',
]

a = Analysis(
    ['main.py'],
    pathex=[],
    binaries=[],
    datas=[('app/resources/sakura.png', 'app/resources')],
    hiddenimports=[],
    hookspath=[],
    hooksconfig={},
    runtime_hooks=[],
    excludes=excluded_modules,
    noarchive=False,
    optimize=0,
)
pyz = PYZ(a.pure)

exe_options = dict(
    name='sakura',
    debug=False,
    bootloader_ignore_signals=False,
    strip=False,
    upx=True,
    console=False,
    disable_windowed_traceback=False,
    argv_emulation=False,
    target_arch=None,
    codesign_identity=None,
    entitlements_file=None,
    icon=['sakura.ico'],
)

if onefile:
    exe = EXE(
        pyz,
        a.scripts,
        a.binaries,
        a.datas,
        [],
        **exe_options
    )
else:
    exe = EXE(
        pyz,
        a.scripts,
        [],
        exclude_binaries=True,
        **exe_options
    )
    coll = COLLECT(
        exe,
        a.binaries,
        a.datas,
        strip=False,
        upx=True,
        upx_exclude=[],
        name='sakura',
    )
