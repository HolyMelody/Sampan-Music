using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using NAudio.Wave;

static class Program
{
    static List<object> rows = [];
    static int ends, failures;
    static Native.Callback end = () => Interlocked.Increment(ref ends), failure = () => Interlocked.Increment(ref failures);
    static int Main(string[] args)
    {
        string libs = Path.GetFullPath(args.ElementAtOrDefault(0) ?? "D:/Melody/untamed/UntamedMusicPlayer/Libraries/x64");
        string output = Path.GetFullPath(args.ElementAtOrDefault(1) ?? "results");
        Directory.CreateDirectory(output);
        for (int i=0;i<3;i++) Wave(Path.Combine(output,$"track{i+1}.wav"),i);
        Native.SetDllDirectory(libs);
        NativeLibrary.SetDllImportResolver(typeof(Program).Assembly,(n,a,p)=>n=="BassAudioEngine.dll"?NativeLibrary.Load(Path.Combine(libs,n)):IntPtr.Zero);
        int errors=0;
        if (args.ElementAtOrDefault(2)?.Equals("loopback",StringComparison.OrdinalIgnoreCase)==true)
            return LoopbackCapture(output, args.ElementAtOrDefault(3)?.Equals("exclusive",StringComparison.OrdinalIgnoreCase)==true, args.ElementAtOrDefault(4) ?? "queue");
        try {
            Native.BaeSetCallbacks(end,failure);
            if(!Native.BaeInitialize()) throw new Exception($"Initialize BASS error {Native.BaeGetLastError()}");
            foreach(bool exclusive in new[]{false,true}) {
                foreach(double speed in new[]{1.0,1.25,1.0}) {
                    Native.BaeStop();
                    bool load=Native.BaeLoadSong(Path.Combine(output,"track1.wav"),false,exclusive,.1,speed,out double duration);
                    bool play=load&&Native.BaePlay(exclusive);
                    Thread.Sleep(180);
                    double position=Native.BaeGetPositionSeconds();
                    Native.BaePause(exclusive);
                    double paused=Native.BaeGetPositionSeconds(); Thread.Sleep(100); double afterPause=Native.BaeGetPositionSeconds();
                    bool seek=Native.BaeSetPositionSeconds(.75); double afterSeek=Native.BaeGetPositionSeconds();
                    bool resume=Native.BaePlay(exclusive); Thread.Sleep(100);
                    var info=new StringBuilder(2048); Native.BaeGetOutputInfo(info,info.Capacity);
                    bool pass=load&&play&&seek&&resume&&Math.Abs(duration-2)<.004&&(exclusive?Math.Abs(paused-afterPause)<.02:true)&&Math.Abs(afterSeek-.75)<.03;
                    Row("A-topology",new{exclusive,speed,load,play,duration,durationErrorPercent=Math.Abs(duration-2)/2*100,position,paused,afterPause,seek,afterSeek,resume,outputFormat=info.ToString(),pass,error=Native.BaeGetLastError()}); if(!pass)errors++;
                }
                Native.BaeStop();
                bool loaded=Native.BaeLoadSong(Path.Combine(output,"track1.wav"),false,exclusive,.1,1,out _);
                bool played=loaded&&Native.BaePlay(exclusive); int before=ends;
                for(int track=2;track<=3&&played;track++) {
                    long token=(exclusive?100:0)+track; Native.BaeSetPreloadGeneration(token);
                    var watch=Stopwatch.StartNew();
                    bool ready=Native.BaePreloadSong(Path.Combine(output,$"track{track}.wav"),false,exclusive,.1,1,token,0,0,out double duration);
                    double preloadMs=watch.Elapsed.TotalMilliseconds;
                    bool consumed=false; long id=0;double gap=double.NaN,promoted=0;
                    while(watch.Elapsed.TotalSeconds<5) {if(Native.BaeConsumePreloadedTransition(out id,out promoted,out gap)){consumed=true;break;}Thread.Sleep(2);}
                    bool pass=ready&&consumed&&id==token&&gap==0&&Math.Abs(duration-2)<.004&&Math.Abs(promoted-2)<.004;
                    Row("B-transition",new{exclusive,track,token,ready,preloadMs,consumed,id,duration,promoted,scheduledPcmGapMs=gap,observedAfterPreloadMs=watch.Elapsed.TotalMilliseconds,position=Native.BaeGetPositionSeconds(),pass,note="scheduled PCM gap is not measured output gap"}); if(!pass){errors++;break;}
                }
                if(!played){Row("B-start",new{exclusive,loaded,played,error=Native.BaeGetLastError()});errors++;}
                var final=Stopwatch.StartNew();while(ends==before&&final.Elapsed.TotalSeconds<4)Thread.Sleep(5);
                Row("B-final-end",new{exclusive,callbacks=ends-before,failures}); if(ends-before!=1)errors++;
                for(int i=0;i<10;i++) {
                    Native.BaeStop(); bool load=Native.BaeLoadSong(Path.Combine(output,"track1.wav"),false,exclusive,.1,1,out _);
                    Native.BaePlay(exclusive); Thread.Sleep(100); Native.BaeSetPreloadGeneration(1000+i);
                    bool ready=Native.BaePreloadSong(Path.Combine(output,"track2.wav"),false,exclusive,.1,1,1000+i,0,0,out _);
                    Native.BaeCancelPreload(); bool play=Native.BaePlay(exclusive);bool seek=Native.BaeSetPositionSeconds(1.85);Thread.Sleep(250);
                    bool unexpected=Native.BaeConsumePreloadedTransition(out long id,out _,out _);bool pass=load&&ready&&play&&seek&&!unexpected;
                    Row("B-cancel",new{exclusive,iteration=i+1,load,ready,play,seek,unexpected,id,pass});if(!pass)errors++;
                }
            }
            Native.BaeStop();Thread.Sleep(150);var process=Process.GetCurrentProcess();var cpu=process.TotalProcessorTime;var idle=Stopwatch.StartNew();Thread.Sleep(15000);process.Refresh();
            Row("idle-15s",new{cpuMachinePercent=(process.TotalProcessorTime-cpu).TotalMilliseconds/idle.Elapsed.TotalMilliseconds/Environment.ProcessorCount*100,workingSetBytes=process.WorkingSet64,note="native harness only, not WinUI baseline"});
        } catch(Exception ex){Row("exception",new{type=ex.GetType().Name,ex.Message,ex.StackTrace});errors++;}
        finally{try{Native.BaeShutdown();}catch{}Row("summary",new{errors,ends,failures});File.WriteAllText(Path.Combine(output,"results.json"),JsonSerializer.Serialize(rows,new JsonSerializerOptions{WriteIndented=true}));}
        return errors==0?0:1;
    }
    static void Row(string test,object data){var row=new{test,utc=DateTimeOffset.UtcNow,data};rows.Add(row);Console.WriteLine(JsonSerializer.Serialize(row));}
    static int LoopbackCapture(string output,bool exclusive,string scenario)
    {
        Native.BaeSetCallbacks(end,failure);
        if(!Native.BaeInitialize()) throw new Exception($"Initialize BASS error {Native.BaeGetLastError()}");
        string wav=Path.Combine(output,$"{(exclusive?"exclusive":"shared")}-two-track-loopback.wav");
        using var capture=new TimestampLoopback(wav);
        capture.Start();
        Thread.Sleep(350);
        bool control=scenario.StartsWith("control",StringComparison.OrdinalIgnoreCase);
        double controlGap=scenario=="control-gap"?.053:0;
        if(control) ControlWave(Path.Combine(output,"control.wav"),controlGap);
        bool load=Native.BaeLoadSong(Path.Combine(output,control?"control.wav":"track1.wav"),false,exclusive,.5,1,out double duration1);
        bool play=load&&Native.BaePlay(exclusive);
        var startUtc=DateTimeOffset.UtcNow;
        Native.BaeSetPreloadGeneration(7001);
        double duration2=0;
        bool preload=control||Native.BaePreloadSong(Path.Combine(output,"track2.wav"),false,exclusive,.5,1,7001,0,0,out duration2);
        long token=0; double promoted=0,gap=double.NaN; bool consumed=false;
        var timeout=Stopwatch.StartNew();
        DateTimeOffset? handoffUtc=null;
        while(timeout.Elapsed.TotalSeconds<5)
        {
            if(!control&&!consumed&&Native.BaeConsumePreloadedTransition(out token,out promoted,out gap)){consumed=true;handoffUtc=DateTimeOffset.UtcNow;}
            Thread.Sleep(2);
        }
        var captureIntegrity=capture.Finish(output);
        Native.BaeStop(); Native.BaeShutdown();
        var measurements=MeasureSilence(wav,output);
        var record=new {mode=exclusive?"exclusive":"shared",scenario,controlGapSeconds=controlGap,device=capture.DeviceName,format=$"{capture.WaveFormat.SampleRate}Hz/{capture.WaveFormat.Channels}ch/{capture.WaveFormat.BitsPerSample}bit/{capture.WaveFormat.Encoding}",load,play,preload,consumed,token,duration1,duration2,promoted,scheduledPcmGapMs=double.IsNaN(gap)?(double?)null:gap,playStartedUtc=startUtc,handoffObservedUtc=handoffUtc,captureIntegrity,boundaryWindowIntegrity=capture.BoundaryWindowIntegrity(),wav,measurements,note="Device-frame/QPC packet ledger retained. Any discontinuity invalidates acceptance for the affected timeline. Local boundary integrity is separately reported. Control scenarios play one 440->880 WAV, optionally with known 53ms silence, without queue promotion. Exclusive system-loopback absence is NOT RUN."};
        File.WriteAllText(Path.Combine(output,"loopback-report.json"),JsonSerializer.Serialize(record,new JsonSerializerOptions{WriteIndented=true}));
        Console.WriteLine(JsonSerializer.Serialize(record,new JsonSerializerOptions{WriteIndented=true}));
        return load&&play&&preload&&(control||(consumed&&token==7001&&Math.Abs(promoted-2)<.004))?0:1;
    }
    static object MeasureSilence(string wav,string output)
    {
        using var reader=new WaveFileReader(wav);
        int rate=reader.WaveFormat.SampleRate,ch=reader.WaveFormat.Channels;
        int window=Math.Max(1,rate/1000); // 1 ms RMS windows avoid declaring individual sine zero crossings silent.
        byte[] buffer=new byte[rate*ch*4];var pcm=new List<double>();var rms=new List<double>();int read;double squares=0;int samples=0;
        while((read=reader.Read(buffer,0,buffer.Length))>0) for(int i=0;i+ch*4<=read;i+=ch*4){double mono=0;for(int c=0;c<ch;c++)mono+=BitConverter.ToSingle(buffer,i+c*4)/ch;pcm.Add(mono);squares+=mono*mono;samples++;if(samples==window){rms.Add(Math.Sqrt(squares/samples));squares=0;samples=0;}}
        if(samples>0)rms.Add(Math.Sqrt(squares/samples));
        // Less than -50 dBFS over 1ms is quiet; require a run of windows and report the threshold explicitly.
        double threshold=Math.Pow(10,-50/20d);int best=0,run=0,bestStart=0,runStart=0;
        for(int i=0;i<rms.Count;i++){if(rms[i]<threshold){if(run++==0)runStart=i;if(run>best){best=run;bestStart=runStart;}}else run=0;}
        int onset=rms.FindIndex(value=>value>=threshold);
        int center=(onset<0?0:onset)+2000;int from=Math.Max(0,center-250),to=Math.Min(rms.Count,center+251);
        int nearBest=0,nearRun=0,nearStart=0,nearBestStart=0;double nearMin=1;
        for(int i=from;i<to;i++){nearMin=Math.Min(nearMin,rms[i]);if(rms[i]<threshold){if(nearRun++==0)nearStart=i;if(nearRun>nearBest){nearBest=nearRun;nearBestStart=nearStart;}}else nearRun=0;}
        var spectral=new List<ToneWindow>();int spectralLength=rate/40;
        for(int offset=0;offset+spectralLength<=pcm.Count;offset+=window)
        {
            double a=ToneAmplitude(pcm,offset,spectralLength,rate,440),b=ToneAmplitude(pcm,offset,spectralLength,rate,880);
            spectral.Add(new ToneWindow((offset+spectralLength/2)/(double)rate,a,b));
        }
        double maxA=spectral.Count==0?0:spectral.Max(x=>x.Amplitude440),maxB=spectral.Count==0?0:spectral.Max(x=>x.Amplitude880);
        bool captured=maxA>.003&&maxB>.003;
        var dominantA=spectral.Where(x=>x.Amplitude440>.003&&x.Amplitude440>2*x.Amplitude880).ToArray();
        var dominantB=spectral.Where(x=>x.Amplitude880>.003&&x.Amplitude880>2*x.Amplitude440).ToArray();
        double? firstB=dominantB.Length==0?null:dominantB[0].CenterSeconds,lastA=dominantA.Length==0?null:dominantA[^1].CenterSeconds;
        double? midpoint=firstB.HasValue&&lastA.HasValue?(firstB+lastA)/2:null;
        File.WriteAllText(Path.Combine(output,"tone-windows.json"),JsonSerializer.Serialize(spectral));
        return new{measurementStatus=captured?"BOTH_TONES_CAPTURED":"UNMEASURABLE_NO_TWO_TONES",sampleRate=rate,channels=ch,totalSamples=pcm.Count,windowMs=1,quietThresholdDbfs=-50,toneOnsetSeconds=onset/1000d,expectedBoundarySeconds=center/1000d,globalLongestQuietMs=best,globalQuietStartSeconds=bestStart/1000d,aroundHandoffWindowStartSeconds=from/1000d,aroundHandoffWindowEndSeconds=to/1000d,aroundHandoffLongestQuietMs=nearBest,aroundHandoffQuietStartSeconds=nearBestStart/1000d,aroundHandoffMinimumWindowRmsDbfs=20*Math.Log10(Math.Max(nearMin,1e-12)),frequencyWindowMs=25,frequencyHopMs=1,maxAmplitude440=maxA,maxAmplitude880=maxB,lastDominant440Seconds=lastA,firstDominant880Seconds=firstB,estimatedFrequencyHandoffSeconds=midpoint,estimatedBoundaryOffsetMs=midpoint.HasValue?(midpoint-center/1000d)*1000:null,interpretation="1ms RMS silence windows below -50dBFS. Frequency windows are 25ms rectangular projections at 440/880Hz with 1ms hop; dominant requires >2x other amplitude and >0.003 absolute. Frequency timestamps have window uncertainty. Preserve device-frame gaps; reject any run with capture discontinuity. No conclusion when both tones are absent."};
    }
    sealed record ToneWindow(double CenterSeconds,double Amplitude440,double Amplitude880);
    static double ToneAmplitude(List<double> pcm,int offset,int length,int rate,double frequency)
    {
        double re=0,im=0;for(int i=0;i<length;i++){double angle=2*Math.PI*frequency*i/rate;re+=pcm[offset+i]*Math.Cos(angle);im+=pcm[offset+i]*Math.Sin(angle);}return 2*Math.Sqrt(re*re+im*im)/length;
    }
    static void Wave(string path,int track){const int rate=48000,frames=rate*2,bytes=frames*4;double frequency=track==0?440:track==1?880:1320;using var w=new BinaryWriter(File.Create(path));w.Write(Encoding.ASCII.GetBytes("RIFF"));w.Write(36+bytes);w.Write(Encoding.ASCII.GetBytes("WAVEfmt "));w.Write(16);w.Write((short)1);w.Write((short)2);w.Write(rate);w.Write(rate*4);w.Write((short)4);w.Write((short)16);w.Write(Encoding.ASCII.GetBytes("data"));w.Write(bytes);for(int i=0;i<frames;i++){short s=(short)(Math.Sin(2*Math.PI*frequency*i/rate)*16000);w.Write(s);w.Write(s);}}
    static void ControlWave(string path,double gap)
    {
        const int rate=48000;int silent=(int)Math.Round(gap*rate),frames=rate*4+silent;
        using var w=new BinaryWriter(File.Create(path));w.Write(Encoding.ASCII.GetBytes("RIFF"));w.Write(36+frames*4);w.Write(Encoding.ASCII.GetBytes("WAVEfmt "));w.Write(16);w.Write((short)1);w.Write((short)2);w.Write(rate);w.Write(rate*4);w.Write((short)4);w.Write((short)16);w.Write(Encoding.ASCII.GetBytes("data"));w.Write(frames*4);
        for(int i=0;i<frames;i++){int n=i<rate*2?i:i-rate*2-silent;double f=i<rate*2?440:880;short s=i>=rate*2&&i<rate*2+silent?(short)0:(short)(Math.Sin(2*Math.PI*f*n/rate)*16000);w.Write(s);w.Write(s);}
    }
}
static class Native
{
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]internal delegate void Callback();
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]internal static extern bool SetDllDirectory(string path);
    [DllImport("BassAudioEngine.dll")]internal static extern void BaeSetCallbacks(Callback end,Callback fail);
    [DllImport("BassAudioEngine.dll")][return:MarshalAs(UnmanagedType.Bool)]internal static extern bool BaeInitialize();
    [DllImport("BassAudioEngine.dll")]internal static extern void BaeShutdown();
    [DllImport("BassAudioEngine.dll")]internal static extern void BaeStop();
    [DllImport("BassAudioEngine.dll",CharSet=CharSet.Unicode)][return:MarshalAs(UnmanagedType.Bool)]internal static extern bool BaeLoadSong(string path,[MarshalAs(UnmanagedType.Bool)]bool online,[MarshalAs(UnmanagedType.Bool)]bool exclusive,double volume,double speed,out double duration);
    [DllImport("BassAudioEngine.dll")][return:MarshalAs(UnmanagedType.Bool)]internal static extern bool BaePlay([MarshalAs(UnmanagedType.Bool)]bool exclusive);
    [DllImport("BassAudioEngine.dll")]internal static extern void BaePause([MarshalAs(UnmanagedType.Bool)]bool exclusive);
    [DllImport("BassAudioEngine.dll")]internal static extern double BaeGetPositionSeconds();
    [DllImport("BassAudioEngine.dll")][return:MarshalAs(UnmanagedType.Bool)]internal static extern bool BaeSetPositionSeconds(double seconds);
    [DllImport("BassAudioEngine.dll")]internal static extern int BaeGetLastError();
    [DllImport("BassAudioEngine.dll",CharSet=CharSet.Unicode)][return:MarshalAs(UnmanagedType.Bool)]internal static extern bool BaeGetOutputInfo(StringBuilder text,int capacity);
    [DllImport("BassAudioEngine.dll")]internal static extern void BaeSetPreloadGeneration(long id);
    [DllImport("BassAudioEngine.dll",CharSet=CharSet.Unicode)][return:MarshalAs(UnmanagedType.Bool)]internal static extern bool BaePreloadSong(string path,[MarshalAs(UnmanagedType.Bool)]bool online,[MarshalAs(UnmanagedType.Bool)]bool exclusive,double volume,double speed,long id,double gap,double gainDb,out double duration);
    [DllImport("BassAudioEngine.dll")][return:MarshalAs(UnmanagedType.Bool)]internal static extern bool BaeConsumePreloadedTransition(out long id,out double duration,out double gapMs);
    [DllImport("BassAudioEngine.dll")]internal static extern void BaeCancelPreload();
}
