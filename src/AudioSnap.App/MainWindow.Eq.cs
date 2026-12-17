using Avalonia.Platform.Storage;
using AudioSnap.Dsp;

namespace AudioSnap.App;
public sealed partial class MainWindow
{
    private EqPreset CurrentEq()=>parametric
        ?new("AudioSnap Parametric",preamp,
            [new(FilterKind.LowShelf,freqs[0],paramGains[0],widths[0]),
             new(FilterKind.Peak,freqs[1],paramGains[1],widths[1]),
             new(FilterKind.HighShelf,freqs[2],paramGains[2],widths[2])])
        :GraphicEq.Create("AudioSnap Graphic",graphGains,preamp);

    private async Task InspectWavAsync()
    {
        if(designPreview||analyzing)return;
        analyzing=true;
        var preset=CurrentEq();var revision=eqRevision;var dry=bypass;
        try
        {
            var selected=await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title="Choose a WAV for offline analysis",AllowMultiple=false,
                FileTypeFilter=[new("WAVE audio"){Patterns=["*.wav","*.wave"]}]
            });
            if(selected.FirstOrDefault() is not { } file)return;
            using(file)
            {
                var path=LocalPath(file);
                if(path is null){eqStatus="Network-share and mapped-drive paths are blocked; choose a directly accessible WAV.";return;}
                if(!new[]{"wav","wave"}.Contains(Path.GetExtension(path).TrimStart('.'),StringComparer.OrdinalIgnoreCase))
                {eqStatus="Only a WAV file can be analyzed.";return;}
                if(currentPage=="EQ")Open("EQ");
                var result=await Task.Run(()=>
                {
                    using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,16384,FileOptions.SequentialScan);
                    return AnalyzeWav(stream,preset,dry);
                });
                if(revision==eqRevision)
                    eqStatus=$"Analyzed {result.Seconds:0.##}s · {result.Rate} Hz · {result.Channels} channel(s) · input {Db(result.Before)} dBFS → {(dry?"bypassed":"modeled output")} {Db(result.After)} dBFS · {result.Clip} clipped sample(s) before clamping. No playback.";
            }
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidOperationException)
        {if(revision==eqRevision)eqStatus="The selected WAV could not be analyzed. Use a readable, supported PCM or float WAV.";}
        finally {analyzing=false;if(currentPage=="EQ")Open("EQ");}
    }

    private async Task ExportEqAsync()
    {
        if(designPreview)return;
        var preset=CurrentEq();
        try
        {
            var file=await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title="Save AudioSnap EQ preset",SuggestedFileName="AudioSnap-EQ",DefaultExtension="json",
                FileTypeChoices=[new("AudioSnap EQ JSON"){Patterns=["*.json"]}]
            });
            if(file is null)return;
            using(file)
            {
                var path=LocalPath(file);
                if(path is null||!Path.GetExtension(path).Equals(".json",StringComparison.OrdinalIgnoreCase))
                {eqStatus="Choose a local .json destination for the preset.";return;}
                if(File.Exists(path)||Directory.Exists(path)){eqStatus="This destination already exists. Choose a new filename; nothing was overwritten.";return;}
                await Task.Run(()=>SavePresetNew(path,preset));
                eqStatus="EQ data exported. No audio, routes, or endpoint information was written.";
            }
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidOperationException)
        {eqStatus="EQ preset could not be saved. Choose a new writable filename; existing files were not overwritten."; }
        finally {if(currentPage=="EQ")Open("EQ");}
    }

    internal static void SavePresetNew(string path,EqPreset preset)
    {
        if(File.Exists(path)||Directory.Exists(path))throw new IOException("The preset destination exists.");
        var directory=Path.GetDirectoryName(path)??throw new ArgumentException("Missing destination directory.",nameof(path));
        var stage=Path.Combine(directory,".audiosnap-"+Guid.NewGuid().ToString("N")+".tmp");
        var created=false;
        try
        {
            using(var stream=new FileStream(stage,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                created=true;
                PresetJson.Write(stream,preset);
                stream.Flush(true);
            }
            File.Move(stage,path,overwrite:false);
            created=false;
        }
        finally
        {
            if(created)try {File.Delete(stage);}catch(IOException){}catch(UnauthorizedAccessException){}
        }
    }

    private static string? LocalPath(IStorageFile file)
    {
        if(!file.Path.IsFile||file.Path.IsUnc)return null;
        var path=file.TryGetLocalPath();
        if(path is null||!Path.IsPathFullyQualified(path))return null;
        if(OperatingSystem.IsWindows()&&new DriveInfo(Path.GetPathRoot(path)!).DriveType is DriveType.Network or DriveType.Unknown or DriveType.NoRootDirectory)return null;
        return path;
    }

    internal static (int Rate,int Channels,double Seconds,double Before,double After,long Clip)
        AnalyzeWav(Stream source,EqPreset preset,bool bypass=false)
    {
        using var wav=WavReader.Open(source,leaveOpen:true);
        var eq=new EqProcessor(preset,wav.SampleRate,wav.Channels);
        var samples=new float[2048*wav.Channels];
        long max=Math.Min(wav.FrameCount,30L*wav.SampleRate),read=0,clips=0;
        double before=0,after=0;
        while(read<max)
        {
            var n=wav.ReadFrames(samples.AsSpan(0,(int)Math.Min(max-read,2048)*wav.Channels));
            if(n==0)break;
            var m=eq.Process(samples.AsSpan(0,n*wav.Channels),bypass:bypass,clampOutput:false);
            before=Math.Max(before,m.InputPeak);after=Math.Max(after,m.OutputPeak);clips+=m.ClippedSamples;read+=n;
        }
        return(wav.SampleRate,wav.Channels,(double)read/wav.SampleRate,before,after,clips);
    }
    private static string Db(double raw)=>raw<=0?"−∞":(20*Math.Log10(raw)).ToString("0.0");
}
