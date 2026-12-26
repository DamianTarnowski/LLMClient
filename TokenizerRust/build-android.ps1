[CmdletBinding(PositionalBinding = $false)]
param(
    [string] $NdkPath,
    [ValidateSet('all', 'arm64-v8a', 'armeabi-v7a', 'x86', 'x86_64')]
    [string] $Abi = 'all',
    [switch] $CheckOnly
)

# Resolve tools relative to the selected NDK, never relative to the caller.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if ([string]::IsNullOrWhiteSpace($NdkPath)) {
    $NdkPath = @($env:ANDROID_NDK_HOME, $env:ANDROID_NDK_ROOT, $env:NDK_PATH) |
        Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -First 1
}
if (-not $NdkPath -or -not (Test-Path -LiteralPath $NdkPath -PathType Container)) {
    throw 'Set ANDROID_NDK_HOME or provide -NdkPath pointing to an installed Android NDK.'
}

$windowsHost = [Environment]::OSVersion.Platform -eq [PlatformID]::Win32NT
$platform = if ($windowsHost) { 'windows-x86_64' } elseif ($IsLinux) { 'linux-x86_64' } elseif ($IsMacOS) { 'darwin-x86_64' } else { throw 'Unsupported NDK host.' }
$wrapper = if ($windowsHost) { '.cmd' } else { '' }
$binary = if ($windowsHost) { '.exe' } else { '' }
$ndk = (Resolve-Path -LiteralPath $NdkPath).ProviderPath
$toolchain = Join-Path $ndk "toolchains/llvm/prebuilt/$platform"
$bin = Join-Path $toolchain 'bin'
$archive = Join-Path $bin "llvm-ar$binary"
$api = 24 # SupportedOSPlatformVersion in LLMClient.csproj
$targets = [ordered]@{
    'arm64-v8a'   = 'aarch64-linux-android'
    'armeabi-v7a' = 'armv7-linux-androideabi'
    'x86'         = 'i686-linux-android'
    'x86_64'      = 'x86_64-linux-android'
}

function Resolve-RequiredFile([string] $Path) {
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { throw "Required file not found: $Path" }
    (Resolve-Path -LiteralPath $Path).ProviderPath
}

function Invoke-TokenizerBuild($Plan) {
    $triple = $Plan.Target
    $suffix = $triple.Replace('-', '_')
    $settings = @{
        "CARGO_TARGET_$($suffix.ToUpperInvariant())_LINKER" = $Plan.CC
    }
    # cc-rs accepts both spellings. Limit target flags to the cross compiler,
    # leaving host build scripts and procedural macros on the host compiler.
    foreach ($tag in @($triple, $suffix)) {
        $settings["CC_$tag"] = $Plan.CC
        $settings["CXX_$tag"] = $Plan.CXX
        $settings["AR_$tag"] = $archive
    }

    $previous = @{}
    try {
        foreach ($item in $settings.GetEnumerator()) {
            $previous[$item.Key] = [Environment]::GetEnvironmentVariable($item.Key)
            [Environment]::SetEnvironmentVariable($item.Key, $item.Value)
        }
        & $cargo build --locked --release --target $triple --target-dir $targetDirectory
        if ($LASTEXITCODE -ne 0) { throw "Cargo failed for $triple (exit $LASTEXITCODE)." }
        $library = Resolve-RequiredFile (Join-Path $targetDirectory "$triple/release/libtokenizer_rust.so")
        if ((Get-Item -LiteralPath $library).Length -eq 0) { throw "Empty library for $triple." }
        Write-Output "$($Plan.Abi)  $library"
    } finally {
        foreach ($item in $previous.GetEnumerator()) {
            # Environment.SetEnvironmentVariable can coerce a missing PowerShell
            # value into an empty string. Preserve the difference for cc-rs.
            if ($null -eq $item.Value) {
                Remove-Item -LiteralPath "Env:$($item.Key)" -ErrorAction SilentlyContinue
            } else {
                [Environment]::SetEnvironmentVariable($item.Key, $item.Value)
            }
        }
    }
}

Push-Location -LiteralPath $PSScriptRoot
try {
    $cargo = (Get-Command cargo -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
    $rustc = (Get-Command rustc -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
    $targetDirectory = Join-Path $PSScriptRoot 'target'
    $archive = Resolve-RequiredFile $archive
    $architectures = if ($Abi -eq 'all') { $targets.Keys } else { $Abi.ToLowerInvariant() }
    # Validate all requested targets before starting a potentially long build.
    $plans = foreach ($arch in $architectures) {
        $target = $targets[$arch]
        $prefix = if ($arch -eq 'armeabi-v7a') { 'armv7a-linux-androideabi' } else { $target }
        $cc = Resolve-RequiredFile (Join-Path $bin "$prefix$api-clang$wrapper")
        $cxx = Resolve-RequiredFile (Join-Path $bin "$prefix$api-clang++$wrapper")
        # The NDK sysroot and Rust use different names for 32-bit ARM.
        $runtimeTarget = if ($arch -eq 'armeabi-v7a') { 'arm-linux-androideabi' } else { $target }
        $runtime = Resolve-RequiredFile (Join-Path $toolchain "sysroot/usr/lib/$runtimeTarget/libc++_shared.so")
        $folder = Join-Path $PSScriptRoot "../LLMClient/Platforms/Android/libs/$arch"
        $destination = Join-Path $folder 'libc++_shared.so'
        if ((Test-Path -LiteralPath $destination) -and
            (Get-FileHash -LiteralPath $destination).Hash -ne (Get-FileHash -LiteralPath $runtime).Hash) {
            throw "Existing C++ runtime for $arch differs from the selected NDK. Check $destination before rebuilding."
        }
        $libs = & $rustc --print target-libdir --target $target
        if ($LASTEXITCODE -ne 0 -or -not $libs -or
            -not (Test-Path -LiteralPath $libs -PathType Container) -or
            -not (Get-ChildItem -LiteralPath $libs -Filter 'libstd-*.rlib' -File | Select-Object -First 1)) {
            throw "Install the Rust target first: rustup target add $target"
        }
        Write-Host "Ready: $arch  $target  API $api"
        [PSCustomObject]@{
            Abi = $arch; Target = $target; CC = $cc; CXX = $cxx
            Runtime = $runtime; Destination = $destination
        }
    }
    if ($CheckOnly) { return }
    foreach ($plan in $plans) {
        Invoke-TokenizerBuild $plan
        if (-not (Test-Path -LiteralPath $plan.Destination)) {
            [void][IO.Directory]::CreateDirectory((Split-Path -Parent $plan.Destination))
            [IO.File]::Copy($plan.Runtime, $plan.Destination, $false)
        }
        if ((Get-FileHash -LiteralPath $plan.Destination).Hash -ne (Get-FileHash -LiteralPath $plan.Runtime).Hash) {
            throw "C++ runtime verification failed for $($plan.Abi)."
        }
    }
} finally {
    Pop-Location
}
