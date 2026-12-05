using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace Amk
{
    internal static class LayerRenderer
    {
        const int Hz = 48000, Samples = Hz * 10;
        static int Sample(double t) { return Math.Max(0,Math.Min(Samples,(int)Math.Round(t*Hz))); }

        static float[] Decode(IEnumerable<string> input, string filter, CancellationToken ct)
        {
            var args = new List<string>(input);
            args.AddRange(new[]{"-vn","-map","0:a:0","-af",filter+",aformat=sample_rates=48000:channel_layouts=stereo,apad=whole_len=480000,atrim=end_sample=480000",
                "-ar","48000","-ac","2","-f","f32le","pipe:1"});
            var data = new byte[Samples*2*4];
            Media.FF(args,ct,s=> { if(Media.ReadBlock(s,data,0,data.Length)!=data.Length) throw new InvalidDataException("O áudio da camada está incompleto."); });
            var pcm = new float[Samples*2];
            Buffer.BlockCopy(data,0,pcm,0,data.Length);
            return pcm;
        }

        // Match the original voice to the same visual anchor intervals chosen by Beat Sync.
        static float[] Voice(string file, Check basis, Plan plan, CancellationToken ct)
        {
            var info = Media.Inspect(file,ct);
            if(info.Aud==null) return new float[Samples*2];
            var result = new float[Samples*2];
            for(int i=1;i<plan.Marks.Count;i++)
            {
                var a=plan.Marks[i-1]; var b=plan.Marks[i];
                double from=info.VStart+basis.SourceStart+a.Source, length=b.Source-a.Source;
                int first=Sample(a.Target), last=Sample(b.Target);
                if(last<=first || length<=0) continue;
                var args=new List<string>{"-copyts"};
                if(from>1) args.AddRange(new[]{"-noaccurate_seek","-seek_timestamp","1","-ss",Media.F(from-1)});
                args.AddRange(new[]{"-i",file});
                string filter="atrim=start="+Media.F(from)+":end="+Media.F(from+length)+
                    ",aresample=48000:async=1:first_pts="+(long)Math.Round(from*Hz)+",atrim=end_sample="+(long)Math.Round(length*Hz)+
                    ",asetpts=PTS-STARTPTS,apad=pad_dur=0.25,atempo="+Media.F(length/(b.Target-a.Target));
                var piece=Decode(args,filter,ct);
                Array.Copy(piece,0,result,2*first,2*(last-first));
            }
            return result;
        }

        static void Mix(float[] dest,float[] input,List<LayerClip> clips,double gain)
        {
            if (gain <= 0) return;
            foreach(var c in clips)
            {
                if(c.Muted || c.Gain<=0) continue;
                MixClip(dest,input,c.At,c.From,c.Length,c.Gain*gain);
            }
        }

        static void MixClip(float[] dest,float[] input,double atTime,double fromTime,double length,double gain)
        {
            int at=Sample(atTime), from=Sample(fromTime), n=Math.Min(Sample(atTime+length)-at,Samples-from);
            for(int i=0;i<2*n;i++) dest[2*at+i]+=(float)gain*input[2*from+i];
        }

        static float[] DecodeAdditional(string file,double start,double length,CancellationToken ct)
        {
            var args=new List<string>{"-copyts"};
            if(start>1) args.AddRange(new[]{"-noaccurate_seek","-seek_timestamp","1","-ss",Media.F(start-1)});
            args.AddRange(new[]{"-i",file});
            string filter="atrim=start="+Media.F(start)+":end="+Media.F(start+length)+
                ",aresample=48000:async=1:first_pts="+(long)Math.Round(start*Hz)+",asetpts=PTS-STARTPTS";
            return Decode(args,filter,ct);
        }

        static void WriteMix(string file,float[] mix,double gain)
        {
            using(var w=new BinaryWriter(File.Create(file)))
            {
                w.Write(Encoding.ASCII.GetBytes("RIFF")); w.Write(36+mix.Length*2); w.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
                w.Write(16); w.Write((short)1); w.Write((short)2); w.Write(Hz); w.Write(Hz*4); w.Write((short)4); w.Write((short)16);
                w.Write(Encoding.ASCII.GetBytes("data")); w.Write(mix.Length*2);
                foreach(float value in mix) w.Write((short)Math.Round(Math.Max(-1,Math.Min(1,value*gain))*32767));
            }
        }

        internal static bool SamePicture(List<LayerClip> clips)
        {
            double end=0;
            foreach(var clip in clips)
            {
                if(Math.Abs(clip.At-clip.From)>.000001 || Math.Abs(clip.At-end)>.000001) return false;
                end=clip.End;
            }
            return Math.Abs(end-10)<.000001;
        }

        sealed class Piece
        {
            internal int Source, Count;
            internal string Overlay, Encoded;
            internal double OverlayFrom;

            internal Piece Slice(int first,int count,double fps)
            {
                return new Piece { Source=Source<0?-1:Source+first, Count=count, Overlay=Overlay, OverlayFrom=OverlayFrom+first/fps };
            }
        }
        static List<Piece> Pieces(List<LayerClip> clips,double rate,int count)
        {
            int end=0;
            var pieces=new List<Piece>();
            foreach(var c in clips)
            {
                int start=Math.Max(end,(int)Math.Round(c.At*rate));
                int last=Math.Min(count,(int)Math.Round(c.End*rate));
                if(start>end) pieces.Add(new Piece{Source=-1,Count=start-end});
                if(last>start) pieces.Add(new Piece{Source=Math.Min(count-(last-start),(int)Math.Round(c.From*rate)),Count=last-start});
                end=last;
            }
            if(end<count) pieces.Add(new Piece{Source=-1,Count=count-end});
            return pieces;
        }

        static List<Piece> AddPicture(List<Piece> pieces,string file,double at,double from,double length,Probe output)
        {
            int first=Math.Max(0,(int)Math.Round(at*output.Fps));
            int last=Math.Min(output.Frames,(int)Math.Round((at+length)*output.Fps));
            if(last<=first) return pieces;
            var result=new List<Piece>(pieces.Count+2);
            int start=0;
            foreach(var piece in pieces)
            {
                int end=start+piece.Count;
                if(end<=first || start>=last) result.Add(piece);
                else
                {
                    if(start<first) result.Add(piece.Slice(0,first-start,output.Fps));
                    if(start<=first) result.Add(new Piece { Source=-1, Count=last-first, Overlay=file, OverlayFrom=from });
                    if(end>last) result.Add(piece.Slice(last-start,end-last,output.Fps));
                }
                start=end;
            }
            return result;
        }

        static string EncodePieces(string dir,string input,Probe info,List<Piece> pieces,string codec,CancellationToken ct)
        {
            var manifest=new List<string>{"ffconcat version 1.0"};
            foreach(var p in pieces)
            {
                int i=manifest.Count;
                string name="clip-"+i+".mp4";
                var args=new List<string>{"-y","-threads","2"};
                if(p.Overlay!=null)
                {
                    string width=info.W.ToString(),height=info.H.ToString(),sar=Media.F(info.Sar);
                    string resize="scale=w='max(2,trunc(min("+width+","+height+"*dar/"+sar+")/2)*2)':"+
                        "h='max(2,trunc(min("+height+","+width+"*"+sar+"/dar)/2)*2)'";
                    string filter=resize+",pad="+width+":"+height+":(ow-iw)/2:(oh-ih)/2,setsar="+sar+
                        ",fps="+Media.F(info.Fps)+",tpad=stop_mode=clone:stop_duration="+Media.F(1/info.Fps);
                    args.AddRange(new[]{"-seek_timestamp","1","-ss",Media.F(Math.Max(0,p.OverlayFrom)),"-i",p.Overlay,
                        "-map","0:V:0","-vf",filter,"-map_metadata","-1"});
                }
                else if(p.Source<0)
                    args.AddRange(new[]{"-f","lavfi","-i","color=c=black:s="+info.W+"x"+info.H+":r="+Media.F(info.Fps),"-vf","setsar="+Media.F(info.Sar)});
                else args.AddRange(new[]{"-ss",Media.F(p.Source/info.Fps),"-i",input,"-map","0:V:0"});
                args.AddRange(new[]{"-an","-frames:v",p.Count.ToString(),"-c:v",codec,"-pix_fmt","yuv420p","-threads","3"});
                if(codec=="libx264") args.AddRange(new[]{"-crf","15","-preset","fast"});
                else if(codec=="h264_qsv") args.AddRange(new[]{"-global_quality","16"});
                else if(codec=="h264_nvenc") args.AddRange(new[]{"-cq","16","-b:v","0"});
                else args.AddRange(new[]{"-rc","cqp","-qp_i","16","-qp_p","17"});
                var tags=new[]{info.Space,info.Range,info.Prim,info.Trc};
                var names=new[]{"-colorspace","-color_range","-color_primaries","-color_trc"};
                for(int k=0;k<tags.Length;k++) if(!string.IsNullOrEmpty(tags[k]) && tags[k]!="unknown" && tags[k]!="reserved")
                    args.AddRange(new[]{names[k],tags[k]});
                p.Encoded=Path.Combine(dir,name);
                args.AddRange(new[]{"-video_track_timescale","90000",p.Encoded});
                Media.FF(args,ct);
                manifest.Add("file '"+name+"'");
                manifest.Add("duration "+Media.F(p.Count/info.Fps));
            }
            string path=Path.Combine(dir,"clips.ffconcat");
            File.WriteAllLines(path,manifest,new UTF8Encoding(false));
            return path;
        }

        internal static Check Compose(LayerSequence layers,string input,string output,string original,Check basis,Plan plan,
            CancellationToken ct,Action<string> status)
        {
            if(File.Exists(output))throw new IOException("O destino das camadas já existe.");
            string dir=Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(output),"amk-camadas-"+Guid.NewGuid().ToString("N"))).FullName;
            try
            {
                status("Mixando as camadas de áudio");
                var info=Media.Inspect(input,ct);
                var mix=new float[Samples*2];
                var originalLane=layers.Lane(layers.Detached?LayerLane.Sound:LayerLane.Picture);
                double master=layers.MasterMuted?0:layers.MasterGain;
                double originalGain=layers.Detached?(layers.SoundMuted?0:layers.SoundGain):(layers.PictureMuted?0:layers.PictureGain);
                double musicGain=layers.MusicMuted?0:layers.MusicGain;
                if(master>0)
                {
                    if(plan==null && originalGain>0 && info.Aud!=null)
                        Mix(mix,Decode(new[]{"-i",input},"aresample=48000,asetpts=PTS-STARTPTS",ct),originalLane,originalGain);
                    else if(plan!=null && originalGain>0 && layers.OriginalInBeat && originalLane.Any(c=>!c.Muted && c.Gain>0))
                        Mix(mix,Voice(original,basis,plan,ct),originalLane,originalGain);
                    var musicLane=layers.Lane(LayerLane.Music);
                    if(musicGain>0 && layers.MusicFile!=null)
                        Mix(mix,Decode(new[]{"-ss",Media.F(layers.MusicStart),"-i",layers.MusicFile},"aresample=48000,asetpts=PTS-STARTPTS",ct),musicLane,musicGain);
                    else if(musicGain>0 && plan!=null && info.Aud!=null)
                        Mix(mix,Decode(new[]{"-i",input},"aresample=48000,asetpts=PTS-STARTPTS",ct),musicLane,musicGain);
                }
                var cuts=layers.Lane(LayerLane.Picture);
                var pieces=Pieces(cuts,info.Fps,info.Frames);
                foreach(var layer in layers.Additional)
                {
                    bool mixAudio=master>0 && !layer.Muted && layer.Gain>0;
                    double length=Math.Min(layer.Length,10-layer.At);
                    if(length<=0 || layer.At<0 || layer.From<0 || (!layer.Video && !mixAudio)) continue;
                    var extra=Media.Inspect(layer.File,ct);
                    if(layer.Video && extra.Vid==null) throw new InvalidDataException("A camada adicional não contém vídeo.");
                    double origin=layer.Video?extra.VStart:extra.AStart;
                    length=Math.Min(length,(layer.Video?extra.Duration:extra.Audio)-layer.From);
                    if(length<=0) continue;
                    if(layer.Video) pieces=AddPicture(pieces,layer.File,layer.At,origin+layer.From,length,info);
                    if(mixAudio && extra.Aud!=null)
                    {
                        double start=origin+layer.From;
                        if(start+length>extra.AStart && start<extra.AStart+extra.Audio)
                            MixClip(mix,DecodeAdditional(layer.File,start,length,ct),layer.At,0,length,layer.Gain);
                    }
                }
                string wav=Path.Combine(dir,"mix.wav");
                WriteMix(wav,mix,master);
                var args=new List<string>();
                string codec=basis.Codec;
                bool same=SamePicture(cuts) && pieces.All(piece=>piece.Overlay==null);
                if(same) args.AddRange(new[]{"-i",input});
                else
                {
                    status("Montando os cortes das camadas");
                    string list;
                    try { list=EncodePieces(dir,input,info,pieces,codec,ct); }
                    catch(InvalidDataException) { if(codec=="libx264")throw; codec="libx264";list=EncodePieces(dir,input,info,pieces,codec,ct); }
                    args.AddRange(new[]{"-f","concat","-safe","1","-i",list});
                }
                string stage=Path.Combine(dir,"final.mp4");
                args.AddRange(new[]{"-i",wav,"-map","0:V:0","-map","1:a:0","-c:v","copy","-c:a","aac","-b:a","256k","-video_track_timescale","90000","-movflags","+faststart",stage});
                Media.FF(args,ct);
                status("Conferindo os cortes e o volume");
                var actual=Media.Inspect(stage,ct);
                if(actual.W!=info.W || actual.H!=info.H || Math.Abs(actual.Sar-info.Sar)>.001 || actual.Frames!=info.Frames ||
                    Math.Abs(actual.Fps-info.Fps)>.00001 ||
                    Math.Abs(actual.Duration-10)>.001 || Math.Abs(actual.Audio-10)>.001 || Math.Abs(actual.Container-10)>.001 ||
                    Math.Abs(actual.VStart)>.001 || Math.Abs(actual.AStart)>.001 || actual.Vid!="h264" || actual.Aud!="aac" || actual.Streams!=2)
                    throw new InvalidDataException("A duração ou o formato das camadas mudou na exportação.");
                ManualMontage.CheckAudio(ManualMontage.ReadAudio(wav,ct),stage,ct);
                if(!same) CheckPictures(input,stage,pieces,basis,ct);
                basis.Codec=codec;
                ct.ThrowIfCancellationRequested();
                File.Move(stage,output);
                return basis;
            }
            finally { foreach(string path in Directory.GetFiles(dir)) File.Delete(path); Directory.Delete(dir); }
        }

        static byte[][] ReadOverlayFrames(Piece piece,CancellationToken ct)
        {
            var frames=new byte[piece.Count][];
            Media.FF(new[]{"-i",piece.Encoded,"-map","0:V:0","-an","-frames:v",piece.Count.ToString(),"-vf","scale=48:64:flags=area,format=rgb24",
                "-pix_fmt","rgb24","-f","rawvideo","pipe:1"},ct,s=>{
                for(int j=0;j<frames.Length;j++)
                {
                    var frame=new byte[Vision.W*Vision.H*3];
                    if(Media.ReadBlock(s,frame,0,frame.Length)!=frame.Length)
                        throw new InvalidDataException("Não foi possível ler todos os quadros do vídeo adicional.");
                    frames[j]=frame;
                }
            });
            return frames;
        }

        static void CheckPictures(string input,string output,List<Piece> pieces,Check report,CancellationToken ct)
        {
            var original=Vision.Analyze(input,ct); var result=Vision.Analyze(output,ct);
            var black=new byte[Vision.W*Vision.H*3];
            double sum=0,max=0; int i=0;
            report.Black=report.OriginalBlack=report.AddedBlack=report.FreezeFrames=report.AddedFreezeFrames=0;
            int frozen=0; double motion=0; byte[] previous=null;
            if(pieces.Sum(p=>p.Count)!=result.Frames.Count)
                throw new InvalidDataException("A quantidade de quadros da sequência divergiu dos cortes indicados.");
            foreach(var p in pieces)
            {
                var overlay=p.Overlay==null?null:ReadOverlayFrames(p,ct);
                for(int j=0;j<p.Count;j++,i++)
                {
                    var reference=overlay!=null?overlay[j]:p.Source<0?black:original.Frames[p.Source+j];
                    double diff=Vision.Distance(reference,result.Frames[i]);
                    sum+=diff; max=Math.Max(max,diff);
                    bool expectedBlack=Render.Black(reference);
                    if(expectedBlack)report.OriginalBlack++;
                    if(Render.Black(result.Frames[i])) { report.Black++; if(!expectedBlack)report.AddedBlack++; }
                    if(i>0 && Vision.Distance(result.Frames[i-1],result.Frames[i])<.00085) {
                        frozen++; motion+=Vision.Distance(previous,reference);
                    } else { Render.CountFreeze(report,frozen,motion,result.Rate); frozen=0;motion=0; }
                    previous=reference;
                }
            }
            Render.CountFreeze(report,frozen,motion,result.Rate);
            if(report.AddedBlack>0 || report.AddedFreezeFrames>0) throw new InvalidDataException("A exportação das camadas introduziu quadros pretos ou travados fora dos cortes marcados.");
            if(i!=result.Frames.Count || sum/i>.027 || max>.14) throw new InvalidDataException("Um quadro da sequência divergiu do corte indicado.");
            report.MeanError=sum/i; report.MaxError=max;
            report.MeasuredCuts=0; report.MeanBeatMs=report.MaxBeatMs=0;
            report.Events.Clear(); report.Events.Add("Cortes manuais na linha do tempo · "+pieces.Count+" intervalos verificados.");
            if(pieces.Any(p=>p.Overlay!=null)) report.Events.Add("Os intervalos de vídeo adicional foram conferidos na saída.");
        }
    }
}
