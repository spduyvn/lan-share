# Thu truyen hai chieu giua Proto.cs (Windows) va Proto.java (Android) qua 127.0.0.1
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$work = "$env:TEMP\lanshare-test"
Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force "$work\classes", "$work\in", "$work\from-java", "$work\from-cs" | Out-Null

Add-Type -Path "$root\windows\Proto.cs", "$root\windows\Peers.cs", "$root\windows\L.cs" -ReferencedAssemblies System.Core
& "$env:JAVA_HOME\bin\javac.exe" -encoding utf-8 -d "$work\classes" "$root\android\src\vn\spduy\lanshare\Proto.java" "$root\android\src\vn\spduy\lanshare\Peers.java" "$root\android\src\vn\spduy\lanshare\Lang.java" "$PSScriptRoot\Interop.java"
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

# ----- Java gui, C# nhan -----
function Send-Java($mode, $pinCode) {
    Start-Process "$env:JAVA_HOME\bin\java.exe" -PassThru -NoNewWindow -RedirectStandardError "$work\err.txt" `
        -ArgumentList "-cp `"$work\classes`" Interop $mode 46001 $pinCode `"$sample`" `"$javaBook`""
}
function Receive-Cs($approve) {
    $task = $listener.AcceptTcpClientAsync()
    if (-not $task.Wait(15000)) { throw "Java khong ket noi: $(Get-Content -Raw "$work\err.txt")" }
    $script:job = New-Object Job
    try { [Proto]::Receive($task.Result, 123456, "$work\from-java", $cs, $script:job, $approve) }
    catch { Write-Host "     (tu choi: $($_.Exception.InnerException.Message))" }
}
function Count-Cs { @(Get-ChildItem "$work\from-java" -Recurse -File -ErrorAction SilentlyContinue | Where-Object Extension -ne '.part').Count }
function Run-Java($mode, $pinCode, $approve) { $p = Send-Java $mode $pinCode; $r = Receive-Cs $approve; $p.WaitForExit(); $r }

Run-Java send 0 | Out-Null
Assert ((Count-Cs) -eq 0) 'Chua ghep doi, khong co PIN: tu choi'
Run-Java send 111111 | Out-Null
Assert ((Count-Cs) -eq 0) 'Sai PIN bi tu choi'
Run-Java pair 123456 | Out-Null
Assert (($cs.All().Count -eq 1) -and ((Count-Cs) -eq 0)) 'Ghep doi bang PIN, khong gui file (QR)'
$no = [Func[Received, bool]] { param($info) $false }
Run-Java send 0 $no | Out-Null
Assert (((Count-Cs) -eq 0) -and ((Get-Content -Raw "$work\err.txt") -match 'Rejected')) 'Hoi truoc khi nhan: tu choi'
Run-Java broken 0 | Out-Null
$part = @(Get-ChildItem "$work\from-java" -Recurse -Filter *.part)
Assert (($part.Count -eq 1) -and ($part[0].Length -gt 1MB) -and ($part[0].Length -lt 5MB)) 'Dut giua chung: giu lai phan da nhan'
$had = $part[0].Length
$yes = [Func[Received, bool]] { param($info) $true }
$got = Run-Java send 0 $yes
Assert (((Get-FileHash -LiteralPath $got.Path).Hash -eq $hash) -and ($job.Done -eq 5MB)) "Gui tiep tu $had byte, noi dung dung"
Assert ($got.Path -eq "$work\from-java\$folderName\$fileName") 'Giu thu muc, bo ".." va giu ten co dau'
$got = Run-Java text 0
Assert ($got.Text -eq (U 'Xin ch\u00e0o https://example.com')) 'Van ban, khong can PIN'

# ----- C# gui, Java nhan -----
function Receive-Java($mode) {
    Remove-Item "$work\out.txt" -ErrorAction SilentlyContinue
    $p = Start-Process "$env:JAVA_HOME\bin\java.exe" -PassThru -NoNewWindow -RedirectStandardOutput "$work\out.txt" -RedirectStandardError "$work\err.txt" `
        -ArgumentList "-cp `"$work\classes`" Interop $mode 46002 654321 `"$(if ($mode -eq 'library') { $sample } else { "$work\from-cs" })`" `"$javaBook`""
    for ($i = 0; $i -lt 100 -and -not (Select-String -Quiet ready "$work\out.txt" -ErrorAction SilentlyContinue); $i++) { Start-Sleep -Milliseconds 100 }
    $p
}
function Send-Cs($kind, $name, $stream, $size, $job) {
    $key = [Proto]::TransferKey($name, $size, 1)
    [Proto]::Send('127.0.0.1', 46002, 0, $kind, $name, $stream, $size, $key, (New-Object Batch), $cs, $job) | Out-Null
}
function Memory([byte[]]$data) { New-Object IO.MemoryStream (, $data) }

