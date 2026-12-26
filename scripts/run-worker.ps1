param(
    [string]$ListenHost = '0.0.0.0',
    [int]$Port = 8765,
    [string]$Root = (Resolve-Path "$PSScriptRoot\..").Path,
    [string]$Token = $env:DICT_WORKER_TOKEN
)
$ErrorActionPreference = 'Stop'
$py = Join-Path $Root '.runtime\python\python.exe'
if (-not (Test-Path $py)) { $py = 'python3.12' }
& $py (Join-Path $Root 'internal\sidecar\worker.py') --host $ListenHost --port $Port --models-root (Join-Path $Root 'models') --token $Token
