# Chay bang quyen Administrator: go luat chan LanShare.exe va cho phep may trong cung mang noi bo ket noi vao
#Requires -RunAsAdministrator
$exe = Join-Path $PSScriptRoot 'LanShare.exe'
if (-not (Test-Path $exe)) { Write-Host "Khong thay $exe" -ForegroundColor Red; Read-Host 'Nhan Enter'; exit 1 }
Get-NetFirewallApplicationFilter | Where-Object { $_.Program -eq $exe } | Get-NetFirewallRule |
    Where-Object Direction -eq 'Inbound' | Remove-NetFirewallRule
New-NetFirewallRule -DisplayName 'LanShare' -Direction Inbound -Action Allow -Program $exe `
    -Profile Private,Public -RemoteAddress LocalSubnet | Out-Null
Write-Host 'Da cho phep LanShare trong mang noi bo.' -ForegroundColor Green
Read-Host 'Nhan Enter de dong'
