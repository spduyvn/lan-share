# Tao ma QR bang windows/Qr.cs, kiem tra ma tran, roi thu bo doc Android tren anh gia lap
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$work = "$env:TEMP\lanshare-qr"
Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force "$work\classes" | Out-Null

Add-Type -Path "$root\windows\Qr.cs", "$root\windows\L.cs" -ReferencedAssemblies System.Drawing
$qr = [AppDomain]::CurrentDomain.GetAssemblies() | ForEach-Object { $_.GetType('Qr') } | Where-Object { $_ } | Select-Object -First 1
$i = 0
$list = foreach ($text in 'http://10.0.0.2:45456/#p=100000', 'http://192.168.100.7:45456/#p=482915', ('http://192.168.100.200:45456/#p=482915&w=0123456789abcdef0123456789abcdef'), ('x' * 40), ('y' * 70), ('z' * 106)) {
    $m = $qr.GetMethod('Encode').Invoke($null, @($text))
    $n = $m.GetLength(0)
    $(for ($y = 0; $y -lt $n; $y++) { -join (0..($n - 1) | ForEach-Object { if ($m[$_, $y]) { '1' } else { '0' } }) }) | Set-Content "$work\qr$i.txt"
    python "$PSScriptRoot\qr-check.py" "$work\qr$i.txt" $text | Out-Host
    "qr$i`t$text"; $i++
}
$list | Set-Content "$work\list.txt"
python "$PSScriptRoot\qr-images.py" $work "$work\list.txt"
& "$env:JAVA_HOME\bin\javac.exe" -encoding utf-8 -d "$work\classes" "$root\android\src\vn\spduy\lanshare\QrReader.java" "$PSScriptRoot\QrTest.java"
if ($LASTEXITCODE -ne 0) { throw 'javac failed' }
& "$env:JAVA_HOME\bin\java.exe" -cp "$work\classes" QrTest "$work\cases.txt"
