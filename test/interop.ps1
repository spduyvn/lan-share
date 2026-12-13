# Thu truyen hai chieu giua Proto.cs (Windows) va Proto.java (Android) qua 127.0.0.1
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$work = "$env:TEMP\lanshare-test"
Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force "$work\classes", "$work\in", "$work\from-java", "$work\from-cs" | Out-Null

Add-Type -Path "$root\windows\Proto.cs", "$root\windows\Peers.cs" -ReferencedAssemblies System.Core
& "$env:JAVA_HOME\bin\javac.exe" -encoding utf-8 -d "$work\classes" "$root\android\src\vn\spduy\lanshare\Proto.java" "$root\android\src\vn\spduy\lanshare\Peers.java" "$PSScriptRoot\Interop.java"
if ($LASTEXITCODE -ne 0) { throw 'javac failed' }

$sample = "$work\in\sample.bin"
$bytes = New-Object byte[] (5MB)
(New-Object Random 1).NextBytes($bytes)
[IO.File]::WriteAllBytes($sample, $bytes)
$hash = (Get-FileHash $sample).Hash

# Chuoi co dau duoc ghep tu ma ky tu de file nay khong phu thuoc bang ma
function U($s) { [Text.RegularExpressions.Regex]::Unescape($s) }
$folderName = U 'Th\u01b0 m\u1ee5c'
$fileName = U '\u1ea3nh th\u1eed.bin'

function Assert($ok, $what) { if (-not $ok) { throw "FAIL: $what $(Get-Content -Raw "$work\err.txt" -ErrorAction SilentlyContinue)" }; "OK   $what" }

$cs = New-Object Peers "$work\cs-peers.txt", 'Laptop'
$javaBook = "$work\java-peers.txt"
$listener = New-Object Net.Sockets.TcpListener ([Net.IPAddress]::Loopback), 46001
$listener.Start()
function Send-Java($pinCode, $extra) {
    Start-Process "$env:JAVA_HOME\bin\java.exe" -PassThru -NoNewWindow -RedirectStandardError "$work\err.txt" `
        -ArgumentList "-cp `"$work\classes`" Interop send 46001 $pinCode `"$sample`" `"$javaBook`" $extra"
}
function Receive-Cs {
    $task = $listener.AcceptTcpClientAsync()
    if (-not $task.Wait(15000)) { throw "Java khong ket noi: $(Get-Content -Raw "$work\err.txt")" }
    try { [Proto]::Receive($task.Result, 123456, "$work\from-java", $cs, (New-Object Job)) }
    catch { Write-Host "     (tu choi: $($_.Exception.InnerException.Message))" }
}
function Count-Cs { @(Get-ChildItem "$work\from-java" -Recurse -File -ErrorAction SilentlyContinue).Count }

$java = Send-Java 0; Receive-Cs | Out-Null; $java.WaitForExit()
Assert ((Count-Cs) -eq 0) 'Chua ghep doi, khong co PIN: tu choi'
$java = Send-Java 111111; Receive-Cs | Out-Null; $java.WaitForExit()
Assert ((Count-Cs) -eq 0) 'Sai PIN bi tu choi'
$java = Send-Java 123456; $got = Receive-Cs; $java.WaitForExit()
Assert ((Get-FileHash -LiteralPath $got.Path).Hash -eq $hash) 'Java -> C# ma hoa, ghep bang PIN'
Assert ($got.Path -eq "$work\from-java\$folderName\$fileName") 'Giu thu muc, bo ".." va giu ten co dau'
Assert ($cs.All().Count -eq 1) 'C# da luu may Java'
$java = Send-Java 0 'text'; $got = Receive-Cs; $java.WaitForExit()
Assert ($got.Text -eq (U 'Xin ch\u00e0o https://example.com')) 'Van ban, lan sau khong can PIN'

function Receive-Java {
    Remove-Item "$work\out.txt" -ErrorAction SilentlyContinue
    $p = Start-Process "$env:JAVA_HOME\bin\java.exe" -PassThru -NoNewWindow -RedirectStandardOutput "$work\out.txt" -RedirectStandardError "$work\err.txt" `
        -ArgumentList "-cp `"$work\classes`" Interop receive 46002 654321 `"$work\from-cs`" `"$javaBook`""
    for ($i = 0; $i -lt 100 -and -not (Select-String -Quiet ready "$work\out.txt" -ErrorAction SilentlyContinue); $i++) { Start-Sleep -Milliseconds 100 }
    $p
}
function Send-Cs($kind, $name, [byte[]]$data, $job) {
    $stream = New-Object IO.MemoryStream (, $data)
    [Proto]::Send('127.0.0.1', 46002, 0, $kind, $name, $stream, $data.Length, $cs, $job) | Out-Null
}
$java = Receive-Java
$job = New-Object Job
Send-Cs 0 "$folderName/con/$fileName" $bytes $job
$java.WaitForExit()
$file = Get-ChildItem "$work\from-cs" -Recurse -File | Select-Object -First 1
Assert ((Get-FileHash -LiteralPath $file.FullName).Hash -eq $hash) 'C# -> Java khong can PIN'
Assert (($file.FullName -like '*\*\con\*') -and ($job.Done -eq $bytes.Length)) 'Thu muc con va dem tien do'

$java = Receive-Java
$message = U 'G\u1eedi t\u1eeb laptop'
Send-Cs 1 '' ([Text.Encoding]::UTF8.GetBytes($message)) (New-Object Job)
$java.WaitForExit()
Assert ((Get-Content -Raw -Encoding UTF8 "$work\from-cs\text.txt") -eq $message) 'Van ban C# -> Java'

$job = New-Object Job
$job.Cancel()
$cancelled = $false
try { Send-Cs 0 'huy.bin' $bytes $job } catch { $cancelled = $true }
Assert $cancelled 'Huy luot gui'

$cs.Forget($cs.All()[0].Id)
$java = Send-Java 0; Receive-Cs | Out-Null; $java.WaitForExit()
Assert ((Count-Cs) -eq 1) 'Da quen: khoa cu khong con dung duoc'
$listener.Stop()

Assert ([Proto]::SafeName('..\..\evil.exe') -eq 'evil.exe') 'Loai bo duong dan trong ten file'
Assert ([Proto]::SafePath('../../C:/Windows/CON.txt') -eq 'C_\Windows\_CON.txt') 'Duong dan la bi lam sach'
