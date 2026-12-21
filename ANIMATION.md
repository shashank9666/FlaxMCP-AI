# Animation tools for Flax 1.13

## Install on Windows

Close the target editor. Run from the root of this checkout in PowerShell for the BasicTemplate sample.

~~~powershell
$project = Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'Flax Projects\FlaxSamples\BasicTemplate'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Install.ps1 -Project $project
~~~

The installer adds Source/GameEditor and backs up Source/GameEditorTarget.Build.cs with a .before-FlaxMCP suffix. It stops if a GameEditor module exists. For an existing module, back up your sources and merge the root McpServer*.cs files into the module, replacing the previous server sources. Compare install/Build.cs.txt with your build rules. Keep one plugin entry point only, using install/Plugin.cs.txt if none exists. Rebuild scripts and reconnect the MCP client. Only one editor should serve the configured port. Reinstall updated sources manually after a pull.

## Example MCP arguments

Use absolute paths to local files. Import in edit mode. Save your scene before entering Play. Use unique actor names.

**import_vrm** reads a binary VRM, retains the original file, and generates a GLB under McpSources for skinned model import. Check the returned bone and morph counts. VRM spring physics and expression metadata are not recreated.

~~~json
{"path":"C:\\Avatars\\hero.vrm","name":"Hero","spawn":true}
~~~

**convert_mtoon_materials** creates a separate variant and optionally swaps an existing actor's model. Adjust fill between 0 and 1 to move some base color into emission. This approximates MToon using glTF materials. Outlines, rim lighting and exact color matching under exposure and tone mapping are unsupported.

~~~json
{"path":"C:\\Avatars\\hero.vrm","actor":"Hero","fill":0.4}
~~~

**retarget_mixamo** requires a skinned source. An animation-only clip is optional. Preview imports FBX assets but leaves the target mapping untouched. Inspect matches before repeating with apply set to true to save the model. Use the resulting clip in an animation graph. Bone matching does not correct arbitrary rest poses.

~~~json
{"actor":"Hero","source":"C:\\Motion\\Remy.fbx","clip":"C:\\Motion\\idle.fbx","apply":false}
~~~

## Play mode

Disable competing pose and camera scripts before preview. These controls are session-only.

**set_facial_expression** accepts happy, sad, angry, surprised, blink, neutral or a morph name. Send neutral to release a held expression.

~~~json
{"actor":"Hero","expression":"happy","fade":0.3,"weight":0.8}
~~~

**animate_character** supports idle, sit, stand, walk, wave, point, nod and stop. Procedural poses target VRoid proportions. Position the actor at the seat manually. Walking follows local negative Z with distance in centimeters. There is no collision or sofa detection.

~~~json
{"actor":"Hero","action":"sit","duration":1.4}
~~~

**create_cinematic** drives an existing camera with time in seconds, position in centimeters and Euler angles in degrees. Start at zero and increase time strictly. A cut jumps to the destination key. Use the active game camera for export.

~~~json
{"camera":"Camera","actor":"Hero","loop":false,"keys":[{"time":0,"position":[0,140,-350],"rotation":[0,0,0],"action":"stand"},{"time":2,"position":[0,140,-250],"rotation":[0,0,0],"expression":"happy","action":"wave"},{"time":4,"position":[50,150,-180],"rotation":[0,-15,0],"cut":true},{"time":5,"position":[50,150,-170],"rotation":[0,-15,0]}]}
~~~

**render_video** requires FFmpeg with libx264 on PATH before editor startup. Keep Game view rendering. Each job retains PNG frames and a silent preview.mp4 in a unique project Renders directory. Allow space for all frames. Only plugin motion uses fixed capture steps. Physics and unrelated scripts continue in real time.

~~~json
{"operation":"start","fps":24,"seconds":5}
~~~

Poll with {"operation":"status"} or request cancellation with {"operation":"cancel"}.

## Offline verification

After building GameEditorTarget, run with .NET 11, FFmpeg, ffprobe, a VRoid VRM and Mixamo FBX. These tests exercise file conversion, bone matching, registered schemas and synthetic frames. They do not start Flax or test viewport output.

~~~powershell
$project = Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'Flax Projects\FlaxSamples\BasicTemplate'
$assembly = Join-Path $project 'Binaries\GameEditorTarget\Windows\x64\Development\GameEditor.CSharp.dll'
.\tests\Verify.ps1 -Vrm C:\Avatars\hero.vrm -Fbx C:\Motion\Remy.fbx -Assembly $assembly
~~~
