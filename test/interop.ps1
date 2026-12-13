# Thu truyen file hai chieu giua Proto.cs (Windows) va Proto.java (Android) qua 127.0.0.1
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$work = "$root\build\test"
Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force "$work\classes", "$work\in", "$work\from-java", "$work\from-cs" | Out-Null

Add-Type -TypeDefinition (Get-Content -Raw -Encoding UTF8 "$root\windows\Proto.cs")
& "$env:JAVA_HOME\bin\javac.exe" -encoding utf-8 -d "$work\classes" "$root\android\src\vn\spduy\lanshare\Proto.java" "$PSScriptRoot\Interop.java"
if ($LASTEXITCODE -ne 0) { throw 'javac failed' }

$sample = "$work\in\sample.bin"
$bytes = New-Object byte[] (5MB)
(New-Object Random 1).NextBytes($bytes)
[IO.File]::WriteAllBytes($sample, $bytes)
$hash = (Get-FileHash $sample).Hash
$named = "$work\in\ảnh thử.bin"
Copy-Item $sample $named

function Assert($ok, $what) { if (-not $ok) { throw "FAIL: $what" }; "OK   $what" }

function Accept-Client {
    $task = $listener.AcceptTcpClientAsync()
    if (-not $task.Wait(15000)) { throw "Java khong ket noi: $(Get-Content -Raw "$work\err.txt")" }
    $task.Result
}

# Java gui -> C# nhan
$listener = New-Object Net.Sockets.TcpListener ([Net.IPAddress]::Loopback), 46001
$listener.Start()
function Send-Java($pinCode) {
    Start-Process "$env:JAVA_HOME\bin\java.exe" -PassThru -NoNewWindow -RedirectStandardError "$work\err.txt" `
        -ArgumentList "-cp `"$work\classes;.`" -Dfile.encoding=UTF-8 Interop send 46001 $pinCode `"$sample`""
}
$java = Send-Java 123456
$saved = [Proto]::Receive((Accept-Client), 123456, "$work\from-java", $null)
$java.WaitForExit()
Assert (((Get-FileHash -LiteralPath $saved).Hash -eq $hash) -and ([IO.Path]::GetFileName($saved) -eq 'ảnh thử.bin')) "Java -> C#: $([IO.Path]::GetFileName($saved))"

# Sai PIN phai bi tu choi va khong tao file
$java = Send-Java 111111
try { [Proto]::Receive((Accept-Client), 123456, "$work\from-java", $null) | Out-Null } catch {}
$java.WaitForExit()
Assert (((Get-ChildItem "$work\from-java").Count -eq 1) -and ((Get-Content -Raw "$work\err.txt") -match 'IOException')) 'Sai PIN bi tu choi'
$listener.Stop()

# C# gui -> Java nhan
$java = Start-Process "$env:JAVA_HOME\bin\java.exe" -PassThru -NoNewWindow -RedirectStandardOutput "$work\out.txt" `
    -ArgumentList "-cp `"$work\classes`" Interop receive 46002 654321 `"$work\from-cs`""
for ($i = 0; $i -lt 100 -and -not (Select-String -Quiet ready "$work\out.txt" -ErrorAction SilentlyContinue); $i++) { Start-Sleep -Milliseconds 100 }
[Proto]::Send('127.0.0.1', 46002, 654321, $named, $null)
$java.WaitForExit()
$got = Get-ChildItem "$work\from-cs" | Select-Object -First 1
Assert ((Get-FileHash -LiteralPath $got.FullName).Hash -eq $hash) "C# -> Java: $($got.Name)"

Assert ([Proto]::SafeName('..\..\evil.exe') -eq 'evil.exe') 'Loai bo duong dan trong ten file'
Assert ([Proto]::SafeName('CON.txt') -eq '_CON.txt') 'Ten danh rieng cua Windows'
