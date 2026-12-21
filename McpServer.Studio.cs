using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FlaxEditor;
using FlaxEngine;
using FlaxEngine.Tools;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Args = System.Collections.Generic.Dictionary<string,object>;

namespace FlaxMCP
{
    public partial class McpServer
    {
        private static string JsonResult(object data) => JsonConvert.SerializeObject(data);
        private static string StudioSchema(string fields)
        {
            var props = new JObject();
            var needed = new JArray();
            foreach (var field in fields.Split(' '))
            {
                var pair = field.TrimStart('*').Split(':');
                if (field.StartsWith("*")) needed.Add(pair[0]);
                var type = pair.Length == 1 ? "string" : pair[1];
                var spec = new JObject { ["type"] = type };
                if (type == "array") spec["items"] = new JObject { ["type"]="object" };
                props[pair[0]] = spec;
            }
            return new JObject { ["type"]="object", ["properties"]=props, ["required"]=needed,
                ["additionalProperties"]=false }.ToString(Formatting.None);
        }

        private void RegisterStudio()
        {
            void Add(string name, string description, string fields, Func<Args,string> action)
            {
                RegisterTool(name, description, StudioSchema(fields), args =>
                {
                    try { return action(args); }
                    catch (Exception e) { return JsonResult(new { error=e.GetBaseException().Message }); }
                });
            }
            const string vrm = "*path name spawn:boolean actor";
            Add("import_vrm","Import a local VRM 0.x/1.0 as a new skinned model with morphs. Optional spawn or replace actor by name.",vrm,a=>InvokeOnMainThread(()=>Vrm(a,false),180000));
            Add("convert_mtoon_materials","Reimport local VRM to a separate toon-inspired material variant. fill from 0 to 1 controls emissive albedo. Optional actor swaps its model.",vrm+" fill:number",a=>InvokeOnMainThread(()=>Vrm(a,true),180000));
            Add("retarget_mixamo","Map a Mixamo FBX or Flax skinned source onto a target actor. Optional clip is a Flax animation or animation-only FBX. Preview by default, apply=true saves on the model.","*actor *source clip apply:boolean",a=>InvokeOnMainThread(()=>Retarget(a),120000));
            Add("set_facial_expression","Set neutral, happy, sad, angry, surprised, blink or a named morph. Weight 0..1. Fade in seconds.","*actor *expression weight:number fade:number",a=>InvokeOnMainThread(()=>Expression(a)));
            Add("animate_character","Preview idle, sit, stand, walk, wave, nod, point or stop on a VRoid rig. Duration in seconds, distance in cm along local -Z.","*actor *action duration:number distance:number",a=>InvokeOnMainThread(()=>Animate(a)));
            Add("create_cinematic","Sequence an existing camera. Keys: time in seconds, position [x,y,z], rotation [pitch,yaw,roll] degrees, optional cut, action and expression. Optional actor for animation.","*camera *keys:array actor loop:boolean",a=>InvokeOnMainThread(()=>Sequence(a)));
            Add("render_video","Start a silent MP4 of the active game camera using FFmpeg. Requires a visible rendering game view. Use operation=status or cancel to manage the job.","operation seconds:number fps:integer",Video);
        }

        private AnimatedModel Character(Args a)
        {
            if (!(ResolveActor(a) is AnimatedModel model) || !model.SkinnedModel || model.SkinnedModel.WaitForLoaded())
                throw new ArgumentException("Expected a loaded AnimatedModel actor by name.");
            return model;
        }

        private static string LocalFile(string path, params string[] extensions)
        {
            if (string.IsNullOrWhiteSpace(path) || path.StartsWith(@"\\") || path.StartsWith("//"))
                throw new ArgumentException("Provide a local file path.");
            path=Path.GetFullPath(path,Globals.ProjectFolder);
            if (!File.Exists(path) || !extensions.Contains(Path.GetExtension(path),StringComparer.OrdinalIgnoreCase))
                throw new ArgumentException("File missing or unsupported extension: "+path);
            return path;
        }

