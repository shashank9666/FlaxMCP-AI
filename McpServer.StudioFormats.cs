using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace FlaxMCP
{
    internal static class StudioFormats
    {
        // Repack only the GLB JSON chunk. Buffer views and embedded textures stay byte-identical.
        internal static object ConvertVrm(string path,string output,bool toon,float fill)
        {
            if(!float.IsFinite(fill)||fill<0||fill>1) throw new ArgumentException("fill must be 0..1");
            using var input=File.OpenRead(path);
            using var reader=new BinaryReader(input);
            if(reader.ReadUInt32()!=0x46546c67 || reader.ReadUInt32()!=2 || reader.ReadUInt32()!=input.Length)
                throw new InvalidDataException("Expected GLB 2.0 with a valid file length.");
            int size=reader.ReadInt32();
            if(size<=0 || size>32*1024*1024 || size%4!=0 || reader.ReadUInt32()!=0x4e4f534a || size>input.Length-20)
                throw new InvalidDataException("Invalid JSON chunk.");
            var doc=JObject.Parse(Encoding.UTF8.GetString(reader.ReadBytes(size)));
            var ext=doc["extensions"];
            var vrm=ext?["VRMC_vrm"]??ext?["VRM"];
            if(vrm==null || doc["skins"] is not JArray skins || skins.Count==0)
                throw new InvalidDataException("No VRM humanoid or skins.");
            foreach(string collection in new[]{"images","buffers"})
                foreach(var item in doc[collection]??new JArray())
                    if(item["uri"]!=null) throw new InvalidDataException("Only embedded buffer views are supported.");
            int converted=0;
            var mats=doc["materials"] as JArray??new JArray();
            for(int i=0;i<mats.Count && toon;i++)
            {
                var m=mats[i];
                var mt=m["extensions"]?["VRMC_materials_mtoon"];
                var legacy=(vrm["materialProperties"] as JArray)?.ElementAtOrDefault(i);
                if(mt==null && (string)legacy?["shader"]!="VRM/MToon") continue;
                var p=(JObject)(m["pbrMetallicRoughness"]??=new JObject());
                var tint=p["baseColorFactor"]??legacy?["vectorProperties"]?["_Color"]??new JArray(1,1,1,1);
                var shade=mt?["shadeColorFactor"]??legacy?["vectorProperties"]?["_ShadeColor"]??new JArray(1,1,1);
                var baseRgb=new JArray();
                var glow=new JArray();
                for(int c=0;c<3;c++)
                {
                    double value=(double)tint[c];
                    double contribution=value*fill*(.75+.25*(double)shade[c]);
                    baseRgb.Add(Math.Clamp(value-contribution,0,1));
                    glow.Add(Math.Clamp(contribution+((double?)m["emissiveFactor"]?[c]??0),0,1));
                }
                baseRgb.Add((double?)tint[3]??1);
                p["baseColorFactor"]=baseRgb;
                p["metallicFactor"]=0;
                p["roughnessFactor"]=1;
                if(p["baseColorTexture"]!=null) m["emissiveTexture"]=p["baseColorTexture"].DeepClone();
                m["emissiveFactor"]=glow;
                (m["extensions"] as JObject)?.Remove("KHR_materials_unlit");
                converted++;
            }
            if(toon && converted==0) throw new InvalidDataException("No supported MToon materials.");
            if(toon && doc["extensionsRequired"] is JArray required)
                foreach(var token in required.Where(x=>(string)x=="KHR_materials_unlit").ToArray()) token.Remove();
            byte[] json=Encoding.UTF8.GetBytes(doc.ToString(Formatting.None));
            int padded=(json.Length+3)&~3;
            using var writer=new BinaryWriter(new FileStream(output,FileMode.CreateNew,FileAccess.Write));
            writer.Write(0x46546c67);writer.Write(2);writer.Write(checked((uint)(input.Length-size+padded)));
            writer.Write(padded);writer.Write(0x4e4f534a);writer.Write(json);
            for(int i=json.Length;i<padded;i++) writer.Write((byte)32);
            input.CopyTo(writer.BaseStream);
            return new {version=ext["VRMC_vrm"]!=null?"1.0":"0.x",materials=mats.Count,converted};
        }

        internal static string Bone(string name)
        {
            var key=name.Split(':').Last().Replace("mixamorig","",StringComparison.OrdinalIgnoreCase)
                .Replace("J_Bip_L_","Left").Replace("J_Bip_R_","Right").Replace("J_Bip_C_","").Replace("_","");
            if(key=="Chest") return "Spine1";
            if(key=="UpperChest") return "Spine2";
            foreach(string side in new[]{"Left","Right"})
            {
                if(!key.StartsWith(side,StringComparison.Ordinal)) continue;
                var part=key.Substring(side.Length);
                if(part.Length>0 && char.IsDigit(part.Last()) && !part.StartsWith("Hand"))
                    part="Hand"+part.Replace("Little","Pinky");
                return side+(part switch {"UpperArm"=>"Arm","LowerArm"=>"ForeArm","UpperLeg"=>"UpLeg","LowerLeg"=>"Leg",_=>part});
            }
            return key;
        }

        internal static Dictionary<string,string> Map(IEnumerable<string> target,IEnumerable<string> source)
        {
            var lookup=source.GroupBy(Bone,StringComparer.OrdinalIgnoreCase).Where(g=>g.Count()==1)
                .ToDictionary(g=>g.Key,g=>g.First(),StringComparer.OrdinalIgnoreCase);
            var result=new Dictionary<string,string>();
            foreach(string name in target)
                if(lookup.TryGetValue(Bone(name),out string actual)) result[name]=actual;
            return result;
        }
    }
}
