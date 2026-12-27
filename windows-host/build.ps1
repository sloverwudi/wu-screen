$ErrorActionPreference = 'Stop'
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$p = 'C:\wt\wu-screen-host-cs'
$dist = "$p\dist"
New-Item -ItemType Directory -Force -Path $dist | Out-Null
Copy-Item 'C:\wt\wu-screen-pc\icon.ico' "$p\icon.ico" -Force
& $csc /nologo /optimize+ /unsafe+ /platform:x64 /target:winexe /codepage:65001 `
    /reference:System.Drawing.dll /reference:System.Windows.Forms.dll `
    /win32icon:"$p\icon.ico" /out:"$dist\WuScreenHost.exe" "$p\WuScreenHost.cs"
if ($LASTEXITCODE -ne 0) { throw "csc failed" }
Get-ChildItem "$dist\WuScreenHost.exe" | Select-Object FullName, Length
"BUILD OK"