        private static string Fresh(string label)
        {
            if (string.IsNullOrWhiteSpace(label) || label.Length>80 ||
                label.Any(c=>!char.IsLetterOrDigit(c) && c!='_' && c!='-' && c!=' '))
                throw new ArgumentException("Supply a simple name of up to 80 letters, digits, spaces, underscores or hyphens.");
            string folder=Path.Combine(Globals.ProjectFolder,"Content","FlaxMCP",label+"_"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            return Path.Combine(folder,label+".flax");
        }

        private static SkinnedModel ImportRig(string input,string output)
        {
            var options=ModelTool.Options.Default;
            options.Type=ModelTool.ModelType.SkinnedModel;
            options.ImportBlendShapes=true;
            options.ImportMaterials=true;
            options.ImportTextures=true;
            if (Editor.Import(input,output,options)) throw new IOException("Flax import failed. See Output Log.");
            var asset=Content.Load<SkinnedModel>(output);
            if (!asset || asset.WaitForLoaded() || asset.Bones.Length==0)
                throw new InvalidDataException("No valid skeleton after import.");
            return asset;
        }

        private string Vrm(Args a,bool toon)
        {
            string source=LocalFile(GetArgString(a,"path"),".vrm");
            string label=GetArgString(a,"name",Path.GetFileNameWithoutExtension(source))+(toon?"_Toon":"");
            string output=Fresh(label);
            string temp=Path.Combine(Globals.ProjectFolder,"McpSources",Path.GetFileName(Path.GetDirectoryName(output)));
            Directory.CreateDirectory(temp);
            string glb=Path.Combine(temp,label+".glb");
            var report=StudioFormats.ConvertVrm(source,glb,toon,GetArgFloat(a,"fill",.4f));
            {
                AnimatedModel actor=a.ContainsKey("actor")?Character(a):null;
                bool spawn=GetArgBool(a,"spawn",false);
                if (spawn && (actor || Level.Scenes.Length==0)) throw new ArgumentException("Spawn requires an open scene and no actor argument.");
                var model=ImportRig(glb,output);
                if (spawn) actor=new AnimatedModel {Name=label,Parent=Level.Scenes[0]};
                if (actor)
                {
                    ResetTrack(actor);
                    actor.SkinnedModel=model;
                }
                return JsonResult(new { output, source=glb, actor=actor?.Name, bones=model.Bones.Length,
                    morphs=model.BlendShapes, report });
            }
        }

        private string Retarget(Args a)
        {
            var target=Character(a).SkinnedModel;
            string input=LocalFile(GetArgString(a,"source"),".fbx",".flax");
            SkinnedModel source;
            if (input.EndsWith(".fbx",StringComparison.OrdinalIgnoreCase))
            {
                var output=Fresh("Mixamo");
                var copy=Path.Combine(Globals.ProjectFolder,"McpSources",Guid.NewGuid().ToString("N"),"Mixamo.fbx");
                Directory.CreateDirectory(Path.GetDirectoryName(copy));
                File.Copy(input,copy);
                source=ImportRig(copy,output);
            }
            else source=Content.Load<SkinnedModel>(input);
            if (!source || source.WaitForLoaded() || source==target) throw new ArgumentException("Supply a distinct source skeleton with skin.");
            var map=StudioFormats.Map(target.Nodes.Select(n=>n.Name),source.Nodes.Select(n=>n.Name));
            Guid asset=source.ID;
            string clipPath=null;
            if (a.ContainsKey("clip"))
            {
                clipPath=LocalFile(GetArgString(a,"clip"),".flax",".fbx");
                if(clipPath.EndsWith(".fbx",StringComparison.OrdinalIgnoreCase))
                {
                    var options=ModelTool.Options.Default;
                    options.Type=ModelTool.ModelType.Animation;
                    options.ImportMaterials=false;
                    options.ImportTextures=false;
                    var animPath=Fresh("Motion");
                    if(Editor.Import(clipPath,animPath,options))throw new IOException("Animation import failed.");
                    clipPath=animPath;
                }
                var clip=Content.Load<Animation>(clipPath);
                if (!clip || clip.WaitForLoaded()) throw new ArgumentException("Invalid animation clip.");
                asset=clip.ID;
            }
            bool apply=GetArgBool(a,"apply",false);
            if (apply)
            {
                if(map.Count<12 || !map.Keys.Any(n=>n.EndsWith("Hips"))) throw new ArgumentException("Too few matches to apply safely.");
                var old=target.SkeletonRetargets;
                var entries=old?.ToList()??new List<SkinnedModel.SkeletonRetarget>();
                if(entries.Any(e=>e.SourceAsset==asset)) throw new InvalidOperationException("Retarget already exists for this asset.");
                // Flax resolves animation -> source skeleton -> target. Both entries are necessary.
                if(!entries.Any(e=>e.SourceAsset==source.ID))
                    entries.Add(new SkinnedModel.SkeletonRetarget { SourceAsset=source.ID, SkeletonAsset=Guid.Empty, NodesMapping=map });
                if(asset!=source.ID)
                    entries.Add(new SkinnedModel.SkeletonRetarget { SourceAsset=asset, SkeletonAsset=source.ID, NodesMapping=new Dictionary<string,string>() });
                target.SkeletonRetargets=entries.ToArray();
                if (target.Save(false)) {target.SkeletonRetargets=old;throw new IOException("Could not save retarget.");}
            }
            return JsonResult(new { applied=apply, source=source.Path, clipPath, matched=map.Count, map });
        }
    }
}
