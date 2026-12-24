using System;
using System.Collections.Generic;
using System.Linq;

// Which frames of a video to check, and in what order. Coarse frames are spread over the whole video, then
// the search closes in on the most suspicious ones. No video code here: `score` checks one frame.
static class FrameSearch
{
    internal const int Quick=1,Balanced=2,Thorough=3;
    // Raise when the models, thresholds or the search change, so stored results are not reused.
    internal const int Rules=1;
    internal const double Settled=.90,Suspicious=.20,Hint=.05;
    internal const int Extra=12;
    const int Step=5; // seconds between frames at full coverage

    // The desktop shows the same numbers: `frames_checked` in desktop/model.rs.
    internal static int Frames(double duration,int level)
    {
        int full=Cover(duration,Step);
        if (level==Thorough) return full;
        return Math.Min(full,Math.Max(1,(int)Math.Ceiling((level==Quick ? 12 : 25)*Math.Pow(duration/600,.35))));
    }
    // One frame for every `seconds` of video.
    internal static int Cover(double duration,int seconds) { return Math.Max(1,(int)Math.Ceiling(duration/seconds)); }

    // Halves the gaps again and again (0, n/2, n/4, 3n/4…), so a few frames already span the video.
    internal static IEnumerable<int> Order(int count)
    {
        int bits=0;
        while ((1L<<bits)<count) bits++;
        for (long i=0;i<(1L<<bits);i++) {
            long reversed=0;
            for (int b=0;b<bits;b++) if ((i>>b&1)!=0) reversed|=1L<<(bits-1-b);
            if (reversed<count) yield return (int)reversed;
        }
    }

    // score(time, how far off the frame may be, coarse) returns the explicit score of that frame. The other
    // checks are only needed on coarse frames. Ends early once the video counts as explicit anyway.
    internal static void Run(double duration,int frames,Func<double,double,bool,double> score,Action<double> progress=null)
    {
        double gap=duration/frames;
        int extra=Extra,done=0;
        var hints=new List<KeyValuePair<double,double>>();
        foreach (int i in Order(frames)) {
            double time=(i+.5)*gap,found=score(time,gap/4,true);
            if (progress!=null) progress((double)++done/frames);
            if (found>=Settled) return;
            if (found>=Suspicious) { Climb(duration,time,found,gap,ref extra,score); return; }
            if (found>=Hint) hints.Add(new KeyValuePair<double,double>(time,found));
        }
        foreach (var hint in hints.OrderByDescending(x=>x.Value).Take(3))
            if (Climb(duration,hint.Key,hint.Value,gap,ref extra,score)>=Suspicious) return;
    }

    // Checks both sides of a peak, moves to the higher one and halves the distance, down to a second.
    static double Climb(double duration,double time,double best,double gap,ref int extra,Func<double,double,bool,double> score)
    {
        for (double step=gap/2;step>=1;step/=2) {
            double centre=time;
            foreach (double at in new[]{centre-step,centre+step}) {
                if (at<0 || at>=duration) continue;
                if (extra--<=0) return best;
                double found=score(at,step/4,false);
                if (found>best) { best=found; time=at; }
                if (best>=Settled) return best;
            }
        }
        return best;
    }
}
