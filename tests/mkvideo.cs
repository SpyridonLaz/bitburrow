// Test helper: renders a picture into a three second mp4.  Usage: mkvideo.exe <picture> <out.mp4>
using System;
using System.Threading;
using Windows.Foundation;
using Windows.Media.Editing;
using Windows.Storage;

static class MkVideo
{
    static T Wait<T>(IAsyncOperation<T> o) { while (o.Status == AsyncStatus.Started) Thread.Sleep(5); return o.GetResults(); }

    static int Main(string[] args)
    {
        var composition = new MediaComposition();
        var picture = Wait(StorageFile.GetFileFromPathAsync(args[0]));
        composition.Clips.Add(Wait(MediaClip.CreateFromImageFileAsync(picture, TimeSpan.FromSeconds(3))));
        System.IO.File.WriteAllBytes(args[1], new byte[0]);
        var render = composition.RenderToFileAsync(Wait(StorageFile.GetFileFromPathAsync(args[1])));
        while (render.Status == AsyncStatus.Started) Thread.Sleep(5);
        return render.GetResults() == Windows.Media.Transcoding.TranscodeFailureReason.None ? 0 : 1;
    }
}
