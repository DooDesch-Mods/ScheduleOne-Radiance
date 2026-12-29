# Builds the shaders into Assets/radiance, the bundle the mod embeds.
#   pwsh -File unity/build.ps1 [-Unity <path to Unity.exe>]
param([string]$Unity = 'C:\Program Files\Unity\Hub\Editor\2022.3.32f1\Editor\Unity.exe')
$here = $PSScriptRoot
if (-not (Test-Path $Unity)) { "Unity 2022.3.32f1 is not at $Unity. Name its place with -Unity."; exit 1 }
New-Item -ItemType Directory -Force "$here\Output", "$here\..\Assets" | Out-Null
$report = "$here\Output\bundle.txt"
Remove-Item $report -ErrorAction Ignore
$p = Start-Process $Unity -ArgumentList '-batchmode', '-quit', '-projectPath', "`"$here`"", '-executeMethod', 'BuildLab.Build', '-logFile', "`"$here\Output\unity.log`"" -PassThru -Wait
if (Test-Path $report) { Get-Content $report } else { "no report, exit $($p.ExitCode), see unity/Output/unity.log" }
exit $p.ExitCode
