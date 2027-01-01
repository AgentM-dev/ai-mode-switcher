# AI Mode Switcher 빌드: 먼저 따로 빌드한 뒤 dist를 바꾼다.
# 앱이 켜져 있으면 알아서 끄고, 새 버전으로 바꾼 다음 다시 켠다. 게임이나 야간 모드면 일반 모드가 될 때까지 기다린다.
# -Pack: 다른 사람에게 나눠 줄 압축 파일을 release에 만든다. dist와 켜져 있는 앱은 건드리지 않는다.
param([switch]$Pack)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$dist = Join-Path $root 'dist'
# 훅은 자주 실행되므로 네이티브로 컴파일한다(Native AOT). Visual Studio의 "C++를 사용한 데스크톱 개발"이 필요하다.
$vs = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer'
if (-not (Test-Path (Join-Path $vs 'vswhere.exe'))) { throw 'Visual Studio의 C++ 빌드 도구가 필요합니다.' }
$env:PATH += ";$vs"
$hook = Join-Path $root 'src\Hook\obj\native'
$ready = Join-Path $root 'src\App\obj\ready'
if (Test-Path $ready) { Remove-Item $ready -Recurse -Force }
dotnet publish (Join-Path $root 'src\Hook\ModeSwitcher.Hook.csproj') -c Release -r win-x64 -o $hook -v q --nologo
if ($LASTEXITCODE -ne 0) { throw '훅 빌드 실패' }

if ($Pack) {
    # .NET을 설치하지 않은 컴퓨터에서도 켜지도록 실행에 필요한 것을 모두 프로그램 하나에 넣는다
    $box = Join-Path $root 'src\App\obj\pack'
    $app = Join-Path $box 'AiModeSwitcher'
    if (Test-Path $box) { Remove-Item $box -Recurse -Force }
    dotnet publish (Join-Path $root 'src\App\ModeSwitcher.App.csproj') -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:PublishReadyToRun=true -p:DebugType=none -o $app -v q --nologo
    if ($LASTEXITCODE -ne 0) { throw '앱 빌드 실패' }
    Get-ChildItem $app -Exclude 'AiModeSwitcher.exe' | Remove-Item -Recurse -Force
    Copy-Item (Join-Path $hook 'ams-hook.exe') $app
    New-Item -ItemType Directory (Join-Path $app 'rules') | Out-Null
    Copy-Item (Join-Path $root 'rules\default-rules.json') (Join-Path $app 'rules')
    Copy-Item (Join-Path $root 'release.txt') (Join-Path $app 'README.txt')
    Copy-Item (Join-Path $root 'LICENSE') (Join-Path $app 'LICENSE.txt')
    $version = ([version](Get-Item (Join-Path $app 'AiModeSwitcher.exe')).VersionInfo.FileVersion).ToString(3)
    $zip = Join-Path $root "release\AiModeSwitcher-$version.zip"
    New-Item -ItemType Directory -Force (Split-Path $zip) | Out-Null
    if (Test-Path $zip) { Remove-Item $zip }
    # PowerShell 5.1은 압축 파일 안의 폴더를 \로 나눠 적어 일부 압축 프로그램에서 풀리지 않는다
    [AppContext]::SetSwitch('Switch.System.IO.Compression.ZipFile.UseBackslash', $false)
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::CreateFromDirectory($app, $zip, 'Optimal', $true)
    Write-Output "완료: $zip"
    Write-Output "SHA256: $((Get-FileHash $zip).Hash)"
    return
}
dotnet publish (Join-Path $root 'src\App\ModeSwitcher.App.csproj') -c Release -r win-x64 --self-contained false -p:PublishReadyToRun=true -o $ready -v q --nologo
if ($LASTEXITCODE -ne 0) { throw '앱 빌드 실패' }
Copy-Item (Join-Path $hook 'ams-hook.exe') $ready -Force

function Get-App { Get-Process AiModeSwitcher -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$dist\*" } | Select-Object -First 1 }
$state = Join-Path $root 'data\state.json'
$app = Get-App
if ($app) {
    while ((Get-App) -and (Get-Content $state -Raw -Encoding UTF8 | ConvertFrom-Json).mode -ne 'normal') {
        if (-not $told) { Write-Output '게임 또는 야간 모드라서 일반 모드가 될 때까지 기다립니다.'; $told = $true }
        Start-Sleep -Seconds 5
    }
    $app = Get-App
}
if ($app) {
    $view = if ($app.MainWindowHandle -ne 0) { 'window' } else { 'tray' }
    # 앱이 멈춘 작업을 되돌리고 스스로 끝나게 한다. 이 신호가 없던 예전 버전은 사용자가 끌 때까지 기다린다.
    try { $q = [Threading.EventWaitHandle]::OpenExisting('Local\AiModeSwitcherQuit'); [void]$q.Set(); $q.Dispose() }
    catch { Write-Output '트레이 메뉴에서 프로그램을 종료하면 이어서 진행합니다.'; $view = 'window' }
    while (Get-App) { Start-Sleep -Milliseconds 250 }
    Set-Content (Join-Path $root 'data\after-build.txt') $view -Encoding ASCII
}
New-Item -ItemType Directory -Force $dist | Out-Null
# 실행 중인 AI가 훅을 쓰고 있으면 잠깐 잠길 수 있어 다시 시도한다.
for ($i = 1; ; $i++) {
    try { Copy-Item (Join-Path $ready '*') $dist -Recurse -Force; break }
    catch { if ($i -ge 150) { throw }; Start-Sleep -Milliseconds 200 }
}
Remove-Item (Join-Path $dist '*.old') -Force -ErrorAction SilentlyContinue
if ($app) { explorer.exe (Join-Path $dist 'AiModeSwitcher.exe') }
Write-Output "완료: $dist\AiModeSwitcher.exe"
