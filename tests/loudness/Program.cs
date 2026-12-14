using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using NAudio.Wave;

class Program
{
    static readonly List<object> rows = [];
    static string Output = "";
    static int Main(string[] args)
    {
        if(args.Length<2) { Console.Error.WriteLine("Usage: <native DLL directory> <output directory> [gain|scan [source]|measure <sources...>|analyze <capture.wav>]"); return 2; }
        string libs = Path.GetFullPath(args[0]);
        Output = Path.GetFullPath(args.ElementAtOrDefault(1) ?? "results");
        Directory.CreateDirectory(Output);
        Native.SetDllDirectory(libs);
        NativeLibrary.SetDllImportResolver(typeof(Program).Assembly, (n,a,p) => n=="BassAudioEngine.dll" ? NativeLibrary.Load(Path.Combine(libs,n)) : IntPtr.Zero);
        try
        {
            if (!Native.BaeInitialize()) throw new Exception("BASS init error "+Native.BaeGetLastError());
            if(args.ElementAtOrDefault(2)=="scan") ScanCpu(args.ElementAtOrDefault(3));
            else if(args.ElementAtOrDefault(2)=="measure") MeasureFiles(args.Skip(3).ToArray());
            else if(args.ElementAtOrDefault(2)=="analyze") Row("gain-loopback-analysis",Analyze(args.ElementAtOrDefault(3) ?? throw new ArgumentException("WAV path required.")));
            else Capture();
            return 0;
        }
        catch(Exception ex) { Row("exception",new{ex.Message,ex.StackTrace}); return 1; }
        finally { Native.BaeStop(); Native.BaeShutdown(); File.WriteAllText(Path.Combine(Output,"results.json"),JsonSerializer.Serialize(rows,new JsonSerializerOptions{WriteIndented=true})); }
    }
    static void Row(string test,object data) {var row=new{test,utc=DateTimeOffset.UtcNow,data};rows.Add(row);Console.WriteLine(JsonSerializer.Serialize(row));}
    static void Capture()
    {
        string tone=Path.Combine(Output,"tone.wav"); Wave(tone);
        string captured=Path.Combine(Output,"gain-loopback.wav");
        using var capture=new WasapiLoopbackCapture();
        using var writer=new WaveFileWriter(captured,capture.WaveFormat);
        var done=new ManualResetEventSlim();
        capture.DataAvailable+=(_,e)=>{lock(writer)writer.Write(e.Buffer,0,e.BytesRecorded);};
        capture.RecordingStopped+=(_,e)=>done.Set();
        capture.StartRecording();Thread.Sleep(250);
        Native.BaeSetNormalizationGain(0);
        bool load=Native.BaeLoadSong(tone,false,false,.25,1,out var duration);
        bool play=Native.BaePlay(false);
        var watch=Stopwatch.StartNew();
        Thread.Sleep(1600); double zeroAt=watch.Elapsed.TotalSeconds;Native.BaeSetNormalizationGain(0);
        Thread.Sleep(1600); double reduceAt=watch.Elapsed.TotalSeconds;Native.BaeSetNormalizationGain(-6);
        Thread.Sleep(2600); double restoreAt=watch.Elapsed.TotalSeconds;Native.BaeSetNormalizationGain(0);
        Thread.Sleep(2800);capture.StopRecording();done.Wait(2000);
        lock(writer)writer.Flush();writer.Dispose();
        Row("gain-loopback",new{load,play,duration,zeroAt,reduceAt,restoreAt,format=capture.WaveFormat.ToString(),wav=captured,measurements=Analyze(captured)});
    }
    static object Analyze(string file)
    {
        using var reader=new AudioFileReader(file);int channels=reader.WaveFormat.Channels,rate=reader.WaveFormat.SampleRate;
        var data=new List<float>();var buffer=new float[rate*channels];int got;while((got=reader.Read(buffer,0,buffer.Length))>0)data.AddRange(buffer.AsSpan(0,got).ToArray());
        int frames=data.Count/channels;int bin=Math.Max(1,rate/100);var rms=new List<double>();
        for(int frame=0;frame+bin<=frames;frame+=bin){double sum=0;for(int f=frame;f<frame+bin;f++){double mono=0;for(int c=0;c<channels;c++)mono+=data[f*channels+c]/channels;sum+=mono*mono;}rms.Add(Math.Sqrt(sum/bin));}
        int onset=rms.FindIndex(x=>x>.001);
        if(onset<0 || rms.Count<onset+830) return new { measurementStatus="UNMEASURABLE_INSUFFICIENT_TONE", frames, seconds=frames/(double)rate, onset, note="No gain or smoothing claim can be made from an empty/truncated capture." };
        double baseAmp=rms.Skip(onset+60).Take(80).Average();
        var relative=rms.Select(x=>x/baseAmp).ToArray();double target=Math.Pow(10,-6/20d);
        var downFit=FitExponential(relative,target,2.5,6.0,false);
        var upFit=FitExponential(relative,target,6.0,9.5,true);
        int lowFrom=(int)Math.Ceiling((downFit.fitStartSeconds+1.0)*100),lowTo=(int)Math.Floor((upFit.fitStartSeconds-.2)*100);
        if(lowTo<=lowFrom || lowTo>rms.Count) throw new InvalidDataException("No steady gain window between fitted transitions.");
        double lowAmp=rms.Skip(lowFrom).Take(lowTo-lowFrom).Average();
        double zeroAmp=rms.Skip(onset+180).Take(70).Average(),backAmp=rms.Skip(onset+780).Take(50).Average();
        var bins=rms.Select((x,i)=>new{seconds=i*.01,rmsDbfs=20*Math.Log10(Math.Max(x,1e-12)),relativeAmplitude=x/baseAmp}).ToArray();
        File.WriteAllText(Path.Combine(Output,"gain-bins.json"),JsonSerializer.Serialize(bins,new JsonSerializerOptions{WriteIndented=true}));
        return new{windowMilliseconds=10,toneOnsetSeconds=onset*.01,baselineRmsDbfs=20*Math.Log10(baseAmp),zeroChangeDb=20*Math.Log10(zeroAmp/baseAmp),reducedChangeDb=20*Math.Log10(lowAmp/baseAmp),steadyReducedWindowStart=lowFrom*.01,steadyReducedWindowEnd=lowTo*.01,restoredChangeDb=20*Math.Log10(backAmp/baseAmp),decreaseFit=downFit,increaseFit=upFit,note="Fit single-pole exponential on 10ms RMS series; steady reduced window begins 5 time constants after the observed decrease and ends before the observed restore, absorbing WASAPI latency. Disabled is native 0dB; old prechange binary comparison NOT RUN."};
    }
    sealed record FitResult(double fitStartSeconds,double timeConstantMilliseconds,double rmseAmplitude);
    static FitResult FitExponential(double[] values,double target,double startMin,double startMax,bool rising)
    {
        double best=double.PositiveInfinity,bestStart=double.NaN,bestTau=double.NaN;int from=(int)(startMin*100),to=Math.Min(values.Length-100,(int)(startMax*100));
        for(double tau=.02;tau<=.801;tau+=.005) for(int start=from;start<to;start++)
        {
            double sse=0;int count=0;for(int i=start;i<Math.Min(values.Length,start+80);i++){double dt=(i-start)/100d;double expected=rising?1+(target-1)*Math.Exp(-dt/tau):target+(1-target)*Math.Exp(-dt/tau);double d=values[i]-expected;sse+=d*d;count++;}
            if(count>=60&&sse/count<best){best=sse/count;bestStart=start/100d;bestTau=tau;}
        }
        return new(bestStart,bestTau*1000,Math.Sqrt(best));
    }
    static void ScanCpu(string? source)
    {
        if(string.IsNullOrWhiteSpace(source)){ source=Path.Combine(Output,"scan-120s.wav"); Wave(source,120); }
        const int seconds=30; var p=Process.GetCurrentProcess(); var watch=new Stopwatch(); long beforeMemory=p.WorkingSet64;
        var baseline=new List<double>();
        for(int sample=1;sample<=2;sample++) { var before=p.TotalProcessorTime; watch.Restart();Thread.Sleep(seconds*1000);watch.Stop();p.Refresh();double cpu=(p.TotalProcessorTime-before).TotalMilliseconds/watch.Elapsed.TotalMilliseconds/Environment.ProcessorCount*100;baseline.Add(cpu);Row("idle-negative-control",new{sample,seconds,cpuMachinePercent=cpu,workingSetBytes=p.WorkingSet64,processors=Environment.ProcessorCount}); }
        var openedEvent=new ManualResetEventSlim();var beginScan=new ManualResetEventSlim();int chunks=0,status=0;long threadTicks=0;double openMs=0;Exception? failure=null;
        var worker=new Thread(()=>{nint context=0;try{Thread.CurrentThread.Priority=ThreadPriority.Lowest;var opening=Stopwatch.StartNew();Console.WriteLine("scan-open-start "+DateTimeOffset.UtcNow.ToString("O"));context=Native.BaeLoudnessOpen(source);openMs=opening.Elapsed.TotalMilliseconds;Console.WriteLine("scan-open-complete "+openMs+" context="+context);if(context==0){status=-10;openedEvent.Set();return;}openedEvent.Set();beginScan.Wait();var timing=Stopwatch.StartNew();try{while(timing.Elapsed.TotalSeconds<seconds&&status==0){long a=CpuTicks();status=Native.BaeLoudnessRead(context);long elapsed=Math.Max(0,CpuTicks()-a);threadTicks+=elapsed;chunks++;double duty=Math.Min(.01,.0005*Environment.ProcessorCount);int delay=Math.Clamp((int)Math.Ceiling(elapsed/10000.0/duty),5,1000);Thread.Sleep(delay);}}finally{Native.BaeLoudnessClose(context);context=0;}}catch(Exception ex){failure=ex;openedEvent.Set();}finally{if(context!=0)Native.BaeLoudnessClose(context);}}) { IsBackground=true };
        worker.Start();bool opened=openedEvent.Wait(TimeSpan.FromMinutes(2));if(!opened||status==-10||failure is not null)throw new InvalidOperationException("Scanner could not open source.",failure);
        p.Refresh();long scanStartMemory=p.WorkingSet64;var beforeScanCpu=p.TotalProcessorTime;watch.Restart();beginScan.Set();bool completed=worker.Join(TimeSpan.FromSeconds(seconds+90));watch.Stop();p.Refresh();double scanCpu=(p.TotalProcessorTime-beforeScanCpu).TotalMilliseconds/watch.Elapsed.TotalMilliseconds/Environment.ProcessorCount*100;
        double baselineCpu=baseline.Average();Row("throttled-scan",new{measurementStatus=completed&&chunks>0&&failure is null?"VALID":"INVALID_NO_SCAN",opened,completed,openExcludedMs=openMs,failure=failure?.ToString(),cpuMachinePercent=scanCpu,baselineSamplesMachinePercent=baseline,baselineMeanCpuMachinePercent=baselineCpu,deltaCpuMachinePercent=scanCpu-baselineCpu,workingSetBeforeScanBytes=scanStartMemory,workingSetAfterScanBytes=p.WorkingSet64,workingSetDeltaDuringScanBytes=p.WorkingSet64-scanStartMemory,workingSetDeltaWholeProcessBytes=p.WorkingSet64-beforeMemory,elapsedMilliseconds=watch.Elapsed.TotalMilliseconds,windowSeconds=seconds,chunks,status,readThreadCpuMilliseconds=threadTicks/10000d,processors=Environment.ProcessorCount,source=Path.GetFileName(source),note="Standalone harness negative controls use the same process and 30-second windows; BaeLoudnessOpen is excluded. Not a full WinUI app measurement."});
        if(!completed||chunks==0||failure is not null) throw new InvalidOperationException("Scan measurement was not valid.",failure);
    }
    static void MeasureFiles(string[] sources)
    {
        foreach(var source in sources)
        {
            Console.WriteLine("measure-open-start "+DateTimeOffset.UtcNow.ToString("O"));
            var watch=Stopwatch.StartNew();var context=Native.BaeLoudnessOpen(source);
            Console.WriteLine("measure-open-complete "+watch.Elapsed.TotalMilliseconds+" context="+context);
            if(context==0){Row("file-measurement",new{source=Path.GetFileName(source),valid=false,error=Native.BaeGetLastError()});continue;}
            try{int chunks=0,status;do{status=Native.BaeLoudnessRead(context);chunks++;}while(status==0);bool valid=Native.BaeLoudnessResult(context,out var lufs,out var peak);double gain=Math.Min(Math.Clamp(-18-lufs,-60,24),-1-peak);Row("file-measurement",new{source=Path.GetFileName(source),valid,status,chunks,lufs,truePeakDbfs=peak,gainDb=gain,predictedNormalizedLufs=lufs+gain,elapsedMs=watch.Elapsed.TotalMilliseconds});}finally{Native.BaeLoudnessClose(context);}
        }
    }
    static long CpuTicks(){long c=0,e=0,k=0,u=0;return Native.GetThreadTimes(new nint(-2),ref c,ref e,ref k,ref u)?k+u:10000;}
    static void Wave(string path,int seconds=10){const int rate=48000;int frames=rate*seconds,bytes=frames*4;using var w=new BinaryWriter(File.Create(path));w.Write(Encoding.ASCII.GetBytes("RIFF"));w.Write(36+bytes);w.Write(Encoding.ASCII.GetBytes("WAVEfmt "));w.Write(16);w.Write((short)1);w.Write((short)2);w.Write(rate);w.Write(rate*4);w.Write((short)4);w.Write((short)16);w.Write(Encoding.ASCII.GetBytes("data"));w.Write(bytes);for(int i=0;i<frames;i++){short s=(short)(Math.Sin(2*Math.PI*997*i/rate)*12000);w.Write(s);w.Write(s);}}
}
static class Native
{
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]internal static extern bool SetDllDirectory(string path);
    [DllImport("kernel32.dll")][return:MarshalAs(UnmanagedType.Bool)]internal static extern bool GetThreadTimes(nint thread,ref long creation,ref long exit,ref long kernel,ref long user);
    [DllImport("BassAudioEngine.dll")][return:MarshalAs(UnmanagedType.Bool)]internal static extern bool BaeInitialize();
    [DllImport("BassAudioEngine.dll")]internal static extern void BaeShutdown();
    [DllImport("BassAudioEngine.dll")]internal static extern void BaeStop();
    [DllImport("BassAudioEngine.dll",CharSet=CharSet.Unicode)][return:MarshalAs(UnmanagedType.Bool)]internal static extern bool BaeLoadSong(string path,[MarshalAs(UnmanagedType.Bool)]bool online,[MarshalAs(UnmanagedType.Bool)]bool exclusive,double volume,double speed,out double duration);
    [DllImport("BassAudioEngine.dll")][return:MarshalAs(UnmanagedType.Bool)]internal static extern bool BaePlay([MarshalAs(UnmanagedType.Bool)]bool exclusive);
    [DllImport("BassAudioEngine.dll")]internal static extern int BaeGetLastError();
    [DllImport("BassAudioEngine.dll")]internal static extern void BaeSetNormalizationGain(double gainDb);
    [DllImport("BassAudioEngine.dll",CharSet=CharSet.Unicode)]internal static extern nint BaeLoudnessOpen(string path);
    [DllImport("BassAudioEngine.dll")]internal static extern int BaeLoudnessRead(nint context);
    [DllImport("BassAudioEngine.dll")][return:MarshalAs(UnmanagedType.Bool)]internal static extern bool BaeLoudnessResult(nint context,out double lufs,out double peak);
    [DllImport("BassAudioEngine.dll")]internal static extern void BaeLoudnessClose(nint context);
}
