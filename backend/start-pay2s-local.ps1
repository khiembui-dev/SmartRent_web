# Bật thanh toán Pay2S thật trên máy local để thử trước khi deploy.
# - Khóa và tài khoản nhận tiền đọc từ .NET User Secrets (configure-pay2s-local.ps1), không truyền qua tham số hay biến môi trường.
# - Mở Cloudflare Quick Tunnel HTTPS tới cổng 5081; cổng này chỉ nhận POST /api/v1/pay2s/ipn.
# - Pay2S gửi IPN về đúng ipnUrl của từng đơn nên đơn tạo ở local không ảnh hưởng production và ngược lại.
# Tắt: .\backend\stop-pay2s-local.ps1
param([switch]$SkipBuild)
$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'src/SmartRent.Api'
$bin = Join-Path $project 'bin/Debug/net10.0'
$dll = Join-Path $bin 'SmartRent.Api.dll'
$state = Join-Path $env:LOCALAPPDATA 'SmartRent/payments/pay2s-local.json'
New-Item -ItemType Directory -Path (Split-Path -Parent $state) -Force | Out-Null

$secretsPath = Join-Path $env:APPDATA 'Microsoft/UserSecrets/smartrent-api/secrets.json'
$secrets = if (Test-Path -LiteralPath $secretsPath) { [IO.File]::ReadAllText($secretsPath) | ConvertFrom-Json } else { New-Object psobject }
foreach ($key in @('Pay2S:PartnerCode','Pay2S:AccessKey','Pay2S:SecretKey','Pay2S:BankId','Pay2S:AccountNumber')) {
    if (-not $secrets.PSObject.Properties[$key] -or -not $secrets.PSObject.Properties[$key].Value) { throw ('Missing ' + $key + '. Run .\backend\configure-pay2s-local.ps1 first.') }
}
$secrets = $null

# Bản cloudflared chính thức cố định phiên bản, kiểm tra SHA-256 do Cloudflare công bố.
$version = '2026.11.0'
$sha256 = 'd5c1d82031da6253dcdcff64c944cd0fe063016edeb2e4fd088075fc9bd52d0a'
$toolFolder = Join-Path $env:LOCALAPPDATA ('SmartRent/tools/cloudflared/' + $version)
$cloudflared = Join-Path $toolFolder 'cloudflared.exe'
if (-not (Test-Path -LiteralPath $cloudflared)) {
    New-Item -ItemType Directory -Path $toolFolder -Force | Out-Null
    Invoke-WebRequest -UseBasicParsing -Uri ('https://github.com/cloudflare/cloudflared/releases/download/' + $version + '/cloudflared-windows-amd64.exe') -OutFile $cloudflared
}
if ((Get-FileHash -LiteralPath $cloudflared -Algorithm SHA256).Hash.ToLowerInvariant() -ne $sha256) { throw 'Cloudflared checksum mismatch. The downloaded file will not run.' }

function Test-Owned([int]$ProcessId, [string[]]$Paths) {
    if ($ProcessId -le 0) { return $false }
    $process = Get-CimInstance Win32_Process -Filter ('ProcessId=' + $ProcessId) -ErrorAction SilentlyContinue
    if (-not $process) { return $false }
    $line = [string]$process.CommandLine + ' ' + [string]$process.ExecutablePath
    foreach ($path in $Paths) { if ($line.IndexOf($path, [StringComparison]::OrdinalIgnoreCase) -ge 0) { return $true } }
    return $false
}

# Chỉ dừng API của chính project (dotnet run hoặc script này) trên 5080/5081; giữ PostgreSQL và dữ liệu.
$apiPaths = @('bin/Debug/net10.0/SmartRent.Api', 'bin\Debug\net10.0\SmartRent.Api')
foreach ($processId in @(Get-NetTCPConnection -LocalPort 5080,5081 -State Listen -ErrorAction SilentlyContinue | Select-Object -ExpandProperty OwningProcess -Unique)) {
    if (-not (Test-Owned $processId $apiPaths)) { throw 'Port 5080 or 5081 is used by a process outside this project.' }
    Stop-Process -Id $processId
}
Get-CimInstance Win32_Process -Filter "Name='dotnet.exe'" | Where-Object { $_.CommandLine -match 'run --project .*SmartRent\.Api' } | ForEach-Object { Stop-Process -Id $_.ProcessId -ErrorAction SilentlyContinue }
$previous = if (Test-Path -LiteralPath $state) { Get-Content -LiteralPath $state -Raw | ConvertFrom-Json } else { $null }
if ($previous -and (Test-Owned ([int]$previous.TunnelProcessId) @($cloudflared))) { Stop-Process -Id ([int]$previous.TunnelProcessId) }

