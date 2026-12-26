#Requires -Version 7.0
[CmdletBinding(PositionalBinding = $false)]
param(
    [ValidateSet('arm64-v8a', 'x86_64')]
    [string] $Abi = 'arm64-v8a',
    [ValidateSet('Release', 'Debug')]
    [string] $Configuration = 'Release',
    [string] $AndroidSdk,
    [string] $NdkPath,
    [string] $LlamaSource,
    [ValidateRange(1, 64)]
    [int] $Jobs = 4,
    [switch] $CheckOnly,
    [switch] $SkipNative
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).ProviderPath
$runtime = if ($Abi -eq 'x86_64') { 'android-x64' } else { 'android-arm64' }

function Invoke-CheckedProgram {
    param([string] $Program, [string[]] $Arguments)
    & $Program @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Program exited with code $LASTEXITCODE." }
}

if (-not $AndroidSdk) { $AndroidSdk = $env:ANDROID_HOME }
if (-not $AndroidSdk) { $AndroidSdk = $env:ANDROID_SDK_ROOT }
if (-not $AndroidSdk) { throw 'Set ANDROID_HOME or pass -AndroidSdk.' }
$sdk = (Resolve-Path -LiteralPath $AndroidSdk).ProviderPath
$signerName = if ($IsWindows) { 'apksigner.bat' } else { 'apksigner' }
$alignName = if ($IsWindows) { 'zipalign.exe' } else { 'zipalign' }
$tools = Get-ChildItem -LiteralPath (Join-Path $sdk 'build-tools') -Directory |
    Where-Object {
        $_.Name -match '^\d+\.\d+\.\d+$' -and [version]$_.Name -ge [version]'35.0.0' -and
        (Test-Path -LiteralPath (Join-Path $_.FullName $signerName) -PathType Leaf) -and
        (Test-Path -LiteralPath (Join-Path $_.FullName $alignName) -PathType Leaf)
    } | Sort-Object -Property { [version]$_.Name } -Descending | Select-Object -First 1
if (-not $tools) { throw 'Install Android SDK Build Tools 35 or newer with apksigner and zipalign.' }
$dotnet = (Get-Command dotnet -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
$pythonNames = if ($IsWindows) { @('python', 'python3', 'py') } else { @('python3', 'python') }
$python = $null
$prefix = @()
foreach ($item in (Get-Command -Name $pythonNames -All -CommandType Application -ErrorAction SilentlyContinue)) {
    if ($IsWindows -and $item.Source -match '[\\/]Microsoft[\\/]WindowsApps[\\/]python3?\.exe$') { continue }
    $prefix = if ($item.Name -in @('py', 'py.exe')) { @('-3') } else { @() }
    $prefix = @($prefix | Where-Object { $_ })
    & $item.Source @prefix -c 'import sys; sys.exit(0 if sys.version_info >= (3, 10) else 1)' 2>$null
    if ($LASTEXITCODE -eq 0) { $python = $item.Source; break }
}
if (-not $python) { throw 'Install Python 3.10 or later on PATH for APK verification.' }

Push-Location -LiteralPath $root
try {
    $project = 'LLMClient/LLMClient.csproj'
    $sdkOption = "-p:AndroidSdkDirectory=$sdk"
    if (-not $SkipNative) {
        $native = @{ Abi = $Abi; Jobs = $Jobs; CheckOnly = $CheckOnly.IsPresent }
        if ($NdkPath) { $native.NdkPath = $NdkPath }
        if ($LlamaSource) { $native.LlamaSource = $LlamaSource }
        & (Join-Path $PSScriptRoot 'build-android-native.ps1') @native
    } elseif (-not (Test-Path -LiteralPath (Join-Path $root "artifacts/android/$Abi/build.complete") -PathType Leaf)) {
        throw 'No completed native build for this ABI. Run without -SkipNative.'
    }
    if ($CheckOnly) {
        Write-Output "Located tool paths for $runtime. No APK was built."
        return
    }

    # Let the SDK restore the graph for the exact target and configuration.
    $started = [DateTime]::UtcNow.AddSeconds(-2)
    Invoke-CheckedProgram $dotnet @(
        'build', $project, '-f', 'net11.0-android', '-r', $runtime,
        '-c', $Configuration, '-t:Rebuild', '-warnaserror',
        $sdkOption, '-p:UseSharedCompilation=false', '-m:2', '-nodeReuse:false'
    )
    $directory = Join-Path $root "LLMClient/bin/$Configuration/net11.0-android/$runtime"
    $projectFile = [xml](Get-Content -LiteralPath $project -Raw)
    $id = $projectFile.SelectSingleNode('/Project/PropertyGroup/ApplicationId').InnerText
    if ($id -notmatch '^[A-Za-z0-9._]+$') { throw 'Missing or invalid Android application ID.' }
    $apk = Get-Item -LiteralPath (Join-Path $directory "$id-Signed.apk") -ErrorAction Stop
    if ($apk.LastWriteTimeUtc -lt $started) { throw 'The signed APK predates this build.' }
    $path = $apk.FullName
    Invoke-CheckedProgram $python ($prefix + @('tools/verify-android.py', $path, '--abi', $Abi))
    Invoke-CheckedProgram (Join-Path $tools.FullName $signerName) @('verify', $path)
    Invoke-CheckedProgram (Join-Path $tools.FullName $alignName) @('-c', '-P', '16', '4', $path)
    Write-Output "Verified $Configuration $Abi package, signature and 16 KiB alignment."
    Write-Output $path
}
finally {
    Pop-Location
}
