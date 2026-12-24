using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml;
using Windows.Data.Pdf;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Media.Editing;
using Windows.Media.FaceAnalysis;
using Windows.Media.Ocr;
using Windows.Storage;
using Windows.Storage.Streams;

sealed class Scanner : IDisposable
{
    const string Photos=" jpg jpeg jfif jpe png gif bmp webp heif heic avif tiff tif ico jxr wdp dng cr2 cr3 arw raf rw2 nef orf raw psd svg jxl apng ";
    const string Videos=" mp4 mov mkv webm avi m4v 3gp 3g2 mts m2ts mpg mpeg vob wmv asf flv ts mxf ogv divx m2v h264 hevc ";
    const string Documents=" pdf docx doc xls xlsx odt rtf pages tsv csv txt md docm ppt pptx ods ";
    internal CancellationToken token;
    internal ScanControl Controls;
    readonly int seconds;
    // A FrameSearch level. 0 (the legacy app): one frame for every `seconds` of video.
    internal int Level;
    // Scores of a video whose bytes were checked before, and where to keep new ones.
    internal Func<Item,Observation> Known;
    internal Action<Item,Observation> Checked;
    Models models;
    FaceDetector faces;
    readonly List<OcrEngine> readers=new List<OcrEngine>();
    string mediaError;

#if TEST
    internal Scanner(Models testModels) : this(CancellationToken.None,5) { models=testModels; }

#endif
    public Scanner(CancellationToken cancel,int interval)
    {
        token=cancel;
        seconds=interval;
    }

    // Only the background worker waits on Windows Runtime operations.
    T Finish<T>(IAsyncOperation<T> operation)
    {
        while (operation.Status==AsyncStatus.Started) {
            if (token.IsCancellationRequested) { operation.Cancel(); token.ThrowIfCancellationRequested(); }
            Thread.Sleep(3);
        }
        return operation.GetResults();
    }
    void Finish(IAsyncAction operation)
    {
        while (operation.Status==AsyncStatus.Started) {
            if (token.IsCancellationRequested) { operation.Cancel(); token.ThrowIfCancellationRequested(); }
            Thread.Sleep(3);
        }
        operation.GetResults();
    }

    static bool Sensitive(string text)
    {
        string normalized=text.ToLowerInvariant().Normalize(NormalizationForm.FormD);
        normalized=Regex.Replace(normalized,@"\p{Mn}","");
        return Regex.IsMatch(normalized,@"(?:\bid\b|idcard|identit[yé]|passport|contract|agreement|driver.?s?\s+licen[cs]e|national\s+id|date of birth|ταυτοτητ|διαβατηρ|συμβαση|συμβολαι|συμφωνητικ|ημερομηνια γεννηση|αριθμοσ δελτιου|ταυτ[.]|P<[A-Z]{3})",RegexOptions.IgnoreCase);
    }

    static string ReadText(string path)
    {
        if (Path.GetExtension(path).Equals(".docx",StringComparison.OrdinalIgnoreCase)) {
            using (var file=File.OpenRead(path))
            using (var archive=new ZipArchive(file,ZipArchiveMode.Read)) {
                var document=archive.GetEntry("word/document.xml");
                if (document==null) throw new IOException("Missing document text.");
                var settings=new XmlReaderSettings { DtdProcessing=DtdProcessing.Prohibit, XmlResolver=null, MaxCharactersInDocument=8000000 };
                var result=new StringBuilder();
                using (var xml=XmlReader.Create(document.Open(),settings)) {
                    while (xml.Read()) if (xml.NodeType==XmlNodeType.Text) result.Append(xml.Value).Append(' ');
                }
                return result.ToString();
            }
        }
        using (var reader=new StreamReader(path,new UTF8Encoding(false,true),true)) {
            var chars=new char[512000];
            return new string(chars,0,reader.ReadBlock(chars,0,chars.Length));
        }
    }

