using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using Windows.AI.MachineLearning;
using Windows.Graphics.Imaging;

sealed class Models : IDisposable
{
    internal static readonly string Folder=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"Models");
    internal static readonly string Adult=Path.Combine(Folder,"explicit.onnx");
    internal static readonly string Bike=Path.Combine(Folder,"motorcycles.onnx");
    const string AdultHash="e9350e576608afe4b57a089ffeb0ebafa1389cdcea4882dd61df28c45f1c24d2";
    const string BikeHash="c5c2d13e59ae883e6af3b45daea64af4833a4951c92d116ec270d9ddbe998063";
    LearningModelSession adult, bike;

    static bool Valid(string path,string expected)
    {
        if (!File.Exists(path)) return false;
        using (var stream=File.OpenRead(path)) return Backup.Digest(stream,CancellationToken.None)==expected;
    }
    public static bool Installed { get { return Valid(Adult,AdultHash) && Valid(Bike,BikeHash); } }

    static void Get(string file,string expected,string url)
    {
        if (Valid(file,expected)) return;
        if (File.Exists(file)) throw new IOException("Unexpected model checksum. Move this file away and retry: "+file);
        Directory.CreateDirectory(Folder);
        string temp=file+"."+Guid.NewGuid().ToString("N")+".download";
        try {
            using (var client=new WebClient()) client.DownloadFile(url,temp);
            if (!Valid(temp,expected)) throw new IOException("Unexpected model checksum. Download rejected.");
            File.Move(temp,file);
        } finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    public static void Install()
    {
        ServicePointManager.SecurityProtocol=SecurityProtocolType.Tls12;
        Get(Adult,AdultHash,"https://huggingface.co/KanariKanaru/nsfw-image-detection-384-onnx/resolve/main/model.onnx");
        Get(Bike,BikeHash,"https://huggingface.co/opencv/object_detection_yolox/resolve/main/object_detection_yolox_2022nov.onnx");
        using (var models=new Models()) {
            models.ExplicitScore(new byte[384*384*4]);
            models.MotorcycleScore(new byte[640*640*4],640,640);
        }
    }

#if TEST
    internal Models(string contentFixture, string objectFixture)
    {
        adult=Portable(contentFixture);
        bike=Open(objectFixture);
    }

#endif
    public Models()
    {
        if (!Installed) throw new IOException("Install the two models before scanning media.");
        try {
            adult=Portable(Adult);
            bike=Open(Bike);
        } catch { Dispose(); throw; }
    }

    // Only the pinned Marqo export (opset 17) uses this path. Its IR 10
    // envelope exceeds the inbox runtime on some Windows 11 installations.
    // Keep the verified file intact and adapt a private stream for WinML.
    internal static LearningModelSession Portable(string path)
    {
        byte[] bytes=File.ReadAllBytes(path);
        if (bytes.Length<2 || bytes[0]!=8 || bytes[1]!=10) return Open(path);
        bytes[1]=9;
        using (var stream=new Windows.Storage.Streams.InMemoryRandomAccessStream())
        using (var writer=new Windows.Storage.Streams.DataWriter(stream)) {
            writer.WriteBytes(bytes);
            var store=writer.StoreAsync();
            while (store.Status==Windows.Foundation.AsyncStatus.Started) Thread.Sleep(2);
            if (store.GetResults()!=bytes.Length) throw new IOException("Incomplete model stream.");
            writer.DetachStream();
            stream.Seek(0);
            var reference=Windows.Storage.Streams.RandomAccessStreamReference.CreateFromStream(stream);
            var model=LearningModel.LoadFromStream(reference);
            return new LearningModelSession(model,new LearningModelDevice(LearningModelDeviceKind.Cpu));
        }
    }

    internal static LearningModelSession Open(string path)
    {
        var model=LearningModel.LoadFromFilePath(path);
        return new LearningModelSession(model,new LearningModelDevice(LearningModelDeviceKind.Cpu));
    }

    internal static float[] Run(LearningModelSession session, float[] pixels, long[] shape)
    {
        var binding=new LearningModelBinding(session);
        using (var tensor=TensorFloat.CreateFromArray(shape,pixels)) {
            binding.Bind(session.Model.InputFeatures[0].Name,tensor);
            var results=session.Evaluate(binding,"");
            if (!results.Succeeded) throw new IOException("Inference failed. Code "+results.ErrorStatus);
            using (var output=(TensorFloat)results.Outputs[session.Model.OutputFeatures[0].Name])
                return output.GetAsVectorView().ToArray();
        }
    }

    public double ExplicitScore(byte[] bgra)
    {
        const int area=384*384;
        float[] pixels=new float[area*3];
        for (int i=0;i<area;i++) {
            pixels[i]=bgra[i*4+2]/127.5f-1;
            pixels[area+i]=bgra[i*4+1]/127.5f-1;
            pixels[2*area+i]=bgra[i*4]/127.5f-1;
        }
        var values=Run(adult,pixels,new long[]{1,3,384,384});
        if (values.Length!=2) throw new IOException("Unexpected content model output.");
        double score=1/(1+Math.Exp(values[1]-values[0]));
        if (Double.IsNaN(score)) throw new IOException("Invalid content score.");
        return score;
    }

    public double MotorcycleScore(byte[] bgra,int width,int height)
    {
        // YOLOX uses a top-left image with padding on the right and bottom.
        const int area=640*640;
        float[] pixels=new float[3*area];
        for (int i=0;i<pixels.Length;i++) pixels[i]=114;
        for (int y=0;y<height;y++)
            for (int x=0;x<width;x++) {
                int offset=(y*width+x)*4;
                int index=y*640+x;
                pixels[index]=bgra[offset+2];
                pixels[area+index]=bgra[offset+1];
                pixels[2*area+index]=bgra[offset];
            }
        var values=Run(bike,pixels,new long[]{1,3,640,640});
        if (values.Length!=8400*85) throw new IOException("Unexpected object model output.");
        double best=0;
        for (int i=0;i<values.Length;i+=85)
            best=Math.Max(best,values[i+4]*values[i+5+3]);
        if (Double.IsNaN(best)) throw new IOException("Invalid motorcycle score.");
        return best;
    }

    public void Dispose()
    {
        if (adult!=null) adult.Dispose();
        if (bike!=null) bike.Dispose();
    }
}


