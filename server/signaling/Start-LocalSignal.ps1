[CmdletBinding()]
param(
    [ValidateRange(1024, 65535)]
    [int]$Port = 8765,
    [string]$PhpPath,
    [string]$StateDirectory = (Join-Path $env:LOCALAPPDATA 'Tarsnezet/PrivatJelzesiProba')
)

$ErrorActionPreference = 'Stop'

if (!$PhpPath) {
    $portablePhp = Join-Path $env:TEMP 'Tarsnezet-php-8.2.36/php.exe'
    if (Test-Path -LiteralPath $portablePhp -PathType Leaf) {
        $PhpPath = $portablePhp
    } else {
        $phpCommand = Get-Command php.exe -ErrorAction SilentlyContinue
        if (!$phpCommand) {
            throw 'PHP 8.2+ is required. Supply the location of php.exe with -PhpPath.'
        }
        $PhpPath = $phpCommand.Source
    }
}

New-Item -ItemType Directory -Force -Path $StateDirectory | Out-Null
$publicDirectory = Join-Path $PSScriptRoot 'public'
$stateFile = Join-Path (Resolve-Path -LiteralPath $StateDirectory).Path 'signals.json'

$random = [Security.Cryptography.RandomNumberGenerator]::Create()
try {
    $bytes = New-Object byte[] 32
    $random.GetBytes($bytes)
    $invite = [BitConverter]::ToString($bytes).Replace('-', '').ToLowerInvariant()
} finally {
    $random.Dispose()
}

$hash = [Security.Cryptography.SHA256]::Create()
try {
    $digest = [BitConverter]::ToString($hash.ComputeHash([Text.Encoding]::ASCII.GetBytes($invite)))
} finally {
    $hash.Dispose()
}

$previousState = $env:TARSNEZET_LOCAL_STATE
$previousHash = $env:TARSNEZET_ENROLLMENT_HASH
try {
    $env:TARSNEZET_LOCAL_STATE = $stateFile
    $env:TARSNEZET_ENROLLMENT_HASH = $digest.Replace('-', '').ToLowerInvariant()
    Write-Host "Helyi cim: http://127.0.0.1:$Port/index.php"
    Write-Host "Belepesi kulcs: $invite"
    Write-Host 'A helyi szerver leallitasa: Ctrl+C'
    & $PhpPath -S "127.0.0.1:$Port" -t $publicDirectory
    if ($LASTEXITCODE -ne 0) {
        throw "PHP server stopped with exit code $LASTEXITCODE."
    }
} finally {
    [Environment]::SetEnvironmentVariable('TARSNEZET_LOCAL_STATE', $previousState, 'Process')
    [Environment]::SetEnvironmentVariable('TARSNEZET_ENROLLMENT_HASH', $previousHash, 'Process')
}
