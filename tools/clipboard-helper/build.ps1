# Rebuilds modules/clipboard/clipboard-bridge.dex from ClipboardBridge.java.
# Needs an Android SDK with a platform jar and cmdline-tools (javac comes from the JDK).
$ErrorActionPreference = 'Stop'

$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$repo = Resolve-Path (Join-Path $here '..\..')
$sdk = if ($env:ANDROID_HOME) { $env:ANDROID_HOME } elseif ($env:ANDROID_SDK_ROOT) { $env:ANDROID_SDK_ROOT } else { Join-Path $env:LOCALAPPDATA 'Android\Sdk' }

$platforms = Join-Path $sdk 'platforms'
$platform = Get-ChildItem $platforms -Directory -ErrorAction SilentlyContinue |
    Sort-Object Name -Descending | Select-Object -First 1
if (-not $platform) { throw "No Android platform found under $platforms" }
$androidJar = Join-Path $platform.FullName 'android.jar'

$d8 = Get-ChildItem (Join-Path $sdk 'cmdline-tools') -Recurse -Filter 'd8.bat' -ErrorAction SilentlyContinue |
    Select-Object -First 1 -ExpandProperty FullName
if (-not $d8) { throw "d8.bat not found under $sdk\cmdline-tools" }

$work = Join-Path ([IO.Path]::GetTempPath()) ('linked-it-clipboard-build-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $work | Out-Null

try {
    # javac rejects a UTF-8 BOM on Java 8 sources, so write a clean copy.
    $source = [IO.File]::ReadAllText((Join-Path $here 'ClipboardBridge.java'), [Text.Encoding]::UTF8)
    $clean = Join-Path $work 'ClipboardBridge.java'
    [IO.File]::WriteAllText($clean, $source.TrimStart([char]0xFEFF), [Text.UTF8Encoding]::new($false))

    & javac -source 8 -target 8 -Xlint:-options -cp $androidJar -d $work $clean
    if ($LASTEXITCODE -ne 0) { throw "javac failed" }

    $classes = Get-ChildItem $work -Filter 'ClipboardBridge*.class' | ForEach-Object { $_.FullName }
    & $d8 --lib $androidJar --output $work @classes
    if ($LASTEXITCODE -ne 0) { throw "d8 failed" }

    $outDir = Join-Path $repo 'modules\clipboard'
    New-Item -ItemType Directory -Force -Path $outDir | Out-Null
    $out = Join-Path $outDir 'clipboard-bridge.dex'
    Copy-Item (Join-Path $work 'classes.dex') $out -Force
    Write-Host "Built $out ($((Get-Item $out).Length) bytes)"
} finally {
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}
