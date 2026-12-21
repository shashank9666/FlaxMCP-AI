using System;
using System.Collections.Generic;
using System.Linq;
using FlaxEngine;
using Newtonsoft.Json.Linq;
using Args = System.Collections.Generic.Dictionary<string,object>;

namespace FlaxMCP
{
    public partial class McpServer
    {
        private readonly Dictionary<Guid,Performance> performers=new();
        private Shot currentShot;
        private bool ticking;
        private static float Smooth(float x) { x=Math.Clamp(x,0,1);return x*x*(3-2*x); }
        private static float Range(float value,float min,float max)
        {
            if(!float.IsFinite(value)||value<min||value>max) throw new ArgumentOutOfRangeException(nameof(value),$"Expected {min} through {max}");
            return value;
        }

        private sealed class Performance
        {
            public readonly AnimatedModel Body;
            public readonly SkinnedModel Rig;
            private readonly SkeletonNode[] nodes;
            private readonly Matrix[] pose;
            private readonly Matrix[] original;
            private readonly HashSet<string> shapes;
            private readonly Dictionary<string,float> from=new();
            private readonly Dictionary<string,float> originalFace=new();
            private string face;
            private float weight,fade,faceAge;
            private string action;
            private float age,duration,initialSeat,seat,distance;
            private Vector3 origin;
            private readonly Vector3 start;
            public Performance(AnimatedModel body)
            {
                Body=body; Rig=body.SkinnedModel; nodes=Rig.Nodes;
                pose=new Matrix[nodes.Length]; shapes=new HashSet<string>(Rig.BlendShapes);
                Body.GetCurrentPose(out original,false);
                start=origin=body.Position;
            }
            public void Restore()
            {
                if(!Body||Body.SkinnedModel!=Rig)return;
                if(action!=null && original?.Length==pose.Length) Body.SetCurrentPose(original,false);
                if(action=="walk") Body.Position=origin;
                foreach(var pair in originalFace)Body.SetBlendShapeWeight(pair.Key,pair.Value);
            }
            public void Restart()
            {
                if(action!=null)Body.Position=start;
                seat=0;action=null;
                foreach(var pair in originalFace)Body.SetBlendShapeWeight(pair.Key,pair.Value);
                face=null;from.Clear();
            }
            public string Shape(string expression)
            {
                string key=expression switch {
                    "neutral"=>"", "happy"=>"Fcl_ALL_Joy", "sad"=>"Fcl_ALL_Sorrow",
                    "angry"=>"Fcl_ALL_Angry","surprised"=>"Fcl_ALL_Surprised","blink"=>"Fcl_EYE_Close",
                    _=>expression };
                if(key==null || (key!=""&&!shapes.Contains(key))) throw new ArgumentException("Unknown expression or morph: "+expression);
                return key;
            }
            public void SetFace(string expression,float amount,float seconds)
            {
                string key=Shape(expression);
                if(key!=""&&!originalFace.ContainsKey(key))originalFace.Add(key,Body.GetBlendShapeWeight(key));
                foreach(string name in originalFace.Keys)from[name]=Body.GetBlendShapeWeight(name);
                face=key;weight=amount;fade=seconds;faceAge=0;
            }
            public void Validate(string value)
            {
                if(value is not ("idle" or "sit" or "stand" or "walk" or "wave" or "nod" or "point"))
                    throw new ArgumentException("Invalid action: "+value);
                if(!nodes.Any(n=>n.Name=="J_Bip_C_Hips"))throw new ArgumentException("Requires a J_Bip VRoid skeleton.");
            }
            public void Move(string value,float seconds,float cm)
            {
                Validate(value);
                action=value;duration=seconds;age=0;initialSeat=seat;distance=cm;origin=Body.Position;
            }
            public void Tick(float dt)
            {
                if(face!=null)
                {
                    faceAge+=dt;
                    float alpha=fade==0?1:Smooth(faceAge/fade);
                    foreach(var v in from)
                    {
                        float desired=v.Key==face?weight:0;
                        if(face=="Fcl_EYE_Close")desired*=1-Smooth((faceAge-fade-.04f)/.14f);
                        Body.SetBlendShapeWeight(v.Key,v.Value+alpha*(desired-v.Value));
                    }
                }
                if(action==null)return;
                age+=dt;
                float u=Math.Clamp(age/duration,0,1);
                float smooth=Smooth(u);
                float arch=4*smooth*(1-smooth);
                float envelope=Smooth(u*5)*Smooth((1-u)*5);
                float breathe=MathF.Sin(age*1.55f);
                float load=0;
                if(action=="sit"||action=="stand"||action=="walk")
                {
                    float target=action=="sit"?1:0;
                    seat=initialSeat+(target-initialSeat)*smooth;
                    load=arch*MathF.Abs(target-initialSeat);
                }
                float lean=seat*6+load*32;
                float walk=action=="walk"?envelope:0;
                float phase=2*MathF.PI*u*Math.Max(1,MathF.Round(Math.Abs(distance)/125));
                if(action=="walk")Body.Position=origin+Vector3.Transform(new Vector3(0,0,-distance*smooth),Body.Orientation);
                float gesture=action=="wave"||action=="point"?envelope:0;
                // VRoid proportions, in model centimetres. Counter-rotate the ankle as knees flex.
                float h=76.8f-38*seat;
                float d=3.65f+36*seat;
                float r=MathF.Sqrt(h*h+d*d);
                float Angle(float a)=>57.29578f*MathF.Acos(Math.Clamp(a,-1,1));
                float hip=57.29578f*MathF.Atan2(d,h)+Angle((35.6f*35.6f+r*r-41.4f*41.4f)/(71.2f*r))+1.2f;
                float knee=Angle((r*r-35.6f*35.6f-41.4f*41.4f)/(2*35.6f*41.4f))-2.6f;
                for(int i=0;i<nodes.Length;i++)
                {
                    var node=nodes[i];var local=node.LocalTransform;string n=node.Name;
                    float x=0,y=0,z=0;
                    if(n=="J_Bip_C_Hips")local.Translation+=new Vector3(1.8f*walk*MathF.Cos(phase),-38*seat-2*walk*MathF.Abs(MathF.Sin(phase)),36*seat);
                    else if(n=="J_Bip_C_Spine"){x=-.61f*lean+.6f*breathe;z=MathF.Sin(age*.9f);}
                    else if(n=="J_Bip_C_Chest"){x=-.39f*lean-1.2f*breathe;y=walk*6*MathF.Sin(phase);}
                    else if(n=="J_Bip_C_Head")x=lean*.58f-(action=="nod"?17*arch:0);
                    else if(n.StartsWith("J_Bip_L_",StringComparison.Ordinal)||n.StartsWith("J_Bip_R_",StringComparison.Ordinal))
                    {
                        float s=n[6]=='L'?1:-1;
                        float stride=s*MathF.Sin(phase)*walk;
                        float bend=walk*37*MathF.Max(0,s*MathF.Cos(phase));
                        float arm=s<0?gesture:0;
                        if(n.EndsWith("UpperLeg"))x=hip+25*stride+.48f*bend;
                        else if(n.EndsWith("LowerLeg"))x=-knee-bend;
                        else if(n.EndsWith("_Foot"))x=knee-hip-14*stride+.35f*bend;
                        else if(n.EndsWith("Shoulder"))z=s*(-3+.5f*breathe+6*arm);
                        else if(n.EndsWith("UpperArm"))
                        {
                            float lift=5+21*seat+14*load-21*stride;
                            float roll=-s*(76-5*load);
                            if(action=="point")lift+=(88-lift)*arm;
                            if(action=="wave")roll+=(12-roll)*arm;
                            local.Orientation=Quaternion.Euler(lift,0,0)*local.Orientation*Quaternion.Euler(0,0,roll);
                        }
                        else if(n.EndsWith("LowerArm"))
                        {
                            y=s*(10+34*seat+7*load)*(1-arm);
                            z=-s*(8+12*seat)*(1-arm);
                            if(action=="wave")z-=arm*(93+13*MathF.Sin(6*MathF.PI*u));
                        }
                        else if(n.EndsWith("Hand"))z=action=="wave"?arm*15*MathF.Sin(6*MathF.PI*u-.5f):0;
                        else if(n.Contains("Index")||n.Contains("Middle")||n.Contains("Ring")||n.Contains("Little"))
                            z=-s*(13-8*seat+(action=="point"&&!n.Contains("Index")?40*arm:-12*arm));
                    }
                    local.Orientation=local.Orientation*Quaternion.Euler(x,y,z);
                    local.GetWorld(out Matrix matrix);
                    pose[i]=node.ParentIndex<0?matrix:matrix*pose[node.ParentIndex];
                }
                Body.SetCurrentPose(pose,false);
            }
        }

