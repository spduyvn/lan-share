# Build dist\LanShare.exe va dist\LanShare.apk. Khong can Gradle hay Visual Studio.
# Can: .NET Framework 4 (co san trong Windows), JDK 17+, Android SDK (platform + build-tools).
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$dist = "$root\dist"
$tmp = "$root\build"

function Invoke-Tool($tool) {
    & $tool @args
    if ($LASTEXITCODE -ne 0) { throw "$tool failed ($LASTEXITCODE)" }
}

Remove-Item -Recurse -Force $tmp, $dist -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $dist, "$tmp\classes", "$tmp\dex" | Out-Null

# Android
$sdk = if ($env:ANDROID_HOME) { $env:ANDROID_HOME } else { "$env:LOCALAPPDATA\Android\Sdk" }
$bt = "$sdk\build-tools\36.0.0"
$jar = "$sdk\platforms\android-35\android.jar"
if (-not $env:JAVA_HOME) { throw 'Dat bien JAVA_HOME tro toi JDK' }

Invoke-Tool "$bt\aapt2.exe" compile --dir "$root\android\res" -o "$tmp\res.zip"
Invoke-Tool "$bt\aapt2.exe" link -I $jar --manifest "$root\android\AndroidManifest.xml" -o "$tmp\unsigned.apk" --java "$tmp\gen" "$tmp\res.zip"
$sources = (Get-ChildItem "$root\android\src", "$tmp\gen" -Recurse -Filter *.java).FullName
Invoke-Tool "$env:JAVA_HOME\bin\javac.exe" -encoding utf-8 -nowarn --release 11 -classpath $jar -d "$tmp\classes" $sources
# Gom class vao mot jar: liet ke tung file se vuot gioi han do dai dong lenh cua Windows
Invoke-Tool "$env:JAVA_HOME\bin\jar.exe" cf "$tmp\classes.jar" -C "$tmp\classes" .
Invoke-Tool "$bt\d8.bat" --release --min-api 29 --lib $jar --output "$tmp\dex" "$tmp\classes.jar"
Invoke-Tool "$env:JAVA_HOME\bin\jar.exe" uf "$tmp\unsigned.apk" -C "$tmp\dex" classes.dex
Invoke-Tool "$bt\zipalign.exe" -f 4 "$tmp\unsigned.apk" "$tmp\aligned.apk"

# Ky bang debug keystore tren may (du cho cai ca nhan; khong dua vao git)
$keystore = "$env:USERPROFILE\.android\debug.keystore"
if (-not (Test-Path $keystore)) {
    Invoke-Tool "$env:JAVA_HOME\bin\keytool.exe" -genkeypair -keystore $keystore -storepass android -keypass android `
        -alias androiddebugkey -keyalg RSA -keysize 2048 -validity 10000 -dname 'CN=Android Debug,O=Android,C=US'
}
Invoke-Tool "$bt\apksigner.bat" sign --ks $keystore --ks-pass pass:android --v4-signing-enabled false `
    --out "$dist\LanShare.apk" "$tmp\aligned.apk"
Invoke-Tool "$bt\apksigner.bat" verify "$dist\LanShare.apk"

# Windows (kem APK de gui ban cap nhat sang dien thoai)
$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$code = (Get-ChildItem "$root\windows\*.cs").FullName
Invoke-Tool $csc /nologo /target:winexe /optimize+ /codepage:65001 "/out:$dist\LanShare.exe" `
    "/win32icon:$root\windows\icon.ico" "/win32manifest:$root\windows\app.manifest" "/resource:$dist\LanShare.apk,LanShare.apk" `
    /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Core.dll /r:Microsoft.CSharp.dll $code

Get-ChildItem $dist | Select-Object Name, Length
