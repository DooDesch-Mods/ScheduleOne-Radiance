# Checks all shaders for errors with the compiler of the Windows SDK. Needs no Unity and takes seconds.
# The real build (build.ps1) still has the last word: Unity adds keywords and defines of its own.
#   pwsh -File unity/syntax.ps1
$ErrorActionPreference = 'Stop'
$fxc = Get-ChildItem 'C:\Program Files (x86)\Windows Kits\10\bin\*\x64\fxc.exe' | Select-Object -Last 1 -ExpandProperty FullName
$work = Join-Path ([IO.Path]::GetTempPath()) 'radiance-syntax'
$null = New-Item -ItemType Directory -Force "$work\Packages"
foreach ($n in 'core', 'universal', 'universal-config') {
    $to = "$work\Packages\com.unity.render-pipelines.$n"
    if (Test-Path $to) { continue }
    $from = Get-ChildItem "$PSScriptRoot\Library\PackageCache" -Directory | Where-Object Name -match "^com\.unity\.render-pipelines\.$n(@|$)" | Select-Object -Last 1
    if (-not $from) { Write-Host "[syntax] error: package $n is not in Library\PackageCache, run build.ps1 once"; exit 1 }
    Copy-Item $from.FullName $to -Recurse
}
Copy-Item "$PSScriptRoot\Assets\LabScene.hlsl" $work -Force
$script:failed = 0
function Test-Shader([string]$name, [string]$file, [string]$target, [string]$entry, [string[]]$more) {
    $out = & $fxc /nologo /Gec /T $target /E $entry /I $work /D SHADER_API_D3D11=1 @more /Fo "$work\out.cso" $file 2>&1
    $ok = $LASTEXITCODE -eq 0
    if (-not $ok) { $script:failed++ }
    Write-Host "$(if ($ok) { 'PASS' } else { 'FAIL' }) $name"
    if (-not $ok) { $out | Where-Object { $_ -match 'error' } | Select-Object -Last 4 | ForEach-Object { Write-Host "     $_" } }
}
foreach ($f in Get-ChildItem "$PSScriptRoot\Assets\*.compute") {
    foreach ($k in [regex]::Matches((Get-Content $f -Raw), '(?m)^#pragma kernel (\w+)')) { Test-Shader "$($f.BaseName) $($k.Groups[1].Value)" $f.FullName 'cs_5_0' $k.Groups[1].Value @() }
}
$defines = '/D', 'SHADER_TARGET=50', '/D', 'UNITY_VERSION=202232', '/D', 'UNITY_REVERSED_Z=1'
foreach ($f in Get-ChildItem "$PSScriptRoot\Assets\*.shader") {
    $text = Get-Content $f -Raw
    $shared = [regex]::Match($text, '(?s)HLSLINCLUDE(.*?)ENDHLSL').Groups[1].Value
    $n = 0
    foreach ($m in [regex]::Matches($text, '(?s)HLSLPROGRAM(.*?)ENDHLSL')) {
        $file = "$work\$($f.BaseName)$n.hlsl"
        $body = $shared + $m.Groups[1].Value
        Set-Content $file $body -Encoding ascii
        foreach ($stage in ('fragment', 'ps_5_0', 'FRAGMENT'), ('vertex', 'vs_5_0', 'VERTEX'), ('geometry', 'gs_5_0', 'GEOMETRY')) {
            $entry = [regex]::Match($body, "#pragma $($stage[0]) (\w+)").Groups[1].Value
            if ($entry) { Test-Shader "$($f.BaseName) pass $n $($stage[0])" $file $stage[1] $entry ($defines + '/D', "SHADER_STAGE_$($stage[2])=1") }
        }
        $n++
    }
}
Write-Host "[syntax] $($script:failed) failed"
exit $script:failed
