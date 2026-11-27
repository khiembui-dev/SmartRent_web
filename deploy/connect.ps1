param([string]$Command, [string]$CommandFile, [string[]]$Put, [string[]]$Get)
$ErrorActionPreference='Stop'
$folder=Join-Path $env:LOCALAPPDATA 'SmartRent/deploy'
$path=Join-Path $folder 'hhmkk.credentials.clixml'
if (-not (Test-Path -LiteralPath $path)) {
    New-Item -ItemType Directory -Path $folder -Force | Out-Null
    $hostName=Read-Host 'VPS host'
    $username=Read-Host 'SSH user'
    $password=Read-Host 'SSH password (hidden)' -AsSecureString
    @{Host=$hostName;User=$username;Password=$password} | Export-Clixml -LiteralPath $path
}
$config=Import-Clixml -LiteralPath $path
$previous=[Environment]::GetEnvironmentVariable('SMARTRENT_VPS_PASSWORD','Process')
$pointer=[Runtime.InteropServices.Marshal]::SecureStringToBSTR($config.Password)
try {
    $env:SMARTRENT_VPS_PASSWORD=[Runtime.InteropServices.Marshal]::PtrToStringBSTR($pointer)
    $arguments=@((Join-Path $PSScriptRoot 'tools/ssh.py'),'--host',$config.Host,'--user',$config.User)
    if ($Command) { $arguments+=@('--command-base64',[Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($Command))) }
    if ($CommandFile) { $arguments+=@('--command-file',$CommandFile) }
    if ($Put) { $arguments+=@('--put')+$Put }
    if ($Get) { $arguments+=@('--get')+$Get }
    & python @arguments
    if ($LASTEXITCODE -ne 0) { throw 'VPS operation did not complete.' }
}
finally {
    [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($pointer)
    [Environment]::SetEnvironmentVariable('SMARTRENT_VPS_PASSWORD',$previous,'Process')
}
