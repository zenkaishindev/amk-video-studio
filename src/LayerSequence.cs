using System;
using System.Collections.Generic;
using System.Linq;

namespace Amk
{
    internal enum LayerLane { Picture, Sound, Music }

    internal sealed class LayerClip
    {
        internal double At, From, Length = 10, Gain = 1;
        internal bool Muted;
        internal double End { get { return At + Length; } }
        internal LayerClip Copy() { return (LayerClip)MemberwiseClone(); }
        internal bool Contains(double t) { return t >= At - 1e-8 && t < End - 1e-8; }
    }

    internal sealed class AdditionalLayer
    {
        internal string Id, File;
        internal bool Video, Muted;
        internal double At, From, Length, Gain = 1;
        internal AdditionalLayer Copy() { return (AdditionalLayer)MemberwiseClone(); }
    }

    // All positions are on the prepared ten-second sequence, including in Beat Sync.
    internal sealed class LayerSequence
    {
        readonly List<LayerClip>[] lanes = { new List<LayerClip> { new LayerClip() }, new List<LayerClip>(), new List<LayerClip> { new LayerClip() } };
        internal readonly List<AdditionalLayer> Additional = new List<AdditionalLayer>();
        internal bool Detached, OriginalInBeat;
        internal bool MasterMuted, PictureMuted, SoundMuted, MusicMuted;
        internal double MasterGain = 1, PictureGain = 1, SoundGain = 1, MusicGain = 1;
        internal string MusicFile;
        internal double MusicStart;
        internal List<LayerClip> Lane(LayerLane lane) { return lanes[(int)lane]; }
        internal bool Changed { get { return Detached || OriginalInBeat || MusicFile != null || Additional.Count > 0 ||
            MasterMuted || PictureMuted || SoundMuted || MusicMuted || MasterGain != 1 || PictureGain != 1 || SoundGain != 1 || MusicGain != 1 ||
            lanes.Any(list=>list.Any(c=>c.Muted || c.Gain != 1 || c.At != c.From || c.Length != 10)) || lanes[0].Count != 1 || lanes[2].Count != 1; } }
        internal LayerSequence Copy() { var result = new LayerSequence(); result.Restore(this); return result; }
        internal void Restore(LayerSequence other)
        {
            Detached = other.Detached; OriginalInBeat = other.OriginalInBeat; MusicFile=other.MusicFile; MusicStart=other.MusicStart;
            MasterMuted=other.MasterMuted; PictureMuted=other.PictureMuted; SoundMuted=other.SoundMuted; MusicMuted=other.MusicMuted;
            MasterGain=other.MasterGain; PictureGain=other.PictureGain; SoundGain=other.SoundGain; MusicGain=other.MusicGain;
            Additional.Clear(); Additional.AddRange(other.Additional.Select(layer=>layer.Copy()));
            for (int i=0; i<lanes.Length; i++) { lanes[i].Clear(); lanes[i].AddRange(other.lanes[i].Select(c=>c.Copy())); }
        }
        internal double PictureTime(double t)
        {
            var c = lanes[0].FirstOrDefault(x=>x.Contains(Math.Min(9.999999,t)));
            return c == null ? t : Math.Max(0,Math.Min(10,c.From + t - c.At));
        }
        internal static double Snap(double t,double fps) { return Math.Max(0,Math.Min(10,Math.Round(t*fps)/fps)); }
        internal bool CanCut(LayerLane lane,int index,double time,double fps)
        {
            var clips = Lane(lane);
            if (index < 0 || index >= clips.Count) return false;
            var clip = clips[index];
            double frame = Snap(time,fps);
            return frame >= clip.At + .99/fps && frame <= clip.End - .99/fps;
        }
        internal bool Split(LayerLane lane,int i,double t,double fps)
        {
            if (!CanCut(lane,i,t,fps)) return false;
            var list = Lane(lane);
            var c=list[i]; t=Snap(t,fps);
            var right=c.Copy(); right.At=t; right.From+=t-c.At; right.Length=c.End-t; c.Length=t-c.At;
            list.Insert(i+1,right); return true;
        }
        internal bool Trim(LayerLane lane,int i,double t,bool start,double fps)
        {
            if (!CanCut(lane,i,t,fps)) return false;
            var list=Lane(lane);
            var c=list[i]; t=Snap(t,fps);
            if(start) { c.From+=t-c.At; c.Length=c.End-t; c.At=t; } else c.Length=t-c.At;
            return true;
        }
        internal bool Resize(LayerLane lane, int index, double at, bool start, double fps)
        {
            var clips = Lane(lane);
            if (index < 0 || index >= clips.Count) return false;
            var clip = clips[index];
            double first = index == 0 ? 0 : clips[index - 1].End;
            double last = index == clips.Count - 1 ? 10 : clips[index + 1].At;
            double cut = Snap(at, fps);
            if (start)
            {
                cut = Math.Max(Math.Max(first, clip.At - clip.From), Math.Min(clip.End - 1 / fps, cut));
                if (Math.Abs(cut - clip.At) < 1e-7) return false;
                clip.From += cut - clip.At;
                clip.Length = clip.End - cut;
                clip.At = cut;
            }
            else
            {
                cut = Math.Min(Math.Min(last, clip.At + 10 - clip.From), Math.Max(clip.At + 1 / fps, cut));
                if (Math.Abs(cut - clip.End) < 1e-7) return false;
                clip.Length = cut - clip.At;
            }
            return true;
        }

        internal bool Move(LayerLane lane,int i,double to,double fps)
        {
            var list=Lane(lane);
            if (i<0 || i>=list.Count) return false;
            var c=list[i]; to=Snap(to,fps);
            if (c.Contains(to)) return false;
            var target=list.FirstOrDefault(x=>x!=c && x.Contains(Math.Min(to,9.999999)));
            if(target!=null)
            {
                var j=list.IndexOf(target); double at=list[Math.Min(i,j)].At;
                list.RemoveAt(i); list.Insert(j,c);
                for(int k=Math.Min(i,j); k<=Math.Max(i,j);k++) { list[k].At=at; at+=list[k].Length; }
                return true;
            }
            double left=list.Where(x=>x!=c && x.End<=to+.000001).Select(x=>x.End).DefaultIfEmpty(0).Max();
            double right=list.Where(x=>x!=c && x.At>=to-.000001).Select(x=>x.At).DefaultIfEmpty(10).Min();
            if(right-left<c.Length-.000001) return false;
            double atNew=Math.Max(left,Math.Min(right-c.Length,to));
            if(Math.Abs(c.At-atNew)<.000001)return false;
            c.At=atNew; list.Sort((a,b)=>a.At.CompareTo(b.At)); return true;
        }
        internal bool Detach()
        {
            if(Detached || lanes[0].Count==0) return false;
            SoundGain=PictureGain; SoundMuted=PictureMuted;
            lanes[1].Clear(); lanes[1].AddRange(lanes[0].Select(c=>c.Copy())); Detached=true; return true;
        }
        internal bool Slide(LayerLane lane,int i,double start,double fps)
        {
            var list=Lane(lane);
            if(i<0 || i>=list.Count)return false;
            var c=list[i];
            double left=i==0?0:list[i-1].End, right=i+1==list.Count?10:list[i+1].At;
            double at=Math.Max(left,Math.Min(right-c.Length,Snap(start,fps)));
            if(Math.Abs(c.At-at)<.000001)return false;
            c.At=at;return true;
        }
    }
}
