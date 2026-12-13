# Thu truyen file hai chieu giua Proto.cs (Windows) va Proto.java (Android) qua 127.0.0.1
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$work = "$root\build\test"
Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force "$work\classes", "$work\in", "$work\from-java", "$work\from-cs" | Out-Null

Add-Type -Path "$root\windows\Proto.cs", "$root\windows\Peers.cs"
& "$env:JAVA_HOME\bin\javac.exe" -encoding utf-8 -d "$work\classes" "$root\android\src\vn\spduy\lanshare\Proto.java" "$root\android\src\vn\spduy\lanshare\Peers.java" "$PSScriptRoot\Interop.java"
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
$cs = New-Object Peers "$work\cs-peers.txt", 'Laptop thu'
$javaBook = "$work\java-peers.txt"

# Java gui -> C# nhan
$listener = New-Object Net.Sockets.TcpListener ([Net.IPAddress]::Loopback), 46001
$listener.Start()
function Send-Java($pinCode, $book) {
    Start-Process "$env:JAVA_HOME\bin\java.exe" -PassThru -NoNewWindow -RedirectStandardError "$work\err.txt" `
        -ArgumentList "-cp `"$work\classes`" Interop send 46001 $pinCode `"$sample`" `"$book`""
}
function Receive-Cs { try { [Proto]::Receive((Accept-Client), 123456, "$work\from-java", $cs, $null) } catch { $null } }
function Count-Cs { @(Get-ChildItem "$work\from-java" -ErrorAction SilentlyContinue).Count }

$java = Send-Java 0 $javaBook; Receive-Cs | Out-Null; $java.WaitForExit()
Assert ((Count-Cs) -eq 0) 'Chua ghep doi, khong co PIN: tu choi'
$java = Send-Java 111111 $javaBook; Receive-Cs | Out-Null; $java.WaitForExit()
Assert (((Count-Cs) -eq 0) -and ((Get-Content -Raw "$work\err.txt") -match 'IOException')) 'Sai PIN bi tu choi'
$java = Send-Java 123456 $javaBook; $saved = Receive-Cs; $java.WaitForExit()
Assert (((Get-FileHash -LiteralPath $saved).Hash -eq $hash) -and ([IO.Path]::GetFileName($saved) -eq 'ảnh thử.bin')) "Java -> C# bang PIN"
Assert ($cs.All().Count -eq 1) 'C# da luu may Java'
$java = Send-Java 0 $javaBook; Receive-Cs | Out-Null; $java.WaitForExit()
Assert ((Count-Cs) -eq 2) 'Lan sau khong can PIN'

# C# gui -> Java nhan, khong PIN: dung chung khoa da ghep
function Receive-Java {
    Remove-Item "$work\out.txt" -ErrorAction SilentlyContinue
    $p = Start-Process "$env:JAVA_HOME\bin\java.exe" -PassThru -NoNewWindow -RedirectStandardOutput "$work\out.txt" -RedirectStandardError "$work\err2.txt" `
        -ArgumentList "-cp `"$work\classes`" Interop receive 46002 654321 `"$work\from-cs`" `"$javaBook`""
    for ($i = 0; $i -lt 100 -and -not (Select-String -Quiet ready "$work\out.txt" -ErrorAction SilentlyContinue); $i++) { Start-Sleep -Milliseconds 100 }
    $p
}
$java = Receive-Java
[Proto]::Send('127.0.0.1', 46002, 0, $named, $cs, $null)
$java.WaitForExit()
$got = Get-ChildItem "$work\from-cs" | Select-Object -First 1
Assert ((Get-FileHash -LiteralPath $got.FullName).Hash -eq $hash) "C# -> Java khong can PIN"

# Quen thiet bi thi phai nhap PIN lai
$cs.Forget($cs.All()[0].Id)
$java = Send-Java 0 $javaBook; Receive-Cs | Out-Null; $java.WaitForExit()
Assert ((Count-Cs) -eq 2) 'Da quen: khoa cu khong con dung duoc'
$listener.Stop()

Assert ([Proto]::SafeName('..\..\evil.exe') -eq 'evil.exe') 'Loai bo duong dan trong ten file'
Assert ([Proto]::SafeName('CON.txt') -eq '_CON.txt') 'Ten danh rieng cua Windows'