        private void ResetTrack(AnimatedModel body)
        {
            if(performers.Remove(body.ID,out var track))
            {
                if(currentShot?.Track==track)currentShot=null;
                track.Restore();
            }
        }
        private Performance Track(AnimatedModel body)
        {
            if(!performers.TryGetValue(body.ID,out var p)||p.Rig!=body.SkinnedModel)
                performers[body.ID]=p=new Performance(body);
            StartStudio();
            return p;
        }
        private string Expression(Args a)
        {
            var body=Character(a);var p=Track(body);
            p.SetFace(GetArgString(a,"expression"),Range(GetArgFloat(a,"weight",1),0,1),Range(GetArgFloat(a,"fade",GetArgString(a,"expression")=="blink"?.07f:.22f),0,10));
            p.Tick(0);
            return JsonResult(new {ok=true,actor=body.Name});
        }
        private string Animate(Args a)
        {
            var body=Character(a);string action=GetArgString(a,"action");
            if(action=="stop")ResetTrack(body);
            else
            {
                var track=Track(body);
                track.Move(action,Range(GetArgFloat(a,"duration",1.8f),.05f,3600),Range(GetArgFloat(a,"distance",200),-100000,100000));
                track.Tick(0);
            }
            return JsonResult(new {ok=true,actor=body.Name,action});
        }
        private void StartStudio()
        {
            if(ticking)return;
            ticking=true;
            Scripting.LateUpdate+=StudioTick;
        }
        private void StopStudio()
        {
            cancelCapture=true;
            if(ticking)Scripting.LateUpdate-=StudioTick;
            ticking=false;
            foreach(var track in performers.Values)track.Restore();
            performers.Clear();currentShot=null;
        }
        private void StudioTick()
        {
            if(fixedCapture)return;
            try { AdvanceStudio(Math.Clamp(Time.DeltaTime,0,.15f)); }
            catch(Exception ex){Debug.LogException(ex);StopStudio();}
        }
        private void AdvanceStudio(float dt)
        {
            foreach(var pair in performers.ToArray())
                if(!pair.Value.Body||pair.Value.Body.SkinnedModel!=pair.Value.Rig)performers.Remove(pair.Key);
            if(currentShot!=null && (!currentShot.Camera || (currentShot.Track!=null && !currentShot.Track.Body)))currentShot=null;
            currentShot?.Advance(dt);
            foreach(var track in performers.Values)track.Tick(dt);
        }
    }
}
