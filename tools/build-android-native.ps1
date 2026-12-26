[CmdletBinding(PositionalBinding = $false)]
param(
    [ValidateSet('all', 'arm64-v8a', 'x86_64')]
    [string] $Abi = 'all',
    [string] $NdkPath,
    [string] $LlamaSource,
    [ValidateRange(1, 64)]
    [int] $Jobs = 4,
    [switch] $CheckOnly
)

# Public source revision referenced by LLamaSharp 1.1.2.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$revision = '1579b02545274244eb159d204218d8dfab37baf0'
$upstream = 'https://github.com/ggml-org/llama.cpp.git'
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).ProviderPath
$work = Join-Path $root 'artifacts/android'
$rust = Join-Path $root 'TokenizerRust/build-android.ps1'
$targets = if ($Abi -eq 'all') { @('arm64-v8a', 'x86_64') } else { @($Abi) }

function Invoke-NativeTool {
    param([string] $Program, [string[]] $Arguments)
    & $Program @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Program exited with code $LASTEXITCODE." }
}

function Assert-EngineCheckout([string] $Path) {
    $head = Invoke-NativeTool $git @('-C', $Path, 'rev-parse', 'HEAD')
    if ($head -ne $revision) { throw "Expected llama.cpp at revision $revision in $Path." }
    $changes = Invoke-NativeTool $git @('-C', $Path, 'status', '--porcelain', '--untracked-files=normal')
    if ($changes) { throw "Use a clean llama.cpp checkout. No source was modified." }
    if (-not (Test-Path -LiteralPath (Join-Path $Path 'LICENSE') -PathType Leaf)) {
        throw 'Missing the llama.cpp license.'
    }
}

