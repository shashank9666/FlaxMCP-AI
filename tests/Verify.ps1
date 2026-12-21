param([Parameter(Mandatory)][string]$Vrm,[Parameter(Mandatory)][string]$Fbx,[Parameter(Mandatory)][string]$Assembly,[string]$Flax='C:\Program Files (x86)\Flax\Flax_1.13')
$ErrorActionPreference='Stop'
$work=Join-Path ([IO.Path]::GetTempPath()) ('FlaxCheck-'+[guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $work | Out-Null
$bin=Join-Path $Flax 'Binaries\Editor\Win64\Development'
$assemblyPath=(Resolve-Path $Assembly).Path
$vrmPath=(Resolve-Path $Vrm).Path
$fbxPath=(Resolve-Path $Fbx).Path
Copy-Item "$PSScriptRoot\..\McpServer.StudioFormats.cs" $work
Copy-Item "$PSScriptRoot\Verify.cs.txt" "$work\Program.cs"
@"
<Project Sdk="Microsoft.NET.Sdk">
<PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net11.0</TargetFramework><NuGetAudit>false</NuGetAudit></PropertyGroup>
<ItemGroup>
<Reference Include="Newtonsoft.Json"><HintPath>$bin\Newtonsoft.Json.dll</HintPath></Reference>
<Reference Include="FlaxEngine.CSharp"><HintPath>$bin\FlaxEngine.CSharp.dll</HintPath></Reference>
<Reference Include="GameEditor.CSharp"><HintPath>$assemblyPath</HintPath></Reference>
</ItemGroup>
</Project>
"@ | Set-Content "$work\Verify.csproj"
$env:DOTNET_CLI_TELEMETRY_OPTOUT="1"
Push-Location $work
try {
    dotnet run --project Verify.csproj -- "$vrmPath" "$fbxPath"
    if($LASTEXITCODE -ne 0){throw 'Studio verification failed.'}
    ffmpeg -v error -f lavfi -i 'testsrc2=size=320x181:rate=24' -frames:v 12 -start_number 0 '%06d.png'
    if($LASTEXITCODE -ne 0){throw 'Could not generate test frames.'}
    ffmpeg -nostdin -v error -framerate 24 -i '%06d.png' -vf 'pad=ceil(iw/2)*2:ceil(ih/2)*2' -c:v libx264 -pix_fmt yuv420p -movflags +faststart preview.mp4
    if($LASTEXITCODE -ne 0){throw 'Encoder failed.'}
    $count=ffprobe -v error -select_streams v:0 -show_entries stream=nb_frames -of csv=p=0 preview.mp4
    if($count -ne '12'){throw "Unexpected frame count $count"}
    Write-Output "Verified $count MP4 frames. Test output in $work"
} finally {Pop-Location}
