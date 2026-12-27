# 双击 install.cmd 就这一步：拿到 exe，然后让 exe 自己一键准备。
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$exe = Join-Path $root 'dist\tia-mcp-mini.exe'
if (-not (Test-Path $exe)) { $exe = Join-Path $root 'tia-mcp-mini.exe' }
if (-not (Test-Path $exe)) {
    Write-Host '下载现成 exe...'
    try {
        $rel = Invoke-RestMethod 'https://api.github.com/repos/zhou2024java/tia-mcp-mini/releases/latest'
        $asset = $rel.assets | Where-Object { $_.name -eq 'tia-mcp-mini.exe' } | Select-Object -First 1
        if (-not $asset) { throw 'no exe in release' }
        Invoke-WebRequest $asset.browser_download_url -OutFile $exe
    } catch {
        Write-Host '还没发布现成 exe，先双击 build-release.cmd 编译一次，再双击我。'
        Read-Host '按回车退出'; exit 1
    }
}
& $exe --setup
Read-Host '按回车退出'