    internal static string Category(string path)
    {
        string ext=" "+Path.GetExtension(path).TrimStart('.').ToLowerInvariant()+" ";
        if (Photos.Contains(ext)) return "Images";
        if (Videos.Contains(ext)) return "Videos";
        if (Documents.Contains(ext)) return "Documents";
        if (" exe msi msix appx dmg apk deb rpm iso jar dll ps1 bat cmd py sh ".Contains(ext)) return "Software";
        return "Generic";
    }

    internal static bool Video(string path) { return Videos.Contains(" "+Path.GetExtension(path).TrimStart('.').ToLowerInvariant()+" "); }
    // One frame near the start, for the preview.
    internal MemoryStream Still(string path,int width)
    {
        var composition=new MediaComposition();
        var clip=Finish(MediaClip.CreateFromFileAsync(Finish(StorageFile.GetFileFromPathAsync(path))));
        composition.Clips.Add(clip);
        try {
            var at=TimeSpan.FromSeconds(Math.Min(1,clip.OriginalDuration.TotalSeconds/2));
            using (var frame=Finish(composition.GetThumbnailAsync(at,width,0,VideoFramePrecision.NearestFrame)))
            using (var reader=new Windows.Storage.Streams.DataReader(frame.GetInputStreamAt(0))) {
                var bytes=new byte[Finish(reader.LoadAsync((uint)frame.Size))];
                reader.ReadBytes(bytes);
                return new MemoryStream(bytes);
            }
        } finally { composition.Clips.Clear(); }
    }

    internal Action<double> VideoProgress;
    public void Inspect(Item item)
    {
        string ext=" "+Path.GetExtension(item.Source).TrimStart('.').ToLowerInvariant()+" ";
        bool photo=Photos.Contains(ext),video=Videos.Contains(ext),document=Documents.Contains(ext);
        string name=Path.GetFileNameWithoutExtension(item.Source).Replace('_',' ');
        bool sensitive=Sensitive(name);
        if (!photo && !video && !document && !sensitive) return;
        var observation=new Observation { Sensitive=sensitive };
        try {
            var known=video && Known!=null ? Known(item) : null;
            if (known!=null) {
                known.Sensitive=sensitive; // from the name, which may have changed
                observation=known;
            } else if (photo || video) {
                if (mediaError!=null) throw new IOException(mediaError);
                if (models==null) {
                    // The desktop shows a banner for "Detection is off". Never the raw message: it can quote a
                    // path with "explicit" in it, which would file the item as Explicit.
                    if (!File.Exists(Models.Adult) || !File.Exists(Models.Bike)) mediaError="Detection is off: model files missing";
                    else try { models=new Models(); }
                    catch (Exception ex) { mediaError="Detection is off: the models can't be loaded (0x"+ex.GetBaseException().HResult.ToString("X8")+")"; }
                    if (mediaError!=null) throw new IOException(mediaError);
                }
                var file=Finish(StorageFile.GetFileFromPathAsync(item.Source));
                if (photo) {
                    using (var stream=Finish(file.OpenAsync(FileAccessMode.Read))) {
                        var decoder=Finish(BitmapDecoder.CreateAsync(stream));
                        Frame(decoder,observation,true);
                        if (decoder.FrameCount>1) observation.MultiFrame=true;
                    }
                } else {
                    Watch(file,item.Source,observation);
                    if (Checked!=null) Checked(item,observation);
                }
            } else if (document && !sensitive) {
                if (ext==" pdf ") observation.Sensitive=PdfSensitive(item.Source);
                else if (" docx txt md tsv csv ".Contains(ext)) observation.Sensitive=Sensitive(ReadText(item.Source));
                else observation.Sensitive=true;
            }
        } catch (OperationCanceledException) { throw; }
          catch (Exception ex) { observation.Problem="Scan incomplete • "+ex.GetBaseException().Message; }
        observation.Apply(item);
    }

