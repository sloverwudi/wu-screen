$wt = "C:\wt"
$proj = "C:\wt\wu-screen-android"
$env:JAVA_HOME = "$wt\jdk-17.0.2"
$env:ANDROID_HOME = "$wt\android-sdk"
$env:ANDROID_SDK_ROOT = "$wt\android-sdk"
$env:PATH = "$wt\jdk-17.0.2\bin;$env:PATH"
Set-Location $proj
& "$wt\gradle-8.7\bin\gradle.bat" assembleDebug --no-daemon --console=plain 2>&1 | Select-Object -Last 40
"GRADLE_EXIT=$LASTEXITCODE"