if ([string]::IsNullOrWhiteSpace($NdkPath)) {
    $NdkPath = @($env:ANDROID_NDK_HOME, $env:ANDROID_NDK_ROOT, $env:NDK_PATH) |
        Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -First 1
}
if (-not $NdkPath) { throw 'Set ANDROID_NDK_HOME or provide -NdkPath.' }
$ndk = (Resolve-Path -LiteralPath $NdkPath).ProviderPath
$git = (Get-Command git -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
$cmake = (Get-Command cmake -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
$ninja = (Get-Command ninja -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
$toolchain = Join-Path $ndk 'build/cmake/android.toolchain.cmake'
$hostTag = if ($IsWindows) { 'windows-x86_64' } elseif ($IsLinux) { 'linux-x86_64' } elseif ($IsMacOS) { 'darwin-x86_64' } else { throw 'Unsupported NDK host.' }
$strip = Join-Path $ndk "toolchains/llvm/prebuilt/$hostTag/bin/llvm-strip"
if ($IsWindows) { $strip += '.exe' }
foreach ($file in @($toolchain, $strip, $rust)) {
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "Required file not found. $file" }
}

$source = if ($LlamaSource) {
    (Resolve-Path -LiteralPath $LlamaSource).ProviderPath
} else {
    Join-Path $work "source/$revision"
}
foreach ($target in $targets) { & $rust -Abi $target -NdkPath $ndk -CheckOnly }
if (Test-Path -LiteralPath $source) {
    Assert-EngineCheckout $source
} elseif ($LlamaSource) {
    throw 'The supplied source directory does not exist.'
}
if ($CheckOnly) {
    Write-Output "Prerequisites checked for $($targets -join ', '). No native build started."
    return
}

[void][IO.Directory]::CreateDirectory($work)
if (-not (Test-Path -LiteralPath $source)) {
    # Never run git checkout in a caller-supplied source directory.
    [void][IO.Directory]::CreateDirectory((Split-Path -Parent $source))
    $parent = (Resolve-Path -LiteralPath (Split-Path -Parent $source)).ProviderPath
    $staging = Join-Path $parent "$revision.partial-$([guid]::NewGuid().ToString('N'))"
    if (Test-Path -LiteralPath $staging) { throw 'Source staging path already exists.' }
    try {
        Invoke-NativeTool $git @('init', '--quiet', $staging)
        Invoke-NativeTool $git @('-C', $staging, 'fetch', '--depth=1', '--no-tags', $upstream, $revision)
        Invoke-NativeTool $git @('-C', $staging, 'checkout', '--quiet', '--detach', $revision)
        Assert-EngineCheckout $staging
        [IO.Directory]::Move($staging, $source)
    } finally {
        if (Test-Path -LiteralPath $staging -PathType Container) {
            $failed = Get-Item -LiteralPath $staging
            if ($failed.Parent.FullName -eq $parent -and $failed.FullName -eq $staging -and
                $failed.Name.StartsWith("$revision.partial-") -and -not $failed.LinkType) {
                Remove-Item -LiteralPath $failed.FullName -Force -Recurse
            }
        }
    }
}

$libs = @('llama', 'ggml', 'ggml-base', 'ggml-cpu', 'mtmd')
$previousJobs = $env:CARGO_BUILD_JOBS
try {
    $env:CARGO_BUILD_JOBS = [string]$Jobs
    foreach ($target in $targets) {
        $build = Join-Path $work "build/$revision/$target"
        $destination = Join-Path $work $target
        [void][IO.Directory]::CreateDirectory($destination)
        $marker = Join-Path $destination 'build.complete'
        if (Test-Path -LiteralPath $marker -PathType Leaf) { Remove-Item -LiteralPath $marker }
        & $rust -Abi $target -NdkPath $ndk
        $settings = @(
            '-S', $source, '-B', $build, '-G', 'Ninja', "-DCMAKE_MAKE_PROGRAM=$ninja",
            "-DCMAKE_TOOLCHAIN_FILE=$toolchain", "-DANDROID_ABI=$target",
            '-DANDROID_PLATFORM=android-24', '-DANDROID_STL=c++_shared',
            '-DCMAKE_BUILD_TYPE=Release', '-DBUILD_SHARED_LIBS=ON',
            '-DGGML_NATIVE=OFF', '-DGGML_BACKEND_DL=OFF', '-DGGML_OPENMP=OFF',
            '-DGGML_LLAMAFILE=OFF', '-DGGML_BLAS=OFF', '-DGGML_CPU_ALL_VARIANTS=OFF',
            '-DGGML_CCACHE=OFF', '-DLLAMA_OPENSSL=OFF', '-DLLAMA_BUILD_COMMON=OFF',
            '-DLLAMA_BUILD_TOOLS=OFF', '-DLLAMA_BUILD_TESTS=OFF', '-DLLAMA_BUILD_EXAMPLES=OFF',
            '-DLLAMA_BUILD_SERVER=OFF', '-DLLAMA_BUILD_APP=OFF', '-DLLAMA_BUILD_MTMD=ON',
            '-DGGML_AVX=OFF', '-DGGML_AVX2=OFF', '-DGGML_FMA=OFF', '-DGGML_F16C=OFF',
            '-DGGML_AVX512=OFF', '-DCMAKE_SHARED_LINKER_FLAGS=-Wl,-z,max-page-size=16384'
        )
        $cache = Join-Path $build 'CMakeCache.txt'
        if (Test-Path -LiteralPath $cache -PathType Leaf) {
            $entries = Get-Content -LiteralPath $cache
            $expected = @{
                CMAKE_HOME_DIRECTORY = $source
                CMAKE_TOOLCHAIN_FILE = $toolchain
                CMAKE_MAKE_PROGRAM = $ninja
            }
            foreach ($name in $expected.Keys) {
                $value = @($entries | Where-Object { $_.StartsWith("${name}:") })
                if ($value.Count -ne 1 -or $value[0].Split('=', 2)[1].Replace('\', '/') -cne $expected[$name].Replace('\', '/')) {
                    $settings = @('--fresh') + $settings
                    break
                }
            }
        }
        Invoke-NativeTool $cmake $settings
        Invoke-NativeTool $cmake @('--build', $build, '--target', 'llama', 'mtmd', '--parallel', [string]$Jobs)
        foreach ($lib in $libs) {
            $inputFile = Join-Path $build "bin/lib$lib.so"
            $outputFile = Join-Path $destination "lib$lib.so"
            $temp = "$outputFile.new-$PID"
            try {
                Invoke-NativeTool $strip @('--strip-unneeded', '-o', $temp, $inputFile)
                [IO.File]::Move($temp, $outputFile, $true)
            } finally {
                if (Test-Path -LiteralPath $temp -PathType Leaf) { Remove-Item -LiteralPath $temp }
            }
        }
        $notice = Join-Path $work 'llama-LICENSE.txt'
        $draft = "$notice.new-$PID"
        try {
            [IO.File]::Copy((Join-Path $source 'LICENSE'), $draft, $true)
            [IO.File]::Move($draft, $notice, $true)
        } finally {
            if (Test-Path -LiteralPath $draft -PathType Leaf) { Remove-Item -LiteralPath $draft }
        }
        [IO.File]::WriteAllText($marker, $revision)
        Write-Output "Prepared $target in $destination"
    }
} finally {
    if ($null -eq $previousJobs) { Remove-Item Env:CARGO_BUILD_JOBS -ErrorAction SilentlyContinue }
    else { $env:CARGO_BUILD_JOBS = $previousJobs }
}
