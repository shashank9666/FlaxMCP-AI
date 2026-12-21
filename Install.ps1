param([string]$Project=(Get-Location).Path)
$ErrorActionPreference='Stop'
$root=(Resolve-Path -LiteralPath $Project).Path
$src=Join-Path $root 'Source'
$target=Join-Path $src 'GameEditorTarget.Build.cs'
$module=Join-Path $src 'GameEditor'
$plugin=Join-Path $module 'FlaxMCP'
$text=[IO.File]::ReadAllText($target)
if (!(Get-ChildItem -LiteralPath $root -Filter *.flaxproj) -or !$text.Contains('Modules.Add("Game");')) {throw 'Expected a standard Flax game project with a Game module.'}
if ((Test-Path $module) -or $text.Contains('Modules.Add("GameEditor");')) {throw 'Existing editor module detected. Follow ANIMATION.md to merge manually.'}
$stage=Join-Path $root ('.mcp-'+[guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path "$stage\FlaxMCP" | Out-Null
Copy-Item "$PSScriptRoot\McpServer*.cs" "$stage\FlaxMCP"
Copy-Item "$PSScriptRoot\install\Plugin.cs.txt" "$stage\FlaxMcpEditorPlugin.cs"
Copy-Item "$PSScriptRoot\install\Build.cs.txt" "$stage\GameEditor.Build.cs"
[IO.File]::Copy($target,"$target.before-FlaxMCP")
Move-Item -LiteralPath $stage -Destination $module
[IO.File]::WriteAllText($target,$text.Replace('Modules.Add("Game");',"Modules.Add(`"Game`");`r`n        Modules.Add(`"GameEditor`");"))
Write-Output "Installed into $module. Recompile scripts in Flax."