if (-not $SkipBuild) {
    & dotnet build (Join-Path $PSScriptRoot 'SmartRent.sln') --no-restore -p:UseAppHost=false
    if ($LASTEXITCODE -ne 0) { throw 'Backend build failed.' }
}
if (-not (Test-Path -LiteralPath $dll)) { throw 'Backend DLL is missing; run without -SkipBuild.' }

$logs = Split-Path -Parent $state
$nonce = [Guid]::NewGuid().ToString('N')
$tunnelErrors = Join-Path $logs ('pay2s-tunnel-' + $nonce + '.err.log')
$tunnel = Start-Process -FilePath $cloudflared -ArgumentList @('tunnel','--no-autoupdate','--protocol','http2','--url','http://127.0.0.1:5081') `
    -WindowStyle Hidden -RedirectStandardOutput (Join-Path $logs ('pay2s-tunnel-' + $nonce + '.out.log')) -RedirectStandardError $tunnelErrors -PassThru
$origin = $null
$deadline = (Get-Date).AddSeconds(45)
while ((Get-Date) -lt $deadline) {
    $tunnel.Refresh()
    if ($tunnel.HasExited) { throw 'Cloudflare tunnel did not start. Check its local log.' }
    $log = if (Test-Path -LiteralPath $tunnelErrors) { Get-Content -LiteralPath $tunnelErrors -Raw } else { '' }
    if ($log -match 'https://[a-z0-9-]+\.trycloudflare\.com') { $origin = $Matches[0]; break }
    Start-Sleep -Milliseconds 400
}
if (-not $origin) { Stop-Process -Id $tunnel.Id -ErrorAction SilentlyContinue; throw 'Cloudflare did not return an HTTPS URL in time.' }
$ipnUrl = $origin + '/api/v1/pay2s/ipn'

# Chỉ cấu hình không bí mật đi qua biến môi trường của tiến trình con; khôi phục môi trường ngay sau khi chạy.
$overrides = [ordered]@{
    'ASPNETCORE_ENVIRONMENT' = 'Development'; 'Pay2S__Enabled' = 'true'; 'Pay2S__IpnUrl' = $ipnUrl
    # Pay2S bắt redirectUrl HTTPS: khách quay về qua tunnel rồi được chuyển tiếp sang frontend local.
    'Pay2S__ReturnBaseUrl' = $origin; 'Pay2S__IpnListenerReturnTo' = 'http://localhost:5174'
    'Pay2S__IpnListenerPort' = '5081'; 'ReverseProxy__TrustedProxies' = '127.0.0.1,::1'
}
$saved = @{}
foreach ($key in $overrides.Keys) { $saved[$key] = [Environment]::GetEnvironmentVariable($key, 'Process') }
try {
    foreach ($key in $overrides.Keys) { [Environment]::SetEnvironmentVariable($key, $overrides[$key], 'Process') }
    $api = Start-Process -FilePath dotnet -ArgumentList @(('"' + $dll + '"'),'--urls','http://127.0.0.1:5080;http://127.0.0.1:5081','--contentRoot',('"' + $project + '"')) `
        -WindowStyle Hidden -WorkingDirectory $project -RedirectStandardOutput (Join-Path $logs 'pay2s-api.out.log') -RedirectStandardError (Join-Path $logs 'pay2s-api.err.log') -PassThru
}
finally { foreach ($key in $overrides.Keys) { [Environment]::SetEnvironmentVariable($key, $saved[$key], 'Process') } }
@{ ApiProcessId = $api.Id; TunnelProcessId = $tunnel.Id; IpnUrl = $ipnUrl } | ConvertTo-Json | Set-Content -LiteralPath $state -Encoding UTF8

$healthy = $false
for ($attempt = 0; $attempt -lt 60; $attempt++) {
    if ($api.HasExited) { throw 'Backend did not start. Check pay2s-api.err.log in %LOCALAPPDATA%\SmartRent\payments.' }
    try { if ((Invoke-WebRequest -UseBasicParsing -Uri 'http://127.0.0.1:5080/api/v1/dev/database-check' -TimeoutSec 2).StatusCode -eq 200) { $healthy = $true; break } } catch { }
    Start-Sleep -Milliseconds 300
}
if (-not $healthy) { throw 'Backend database health check did not pass.' }
Write-Host 'Pay2S local payments enabled. API: http://127.0.0.1:5080 (frontend: http://localhost:5174)'
Write-Host ('IPN URL for orders created on this machine: ' + $ipnUrl)
Write-Host 'Keep this machine awake while testing. Stop with .\backend\stop-pay2s-local.ps1'
