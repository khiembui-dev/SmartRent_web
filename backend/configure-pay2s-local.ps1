# Lưu cấu hình Pay2S vào .NET User Secrets của backend (%APPDATA%\Microsoft\UserSecrets\smartrent-api\secrets.json).
# Không ghi khóa vào repo, .env, tham số tiến trình hay màn hình. Nhấn Enter để giữ giá trị đang có.
# Chạy trong cửa sổ PowerShell riêng: .\backend\configure-pay2s-local.ps1
param([string]$DefaultBankId = 'MBB')
$ErrorActionPreference = 'Stop'
$path = Join-Path $env:APPDATA 'Microsoft/UserSecrets/smartrent-api/secrets.json'
New-Item -ItemType Directory -Path (Split-Path -Parent $path) -Force | Out-Null
$secrets = if (Test-Path -LiteralPath $path) { [IO.File]::ReadAllText($path) | ConvertFrom-Json } else { New-Object psobject }

function Get-Current([string]$Name) { $p = $secrets.PSObject.Properties[$Name]; if ($p) { [string]$p.Value } else { '' } }
function Read-Plain([string]$Prompt, [string]$Current) {
    $value = Read-Host ($Prompt + $(if ($Current) { ' [' + $Current + ']' } else { '' }))
    if ($value) { return $value.Trim() } else { return $Current }
}
function Read-Hidden([string]$Prompt, [string]$Name) {
    $secure = Read-Host ($Prompt + $(if (Get-Current $Name) { ' (hidden, Enter = keep current)' } else { ' (hidden)' })) -AsSecureString
    try { $value = [Net.NetworkCredential]::new('', $secure).Password.Trim() } finally { $secure.Dispose() }
    if ($value) { return $value } else { return (Get-Current $Name) }
}

$partner = Read-Plain 'Pay2S Partner code' (Get-Current 'Pay2S:PartnerCode')
$access = Read-Hidden 'Pay2S Access key' 'Pay2S:AccessKey'
$secret = Read-Hidden 'Pay2S Secret key' 'Pay2S:SecretKey'
$bankDefault = if (Get-Current 'Pay2S:BankId') { Get-Current 'Pay2S:BankId' } else { $DefaultBankId }
$bank = (Read-Plain 'Bank id (MBB, VCB, TCB, ACB, BIDV, CTG, TPB)' $bankDefault).ToUpperInvariant()
$account = Read-Plain 'Receiving account number linked in Pay2S' (Get-Current 'Pay2S:AccountNumber')
$sandboxAnswer = Read-Plain 'Are these Pay2S sandbox (demo) keys? y/N' $(if ((Get-Current 'Pay2S:Sandbox') -eq 'true') { 'y' } else { 'n' })

if (-not $partner -or $partner.Length -gt 64) { throw 'Partner code is required.' }
if (-not $access -or -not $secret) { throw 'Access key and secret key are required.' }
if ($bank -notmatch '^[A-Z0-9]{2,20}$') { throw 'Bank id must be a Pay2S bank code such as MBB.' }
if ($account -notmatch '^[A-Za-z0-9]{4,40}$') { throw 'Account number must be 4-40 letters or digits.' }

$values = [ordered]@{
    'Pay2S:PartnerCode' = $partner; 'Pay2S:AccessKey' = $access; 'Pay2S:SecretKey' = $secret
    'Pay2S:BankId' = $bank; 'Pay2S:AccountNumber' = $account
    'Pay2S:Sandbox' = $(if ($sandboxAnswer -match '^(y|yes|c|co)$') { 'true' } else { 'false' })
}
foreach ($key in $values.Keys) { $secrets | Add-Member -NotePropertyName $key -NotePropertyValue $values[$key] -Force }
# Ghi qua file tạm rồi thay thế để không làm hỏng secrets.json đang có nếu bị ngắt giữa chừng.
$temporary = $path + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
[IO.File]::WriteAllText($temporary, ($secrets | ConvertTo-Json -Depth 10), (New-Object Text.UTF8Encoding $false))
Move-Item -LiteralPath $temporary -Destination $path -Force
$access = $null; $secret = $null
Write-Host 'Pay2S configuration saved to .NET User Secrets (smartrent-api). Run .\backend\start-pay2s-local.ps1 to test payments locally.'
