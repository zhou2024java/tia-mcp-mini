# Double-click install.cmd: get the exe, then let the exe set itself up.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$exe = Join-Path $root 'dist\tia-mcp-mini.exe'
if (-not (Test-Path $exe)) { $exe = Join-Path $root 'tia-mcp-mini.exe' }
if (-not (Test-Path $exe)) {
    Write-Host 'Downloading ready-made exe...'
    try {
        $rel = Invoke-RestMethod 'https://api.github.com/repos/zhou2024java/tia-mcp-mini/releases/latest'
        $asset = $rel.assets | Where-Object { $_.name -eq 'tia-mcp-mini.exe' } | Select-Object -First 1
        if (-not $asset) { throw 'no exe in release' }
        Invoke-WebRequest $asset.browser_download_url -OutFile $exe
    } catch {
        Write-Host 'No ready-made exe published yet. Double-click build-release.cmd first, then run me again.'
        Read-Host 'Press Enter to exit'; exit 1
    }
}
& $exe --setup
Read-Host 'Press Enter to exit'
