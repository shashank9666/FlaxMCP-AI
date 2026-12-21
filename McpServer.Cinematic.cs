using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FlaxEditor;
using FlaxEngine;
using Newtonsoft.Json.Linq;
using Args = System.Collections.Generic.Dictionary<string,object>;

namespace FlaxMCP
{
    public partial class McpServer
    {
        private sealed class Key
        {
            public float Time,Duration,Distance;
            public Vector3 Position;
            public Quaternion Rotation;
            public bool Cut;
            public string Action,Expression;
            private static Vector3 Triple(JToken value)
            {
                if(value is not JArray a||a.Count!=3)throw new ArgumentException("Expected a three-number vector.");
                return new Vector3(Range((float)a[0],-1e7f,1e7f),Range((float)a[1],-1e7f,1e7f),Range((float)a[2],-1e7f,1e7f));
            }
            public Key(JToken data,Performance track)
            {
                Time=Range((float)data["time"],0,3600);
                Position=Triple(data["position"]);
                var v=Triple(data["rotation"]);
                Rotation=Quaternion.Euler(v.X,v.Y,v.Z);
                Cut=(bool?)data["cut"]??false;
                Action=(string)data["action"]; Expression=(string)data["expression"];
                Duration=Range((float?)data["duration"]??1.8f,.05f,3600);
                Distance=Range((float?)data["distance"]??200,-100000,100000);
                if((Action!=null||Expression!=null)&&track==null)throw new ArgumentException("Specify actor for motion cues.");
                if(Action!=null)track.Validate(Action);
                if(Expression!=null)track.Shape(Expression);
            }
        }

        private sealed class Shot
        {
            public Camera Camera;
            public Performance Track;
            public Key[] Keys;
            public bool Loop;
            private float clock;
            private int next;
            public void Rewind()
            {
                Track?.Restart();
                next=0;clock=0;Advance(0);
            }
            public void Advance(float dt)
            {
                clock+=dt;
                if(clock>=Keys[^1].Time && Loop)
                {
                    clock%=Keys[^1].Time;next=0;
                    Track?.Restart();
                }
                while(next<Keys.Length && Keys[next].Time<=clock)
                {
                    var key=Keys[next++];
                    if(key.Action!=null)Track.Move(key.Action,key.Duration,key.Distance);
                    if(key.Expression!=null)Track.SetFace(key.Expression,1,key.Expression=="blink"?.07f:.25f);
                }
                var a=Keys[next-1];
                var b=Keys[Math.Min(next,Keys.Length-1)];
                float blend=b.Cut||b==a?0:Smooth((clock-a.Time)/(b.Time-a.Time));
                Camera.Position=Vector3.Lerp(a.Position,b.Position,blend);
                Camera.Orientation=Quaternion.Slerp(a.Rotation,b.Rotation,blend);
            }
        }
        private string Sequence(Args a)
        {
            var camera=FindActorByName(GetArgString(a,"camera")) as Camera;
            if(!camera)throw new ArgumentException("Camera not found.");
            var track=a.ContainsKey("actor")?Track(Character(a)):null;
            var keys=JArray.FromObject(a["keys"]).Select(token=>new Key(token,track)).ToArray();
            if(keys.Length<2||keys[0].Time!=0||keys.Skip(1).Where((k,i)=>k.Time<=keys[i].Time).Any())
                throw new ArgumentException("Use at least two strictly increasing keys starting at zero.");
            currentShot=new Shot {Camera=camera,Track=track,Keys=keys,Loop=GetArgBool(a,"loop",false)};
            currentShot.Rewind();StartStudio();
            return JsonResult(new {ok=true,seconds=keys[^1].Time,active=Camera.MainCamera==camera,preview="session"});
        }

        private volatile bool fixedCapture,cancelCapture;
        private readonly object captureLock=new();
        private volatile string captureStatus="{\"state\":\"idle\"}";
        private Task captureTask;
        private string Video(Args a)
        {
            lock(captureLock)
            {
                string op=GetArgString(a,"operation","start");
                if(op=="status")return captureStatus;
                if(op=="cancel"){cancelCapture=true;return captureStatus;}
                if(op!="start")throw new ArgumentException("Unknown operation.");
                if(captureTask!=null&&!captureTask.IsCompleted)throw new InvalidOperationException("A capture is active.");
                int fps=(int)Range(GetArgInt(a,"fps",24),1,60);
                var config=InvokeOnMainThread(()=>
                {
                    if(!Editor.Instance.StateMachine.IsPlayMode)throw new InvalidOperationException("Start Play mode and open the Game view first.");
                    if(currentShot!=null && Camera.MainCamera!=currentShot.Camera)throw new InvalidOperationException("The shot camera must be the main game camera.");
                    float seconds=Range(GetArgFloat(a,"seconds",currentShot?.Keys[^1].Time??5),.1f,120);
                    string directory=Path.Combine(Globals.ProjectFolder,"Renders",Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(directory);
                    return (directory,count:(int)Math.Ceiling(seconds*fps));
                });
                cancelCapture=false;
                captureStatus=JsonResult(new {state="starting",config.directory});
                captureTask=Task.Run(()=>CaptureFrames(config.directory,config.count,fps));
                return captureStatus;
            }
        }
        private void CaptureFrames(string directory,int count,int fps)
        {
            string output=Path.Combine(directory,"preview.mp4");
            try
            {
                InvokeOnMainThread(()=>{fixedCapture=true;currentShot?.Rewind();return true;});
                for(int i=0;i<count;i++)
                {
                    if(cancelCapture)throw new OperationCanceledException();
                    string file=Path.Combine(directory,i.ToString("D6")+".png");
                    float step=i==0?0:1f/fps;
                    InvokeOnMainThread(()=>
                    {
                        if(!Editor.Instance.StateMachine.IsPlayMode)throw new InvalidOperationException("Play mode ended.");
                        AdvanceStudio(step);
                        Editor.Instance.Windows.GameWin.TakeScreenshot(file);
                        return true;
                    });
                    if(!WaitForCompleteFile(file,15000,out _))throw new IOException("Game view capture timed out.");
                    captureStatus=JsonResult(new {state="capturing",frames=i+1,count,directory});
                }
                fixedCapture=false;
                captureStatus=JsonResult(new {state="encoding",directory});
                var info=new System.Diagnostics.ProcessStartInfo("ffmpeg.exe")
                {
                    UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true
                };
                foreach(string arg in new[]{"-nostdin","-v","error","-framerate",fps.ToString(),"-i",Path.Combine(directory,"%06d.png"),"-vf","pad=ceil(iw/2)*2:ceil(ih/2)*2","-c:v","libx264","-pix_fmt","yuv420p","-movflags","+faststart",output})
                    info.ArgumentList.Add(arg);
                using var process=System.Diagnostics.Process.Start(info);
                var errors=process.StandardError.ReadToEndAsync();
                while(!process.WaitForExit(250))
                    if(cancelCapture){process.Kill();throw new OperationCanceledException();}
                if(process.ExitCode!=0||!File.Exists(output)||new FileInfo(output).Length==0)throw new IOException("FFmpeg failed: "+errors.GetAwaiter().GetResult());
                captureStatus=JsonResult(new {state="complete",output,count,fps});
            }
            catch(OperationCanceledException){captureStatus=JsonResult(new {state="cancelled",directory});}
            catch(Exception e){captureStatus=JsonResult(new {state="failed",directory,error=e.GetBaseException().Message});}
            finally {fixedCapture=false;}
        }
    }
}
