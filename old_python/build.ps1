# 将 sakura 打包为可双击运行的 Windows exe。
# 用法：
#   .\build.ps1            # 目录版，推荐（启动快，dist\sakura\sakura.exe）
#   .\build.ps1 -OneFile   # 单文件版（dist\sakura.exe，启动稍慢）
param([switch]$OneFile)

$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot

python -c "import PyInstaller" | Out-Null
if ($LASTEXITCODE -ne 0) {
    Write-Host "未安装 PyInstaller。请先执行：" -ForegroundColor Yellow
    Write-Host "  python -m pip install pyinstaller" -ForegroundColor Yellow
    exit 1
}

python tools\make_icon.py
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

# 以 sakura.spec 为唯一构建入口：spec 里的 excludes 会挡掉与项目无关、
# 但会被共用 Python 环境里的第三方库静态扫到的大体积依赖。
# 若改用 main.py 作为入口，PyInstaller 会重新生成 spec 并覆盖掉 excludes。
$pyinstallerArgs = @(
    "-m", "PyInstaller",
    "--noconfirm",
    "--clean",
    "sakura.spec"
)
if ($OneFile) { $env:SAKURA_ONEFILE = "1" } else { $env:SAKURA_ONEFILE = "0" }

python @pyinstallerArgs
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host ""
if ($OneFile) {
    Write-Host "打包完成：dist\sakura.exe" -ForegroundColor Green
} else {
    Write-Host "打包完成：dist\sakura\sakura.exe" -ForegroundColor Green
    Write-Host "分发时请复制整个 dist\sakura 文件夹。"
}