    void Watch(StorageFile file,string path,Observation observation)
    {
        MediaComposition composition=null;
        VideoFrames frames=null;
        try {
            double duration;
            try { frames=VideoFrames.Open(path,token); duration=frames.Duration; }
            catch (OperationCanceledException) { throw; }
            catch (Exception) { composition=Compose(file,out duration); }
            FrameSearch.Run(duration,Level==0 ? FrameSearch.Cover(duration,seconds) : FrameSearch.Frames(duration,Level),(time,slack,coarse)=>{
                if (Controls!=null) Controls.Wait(token);
                token.ThrowIfCancellationRequested();
                if (frames!=null) {
                    VideoFrames.Picture picture=null;
                    try { picture=frames.At(time,slack,token); }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception) {
                        // What one reader can't show, the other may: slower, but no gap in the check.
                        frames.Dispose();
                        frames=null;
                    }
                    if (picture!=null)
                        using (var stream=InMemory(picture.Bmp))
                            return Frame(Finish(BitmapDecoder.CreateAsync(stream)),observation,false,coarse);
                }
                double same;
                if (composition==null) composition=Compose(file,out same);
                using (var stream=Finish(composition.GetThumbnailAsync(TimeSpan.FromSeconds(time),0,0,VideoFramePrecision.NearestFrame)))
                    return Frame(Finish(BitmapDecoder.CreateAsync(stream)),observation,false,coarse);
            },done=>{ if (VideoProgress!=null) VideoProgress(Math.Min(.999,done)); });
        } finally {
            if (frames!=null) frames.Dispose();
            if (composition!=null) composition.Clips.Clear();
        }
    }

    internal static InMemoryRandomAccessStream InMemory(byte[] bytes)
    {
        var stream=new InMemoryRandomAccessStream();
        using (var writer=new DataWriter(stream)) {
            writer.WriteBytes(bytes);
            var store=writer.StoreAsync();
            while (store.Status==AsyncStatus.Started) Thread.Sleep(1);
            store.GetResults();
            writer.DetachStream();
        }
        stream.Seek(0);
        return stream;
    }

    MediaComposition Compose(StorageFile file,out double duration)
    {
        var composition=new MediaComposition();
        var clip=Finish(MediaClip.CreateFromFileAsync(file));
        composition.Clips.Add(clip);
        duration=clip.OriginalDuration.TotalSeconds;
        if (duration<=0) throw new IOException("No video duration.");
        return composition;
    }

    internal sealed class Observation
    {
        internal double Adult, Motorcycle;
        internal bool Group,Selfie,Sensitive,MultiFrame;
        internal string Problem="";
        internal void Apply(Item item)
        {
            var reasons=new List<string>();
            if (Problem!="") reasons.Add(Problem);
            if (Sensitive) reasons.Add("Possible ID or contract");
            if (MultiFrame) reasons.Add("Multiple frames • first checked");
            if (Adult>=.90) item.Route="Explicit";
            else if (Adult>=.20) reasons.Add("Possible explicit content "+Adult.ToString("P0"));
            else if (Motorcycle>=.55 && item.Route!="Explicit") item.Route="Motorcycles";
            if (item.Route=="Explicit" && reasons.Count>0) reasons.Add("Explicit suggested");
            item.Reason=String.Join(" • ",reasons);
            var tags=new List<string>();
            if (Selfie) tags.Add("Selfie");
            if (Group) tags.Add("Group photo");
            if (tags.Count>0) item.Tags=String.Join(", ",tags);
        }
    }

    byte[] Pixels(BitmapDecoder decoder,int width,int height)
    {
        bool rotated=decoder.OrientedPixelWidth!=decoder.PixelWidth;
        var transform=new BitmapTransform {
            ScaledWidth=(uint)(rotated ? height : width), ScaledHeight=(uint)(rotated ? width : height),
            InterpolationMode=BitmapInterpolationMode.Cubic
        };
        var pixels=Finish(decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8,BitmapAlphaMode.Ignore,transform,
            ExifOrientationMode.RespectExifOrientation,ColorManagementMode.ColorManageToSRgb)).DetachPixelData();
        if (pixels.Length!=width*height*4) throw new IOException("Unexpected frame size.");
        return pixels;
    }

    static SoftwareBitmap Bitmap(byte[] pixels,int width,int height)
    {
        using (var writer=new DataWriter()) {
            writer.WriteBytes(pixels);
            return SoftwareBitmap.CreateCopyFromBuffer(writer.DetachBuffer(),BitmapPixelFormat.Bgra8,width,height,BitmapAlphaMode.Ignore);
        }
    }

    internal bool Ocr(BitmapDecoder decoder)
    {
        if (readers.Count==0) {
            foreach (var language in OcrEngine.AvailableRecognizerLanguages) {
                if (language.LanguageTag.StartsWith("en") || language.LanguageTag.StartsWith("el")) {
                    var reader=OcrEngine.TryCreateFromLanguage(language);
                    if (reader!=null) readers.Add(reader);
                }
            }
            if (readers.Count==0) throw new IOException("Install English or Greek Windows OCR.");
        }
        double scale=Math.Min(1,1600.0/Math.Max(decoder.OrientedPixelWidth,decoder.OrientedPixelHeight));
        int width=Math.Max(1,(int)(decoder.OrientedPixelWidth*scale));
        int height=Math.Max(1,(int)(decoder.OrientedPixelHeight*scale));
        using (var bitmap=Bitmap(Pixels(decoder,width,height),width,height))
            foreach (var reader in readers)
                if (Sensitive(Finish(reader.RecognizeAsync(bitmap)).Text)) return true;
        return false;
    }

    bool PdfSensitive(string path)
    {
        var file=Finish(StorageFile.GetFileFromPathAsync(path));
        var pdf=Finish(PdfDocument.LoadFromFileAsync(file));
        for (uint i=0;i<Math.Min(3u,pdf.PageCount);i++) {
            if (Controls!=null) Controls.Wait(token);
            using (var page=pdf.GetPage(i))
            using (var stream=new InMemoryRandomAccessStream()) {
                var options=new PdfPageRenderOptions {DestinationWidth=1300};
                Finish(page.RenderToStreamAsync(stream,options));
                stream.Seek(0);
                if (Ocr(Finish(BitmapDecoder.CreateAsync(stream)))) return true;
            }
        }
        return pdf.PageCount==0;
    }

    // The explicit score of this frame alone. Only a coarse frame gets the other checks, and only those
    // that can still change the result.
    double Frame(BitmapDecoder decoder, Observation result,bool photo,bool coarse=true)
    {
        if (Controls!=null) Controls.Wait(token);
        double score=models.ExplicitScore(Pixels(decoder,384,384));
        result.Adult=Math.Max(result.Adult,score);
        token.ThrowIfCancellationRequested();
        bool bike=photo || result.Motorcycle<.55, people=photo || !result.Group || !result.Selfie;
        if (result.Adult>=.90 || !coarse || !bike && !people) return score;
        double scale=640.0/Math.Max(decoder.OrientedPixelWidth,decoder.OrientedPixelHeight);
        int width=Math.Max(1,(int)(decoder.OrientedPixelWidth*scale));
        int height=Math.Max(1,(int)(decoder.OrientedPixelHeight*scale));
        var pixels=Pixels(decoder,width,height);
        if (bike) result.Motorcycle=Math.Max(result.Motorcycle,models.MotorcycleScore(pixels,width,height));
        token.ThrowIfCancellationRequested();
        if (people && faces==null) faces=Finish(FaceDetector.CreateAsync());
        if (people) using (var bitmap=Bitmap(pixels,width,height))
        using (var gray=SoftwareBitmap.Convert(bitmap,BitmapPixelFormat.Gray8)) {
            var detected=Finish(faces.DetectFacesAsync(gray));
            result.Group |= detected.Count>=2;
            result.Selfie |= detected.Any(face=>face.FaceBox.Width>=Math.Min(width,height)*.32);
        }
        if (photo) result.Sensitive |= Ocr(decoder);
        return score;
    }

    public void Dispose() { if (models!=null) models.Dispose(); }
}


