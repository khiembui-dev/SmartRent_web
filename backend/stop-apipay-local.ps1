# Tắt chế độ ApiPay thật trên máy local: vô hiệu webhook RIÊNG của máy này, dừng tunnel và API do start-apipay-local.ps1 chạy.
# Không đụng webhook production. Sau đó chạy backend bình thường bằng dotnet run (ApiPay tắt).
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'tools/ApiPay.Local.psm1') -Force
$config = Read-ApiPayLocalConfig
$project = Join-Path $PSScriptRoot 'src/SmartRent.Api'
$dll = Join-Path $project 'bin/Debug/net10.0/SmartRent.Api.dll'
$cloudflared = Join-Path $env:LOCALAPPDATA 'SmartRent/tools/cloudflared/2026.11.0/cloudflared.exe'

if ($config.ProductionWebhookUrl -and $config.LocalWebhookId) {
    if ($config.LocalWebhookId -eq $config.WebhookId) { throw 'Local webhook ID equals the production webhook ID. Refusing to modify production.' }
    $body = @{ webhookUrl=$config.WebhookUrl; bankPublicIds=@($config.BankPublicId); isActive=$false; timeoutSeconds=10 }
    $null = Invoke-ApiPayClientRequest -Config $config -Path ('/v1/client/webhooks/' + $config.LocalWebhookId) -Method PATCH -Body $body
    Write-Host 'Local ApiPay webhook deactivated. Production webhook untouched.'
}

# Chỉ dừng đúng tiến trình mà script start đã chạy (đối chiếu đường dẫn trong command line).
foreach ($item in @(@{ Id=[int]$config.ApiProcessId; Path=$dll }, @{ Id=[int]$config.TunnelProcessId; Path=$cloudflared })) {
    if ($item.Id -le 0) { continue }
    $process = Get-CimInstance Win32_Process -Filter ('ProcessId=' + $item.Id) -ErrorAction SilentlyContinue
    if ($process -and $process.CommandLine -and $process.CommandLine.IndexOf($item.Path,[StringComparison]::OrdinalIgnoreCase) -ge 0) {
        Stop-Process -Id $item.Id
    }
}
$config.ApiProcessId = 0
$config.TunnelProcessId = 0
Save-ApiPayLocalConfig $config
Write-Host 'Local ApiPay API and tunnel stopped. Start the backend again with dotnet run (ApiPay disabled).'
