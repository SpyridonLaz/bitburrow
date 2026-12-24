using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

// Reads single frames through one Media Foundation reader that stays open. MediaComposition builds a new
// pipeline for every frame, which costs more than all the models together.
sealed class VideoFrames : IDisposable
{
    internal sealed class Picture {
        internal byte[] Bmp;
        internal double Time;
    }

    // Unused slots only keep the methods at their place in the interface.
    [ComImport,Guid("2cd2d921-c447-44a7-a13c-4adabfc247e3"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAttributes {
        void GetItem(); void GetItemType(); void CompareItem(); void Compare();
        [PreserveSig] int GetUINT32([In] ref Guid key,out int value);
        [PreserveSig] int GetUINT64([In] ref Guid key,out long value);
        void GetDouble(); void GetGUID(); void GetStringLength(); void GetString(); void GetAllocatedString();
        void GetBlobSize(); void GetBlob(); void GetAllocatedBlob(); void GetUnknown(); void SetItem(); void DeleteItem(); void DeleteAllItems();
        void SetUINT32([In] ref Guid key,int value);
        void SetUINT64([In] ref Guid key,long value);
        void SetDouble();
        void SetGUID([In] ref Guid key,[In] ref Guid value);
    }
    [ComImport,Guid("045FA593-8799-42b8-BC8D-8968C6453507"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IBuffer {
        void Lock(out IntPtr data,out int capacity,out int length);
        void Unlock();
    }
    [ComImport,Guid("c40a00f2-b93a-4d80-ae8c-5a1c634f58e4"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ISample {
        void A1(); void A2(); void A3(); void A4(); void A5(); void A6(); void A7(); void A8(); void A9(); void A10();
        void A11(); void A12(); void A13(); void A14(); void A15(); void A16(); void A17(); void A18(); void A19(); void A20();
        void A21(); void A22(); void A23(); void A24(); void A25(); void A26(); void A27(); void A28(); void A29(); void A30();
        void GetSampleFlags(); void SetSampleFlags(); void GetSampleTime(); void SetSampleTime(); void GetSampleDuration(); void SetSampleDuration();
        void GetBufferCount(); void GetBufferByIndex();
        void ConvertToContiguousBuffer(out IBuffer buffer);
    }
    [ComImport,Guid("70ae66f2-c809-4e4f-8915-bdcb406b7993"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IReader {
        void GetStreamSelection();
        void SetStreamSelection(uint stream,int on);
        void GetNativeMediaType();
        void GetCurrentMediaType(uint stream,out IntPtr type);
        void SetCurrentMediaType(uint stream,IntPtr reserved,IntPtr type);
        void SetCurrentPosition([In] ref Guid format,[In] ref Variant position);
        void ReadSample(uint stream,int control,out int actual,out int flags,out long time,out ISample sample);
        void Flush(uint stream);
        void GetServiceForStream();
        void GetPresentationAttribute(uint stream,[In] ref Guid key,out Variant value);
    }
    [StructLayout(LayoutKind.Explicit,Size=24)]
    struct Variant {
        [FieldOffset(0)] internal short Type;
        [FieldOffset(8)] internal long Value;
    }
    [DllImport("mfplat.dll",PreserveSig=false)] static extern void MFStartup(int version,int flags);
    [DllImport("mfplat.dll",PreserveSig=false)] static extern void MFCreateAttributes(out IAttributes attributes,int size);
    [DllImport("mfplat.dll",PreserveSig=false)] static extern void MFCreateMediaType(out IntPtr type);
    [DllImport("mfreadwrite.dll",PreserveSig=false,CharSet=CharSet.Unicode)]
    static extern void MFCreateSourceReaderFromURL(string path,IAttributes attributes,out IReader reader);

    const uint AllStreams=0xFFFFFFFE,FirstVideo=0xFFFFFFFC,Source=0xFFFFFFFF;
    const int EndOfStream=2,Error=1,TypeChanged=0x20;
    static readonly Guid Rgb32=new Guid("00000016-0000-0010-8000-00AA00389B71"),VideoType=new Guid("73646976-0000-0010-8000-00AA00389B71"),
        Processing=new Guid("0f81da2c-b537-4672-a8b2-a681b17307a3"),MajorType=new Guid("48eba18e-f8c9-4687-bf11-0a74c9f96a8f"),
        SubType=new Guid("f7e34c9a-42e8-4714-b74b-cb29d72c35e5"),FrameSize=new Guid("1652c33d-d6b2-4012-b834-72030849a37d"),
        Stride=new Guid("644b4e48-1e02-4516-b0eb-c01ca9d49ac6"),
        Length=new Guid("6c990d33-bb8e-477a-8598-0d5d96fcd88a");
    static readonly object starting=new object();
    static bool started;

    IReader reader;
    Task running;
    int width,height;
    bool flipped;
    internal double Duration { get; private set; }

    // Always on worker threads: the engine's main thread is an STA, where these objects would need a proxy.
    // A read that hangs is left behind when the user cancels, and lets go of the file whenever it ends.
    T Work<T>(Func<T> work,CancellationToken token)
    {
        var task=Task.Run(work);
        running=task;
        while (!((IAsyncResult)task).AsyncWaitHandle.WaitOne(15)) token.ThrowIfCancellationRequested();
        return task.GetAwaiter().GetResult();
    }

    internal static VideoFrames Open(string path,CancellationToken token)
    {
        var frames=new VideoFrames();
        try { frames.Work(()=>{ frames.Start(path); return 0; },token); return frames; }
        catch { frames.Dispose(); throw; }
    }

    void Start(string path)
    {
        lock (starting) if (!started) { MFStartup(0x20070,0); started=true; }
        IAttributes options;
        MFCreateAttributes(out options,1);
        Guid key=Processing;
        options.SetUINT32(ref key,1); // converts any format and turns phone videos upright
        try { MFCreateSourceReaderFromURL(path,options,out reader); }
        finally { Marshal.ReleaseComObject(options); }
        reader.SetStreamSelection(AllStreams,0);
        reader.SetStreamSelection(FirstVideo,1);
        IntPtr type;
        MFCreateMediaType(out type);
        try {
            var wanted=(IAttributes)Marshal.GetObjectForIUnknown(type);
            Guid major=MajorType,video=VideoType,sub=SubType,rgb=Rgb32;
            wanted.SetGUID(ref major,ref video);
            wanted.SetGUID(ref sub,ref rgb);
            reader.SetCurrentMediaType(FirstVideo,IntPtr.Zero,type);
        } finally { Marshal.Release(type); }
        Layout();
        Variant length;
        Guid duration=Length;
        reader.GetPresentationAttribute(Source,ref duration,out length);
        Duration=length.Value/1e7;
        if (Duration<=0) throw new IOException("No video duration.");
    }

    void Layout()
    {
        IntPtr type;
        reader.GetCurrentMediaType(FirstVideo,out type);
        Use(type,current=>{
            Guid size=FrameSize,stride=Stride;
            long both;
            int row;
            if (current.GetUINT64(ref size,out both)<0) throw new IOException("Unknown frame size.");
            width=(int)(both>>32);
            height=(int)(both&0xFFFFFFFF);
            flipped=current.GetUINT32(ref stride,out row)>=0 && row<0;
        });
        if (width<=0 || height<=0) throw new IOException("Unknown frame size.");
    }

    static void Use(IntPtr type,Action<IAttributes> action)
    {
        try { action((IAttributes)Marshal.GetObjectForIUnknown(type)); }
        finally { Marshal.Release(type); }
    }

    // The frame at `seconds`, or up to `slack` seconds before it when that saves decoding.
    internal Picture At(double seconds,double slack,CancellationToken token)
    {
        return Work(()=>Read(seconds,slack,token),token);
    }

    Picture Read(double seconds,double slack,CancellationToken token)
    {
        var position=new Variant{Type=20,Value=(long)(seconds*1e7)};
        Guid format=Guid.Empty;
        reader.SetCurrentPosition(ref format,ref position); // lands on the key frame before it
        ISample kept=null;
        double at=0;
        try {
            for (;;) {
                token.ThrowIfCancellationRequested();
                int stream,flags;
                long time;
                ISample sample;
                reader.ReadSample(FirstVideo,0,out stream,out flags,out time,out sample);
                if ((flags&TypeChanged)!=0) Layout();
                if (sample!=null) {
                    if (kept!=null) Marshal.ReleaseComObject(kept);
                    kept=sample;
                    at=time/1e7;
                    if (at>=seconds-Math.Max(slack,.04)) break;
                }
                if ((flags&Error)!=0) throw new IOException("Damaged video.");
                if ((flags&EndOfStream)!=0) break;
            }
            // The last frame may lie a little before the end. Much earlier, the rest of the video is missing.
            if (kept==null || at<seconds-Math.Max(slack,1)) throw new IOException("No frame at this time.");
            return new Picture{Bmp=Bitmap(kept),Time=at};
        } finally { if (kept!=null) Marshal.ReleaseComObject(kept); }
    }

    // As an uncompressed BMP, so frames go through the same scaling as photos do.
    byte[] Bitmap(ISample sample)
    {
        IBuffer buffer;
        sample.ConvertToContiguousBuffer(out buffer);
        try {
            IntPtr data;
            int capacity,length;
            buffer.Lock(out data,out capacity,out length);
            try {
                int size=width*height*4;
                if (length<size) throw new IOException("Unexpected frame size.");
                var file=new byte[54+size];
                Header(file,width,flipped ? height : -height);
                Marshal.Copy(data,file,54,size);
                return file;
            } finally { buffer.Unlock(); }
        } finally { Marshal.ReleaseComObject(buffer); }
    }

    // A negative height means the first row is the top one.
    static void Header(byte[] file,int width,int height)
    {
        file[0]=(byte)'B'; file[1]=(byte)'M';
        Put(file,2,file.Length); Put(file,10,54); Put(file,14,40); Put(file,18,width); Put(file,22,height);
        file[26]=1; file[28]=32;
        Put(file,34,file.Length-54);
    }
    static void Put(byte[] file,int at,int value) { BitConverter.GetBytes(value).CopyTo(file,at); }

    public void Dispose()
    {
        var close=reader==null && running==null ? null : (Action)(()=>{ if (reader!=null) { Marshal.ReleaseComObject(reader); reader=null; } });
        if (close==null) return;
        if (running!=null && !running.IsCompleted) running.ContinueWith(x=>{ var seen=x.Exception; close(); });
        else Task.Run(close).Wait();
    }
}
