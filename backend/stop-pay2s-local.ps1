# Tắt thanh toán Pay2S local: dừng đúng API và tunnel do start-pay2s-local.ps1 chạy (đối chiếu đường dẫn trong command line).
# Đơn Pay2S đã tạo ở local vẫn tồn tại bên Pay2S; IPN của chúng sẽ không tới được cho đến khi bật lại.
# Sau đó chạy backend bình thường: dotnet run --project backend/src/SmartRent.Api --launch-profile http (Pay2S tắt).
$ErrorActionPreference = 'Stop'
$state = Join-Path $env:LOCALAPPDATA 'SmartRent/payments/pay2s-local.json'
if (-not (Test-Path -LiteralPath $state)) { Write-Host 'Pay2S local mode is not running.'; return }
$saved = Get-Content -LiteralPath $state -Raw | ConvertFrom-Json
$targets = @(
    @{ Id = [int]$saved.ApiProcessId; Path = 'SmartRent.Api' },
    @{ Id = [int]$saved.TunnelProcessId; Path = 'cloudflared' }
)
foreach ($target in $targets) {
    if ($target.Id -le 0) { continue }
    $process = Get-CimInstance Win32_Process -Filter ('ProcessId=' + $target.Id) -ErrorAction SilentlyContinue
    if ($process -and ([string]$process.CommandLine).IndexOf($target.Path, [StringComparison]::OrdinalIgnoreCase) -ge 0) { Stop-Process -Id $target.Id }
}
Remove-Item -LiteralPath $state -Force
Write-Host 'Pay2S local API and tunnel stopped.'