$java = Receive-Java receive
$job = New-Object Job
Send-Cs 0 "$folderName/con/$fileName" (Memory $bytes) $bytes.Length $job
$java.WaitForExit()
$file = Get-ChildItem "$work\from-cs" -Recurse -File | Select-Object -First 1
Assert ((Get-FileHash -LiteralPath $file.FullName).Hash -eq $hash) 'C# -> Java khong can PIN'
Assert (($file.FullName -like '*\*\con\*') -and ($job.Done -eq $bytes.Length)) 'Thu muc con va dem tien do'

# Gui tiep theo chieu C# -> Java: lan dau chi co 2 MB roi dut
Remove-Item -Recurse -Force "$work\from-cs\*"
$java = Receive-Java receive
try {
    $short = New-Object IO.MemoryStream (, $bytes[0..(2MB - 1)])
    [Proto]::Send('127.0.0.1', 46002, 0, 0, 'tiep.bin', $short, $bytes.Length, [Proto]::TransferKey('tiep.bin', 1, 1), (New-Object Batch), $cs, (New-Object Job)) | Out-Null
} catch {}
$java.WaitForExit()
$java = Receive-Java receive
$job = New-Object Job
[Proto]::Send('127.0.0.1', 46002, 0, 0, 'tiep.bin', (Memory $bytes), $bytes.Length, [Proto]::TransferKey('tiep.bin', 1, 1), (New-Object Batch), $cs, $job) | Out-Null
$java.WaitForExit()
Assert ((Get-FileHash "$work\from-cs\tiep.bin").Hash -eq $hash) 'Gui tiep C# -> Java, noi dung dung'

$java = Receive-Java refuse
$message = ''
try { Send-Cs 0 'no.bin' (Memory $bytes) $bytes.Length (New-Object Job) } catch { $message = $_.Exception.InnerException.GetType().Name }
$java.WaitForExit()
Assert ($message -eq 'Rejected') 'Android tu choi: C# nhan biet'

$java = Receive-Java receive
$text = U 'G\u1eedi t\u1eeb laptop'
$data = [Text.Encoding]::UTF8.GetBytes($text)
Send-Cs 1 '' (Memory $data) $data.Length (New-Object Job)
$java.WaitForExit()
Assert ((Get-Content -Raw -Encoding UTF8 "$work\from-cs\text.txt") -eq $text) 'Van ban C# -> Java'

$java = Receive-Java library
$session = New-Object Proto+BrowseSession '127.0.0.1', 46002, $cs, (New-Object Job)
$out = New-Object IO.MemoryStream
$session.Request([char]'L', '', $out, $null) | Out-Null
Assert ([Text.Encoding]::UTF8.GetString($out.ToArray()).EndsWith((U '\u1ea3nh m\u1ed9t.jpg'))) 'Duyet: danh sach'
$out = New-Object IO.MemoryStream
$session.Request([char]'T', 'i1', $out, $null) | Out-Null
Assert ($out.Length -eq 3) 'Duyet: anh nho'
$out = New-Object IO.MemoryStream
$name = $session.Request([char]'G', 'i1', $out, (New-Object Job))
$sha = [Security.Cryptography.SHA256]::Create()
Assert (([BitConverter]::ToString($sha.ComputeHash($out.ToArray())).Replace('-', '') -eq $hash) -and ($name -eq (U '\u1ea3nh m\u1ed9t.jpg'))) 'Duyet: tai file goc'
$session.Dispose()
$java.WaitForExit()

$java = Receive-Java receive
$denied = $false
try { New-Object Proto+BrowseSession '127.0.0.1', 46002, $cs, (New-Object Job) | Out-Null } catch { $denied = $true }
$java.WaitForExit()
Assert $denied 'Duyet bi chan khi dien thoai chua cho phep'

$job = New-Object Job
$job.Cancel()
$cancelled = $false
try { Send-Cs 0 'huy.bin' (Memory $bytes) $bytes.Length $job } catch { $cancelled = $true }
Assert $cancelled 'Huy luot gui'

$cs.Forget($cs.All()[0].Id)
Run-Java text 0 | Out-Null
Assert ((Get-Content -Raw "$work\err.txt") -match 'Rejected') 'Da quen: khoa cu khong con dung duoc'
$listener.Stop()

Assert ([Proto]::SafeName('..\..\evil.exe') -eq 'evil.exe') 'Loai bo duong dan trong ten file'
Assert ([Proto]::SafePath('../../C:/Windows/CON.txt') -eq 'C_\Windows\_CON.txt') 'Duong dan la bi lam sach'
