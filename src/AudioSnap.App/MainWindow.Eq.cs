using Avalonia.Platform.Storage;
using AudioSnap.Dsp;

namespace AudioSnap.App;
public sealed partial class MainWindow
{
    private sealed record PendingPresetImport(EditorPreset Draft,int Revision);
    internal int EqDraftRevision=>eqRevision;

    internal EqPreset CurrentEq(bool requireName=false)
    {
        var name=parametric?parametricPresetName:graphicPresetName;
        bool valid=!string.IsNullOrWhiteSpace(name)&&name.Length<=EqLimits.MaxNameLength&&!name.Any(char.IsControl);
        if(!valid&&requireName)throw new ArgumentException("Choose a nonblank preset name without control characters.");
        if(!valid)name=parametric?"AudioSnap Parametric":"AudioSnap Graphic";
        return parametric
            ?new(name,preamp,[new(FilterKind.LowShelf,freqs[0],paramGains[0],widths[0]),
             new(FilterKind.Peak,freqs[1],paramGains[1],widths[1]),
             new(FilterKind.HighShelf,freqs[2],paramGains[2],widths[2])])
            :GraphicEq.Create(name,graphGains,preamp);
    }

    private async Task ImportEqAsync()
    {
        if(designPreview||analyzing||presetBusy)return;
        presetBusy=true;pendingPresetImport=null;
        int revision=eqRevision;
        try
        {
            var picked=await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title="Choose an AudioSnap EQ preset",AllowMultiple=false,
                FileTypeFilter=[new("AudioSnap EQ JSON"){Patterns=["*.json"]}]
            });
            if(picked.FirstOrDefault() is not { } file)return;
            using(file)
            {
                var path=LocalPath(file);
                if(path is null||!Path.GetExtension(path).Equals(".json",StringComparison.OrdinalIgnoreCase))
                {eqStatus="Choose a directly accessible local .json preset.";return;}
                if(currentPage=="EQ")Open("EQ");
                var draft=await Task.Run(()=>ReadEditorPreset(path));
                ReviewPresetImport(draft,revision);
            }
        }
        catch(InvalidDataException ex)
        {eqStatus=ex.Message+" Current EQ draft was not changed.";}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidOperationException)
        {eqStatus="Preset could not be read. Current EQ draft was not changed.";}
        finally{presetBusy=false;if(currentPage=="EQ")Open("EQ");}
    }

    internal static EditorPreset ReadEditorPreset(string path)
    {
        CheckOrdinaryPath(path);
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        return EditorPreset.Validate(PresetJson.Read(stream));
    }

    internal bool ReviewPresetImport(EditorPreset draft,int revision)
    {
        if(revision!=eqRevision||analyzing)
        {pendingPresetImport=null;eqStatus="EQ draft changed while loading the preset. Nothing was replaced.";return false;}
        pendingPresetImport=new(draft,revision);
        eqStatus="Preset validated. Review its name and mode, then choose Apply or Cancel.";
        return true;
    }
    internal bool ApplyPendingPresetImport()
    {
        var pending=pendingPresetImport;pendingPresetImport=null;
        if(pending is null||pending.Revision!=eqRevision||analyzing||presetBusy)
        {eqStatus="Import review is missing or stale. Nothing was replaced.";return false;}
        var p=pending.Draft.Preset;
        parametric=pending.Draft.Parametric;preamp=p.PreampDb;
        if(parametric)
        {
            parametricPresetName=p.Name;
            for(int i=0;i<3;i++){paramGains[i]=p.Bands[i].GainDb;freqs[i]=p.Bands[i].FrequencyHz;widths[i]=p.Bands[i].Q;}
        }
        else
        {
            graphicPresetName=p.Name;
            for(int i=0;i<graphGains.Length;i++)graphGains[i]=p.Bands[i].GainDb;
        }
        eqRevision++;bypass=false;eqStatus="Imported exact preset into the current draft. No system audio changes.";
        return true;
    }
    internal void CancelPendingPresetImport()
    {pendingPresetImport=null;eqStatus="Import canceled. EQ draft unchanged.";}

    private async Task InspectWavAsync()
    {
        if(designPreview||analyzing||presetBusy)return;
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

    private async Task ExportAuditionAsync()
    {
        if(designPreview||analyzing||presetBusy)return;
        analyzing=true;
        using var cancel=new CancellationTokenSource();auditionCancellation=cancel;
        var preset=CurrentEq();var revision=eqRevision;
        try
        {
            var selected=await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title="Choose a local mono/stereo WAV for A/B export",AllowMultiple=false,
                FileTypeFilter=[new("WAVE audio"){Patterns=["*.wav","*.wave"]}]
            });
            if(selected.FirstOrDefault() is not { } input)return;
            using(input)
            {
                var source=LocalPath(input);
                if(source is null||!new[]{".wav",".wave"}.Contains(Path.GetExtension(source),StringComparer.OrdinalIgnoreCase))
                {eqStatus="Choose a directly accessible local WAV.";return;}
                var output=await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title="Export A/B audition (dry, pause, EQ)",SuggestedFileName="AudioSnap-AB",DefaultExtension="wav",
                    FileTypeChoices=[new("WAVE audio"){Patterns=["*.wav"]}]
                });
                if(output is null)return;
                using(output)
                {
                    var target=LocalPath(output);
                    if(target is null||!Path.GetExtension(target).Equals(".wav",StringComparison.OrdinalIgnoreCase))
                    {eqStatus="Choose a new local .wav filename.";return;}
                    if(currentPage=="EQ")Open("EQ");
                    var result=await Task.Run(()=>SaveAuditionNew(source,target,preset,cancel.Token));
                    var match=result.DryRms>0&&result.EqRms>0
                        ? $"A/B electrical RMS {Db(result.DryRms)} / {Db(result.EqRms)} dBFS"
                        :"One or both sides are silent; RMS match unavailable";
                    eqStatus=$"Exported {result.ExcerptSeconds:0.##}s twice: dry, 0.5s pause, EQ snapshot. {match}. Peak A/B {Db(result.DryPeak)} / {Db(result.EqPeak)} dBFS. Common headroom {result.SharedHeadroomDb:0.0} dB; modeled clips before trim {result.ModeledClipSamples}; skipped bands {result.SkippedBands}. No playback. Open the exported WAV in your player."
                        +(revision!=eqRevision?" EQ has since changed.":"");
                }
            }
        }
        catch(OperationCanceledException){eqStatus="A/B export canceled. No destination was committed.";}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidOperationException)
        {eqStatus="A/B export failed. Use a readable local mono/stereo PCM or float WAV and a new writable destination. Existing files were not overwritten. If cleanup failed, inspect the chosen output folder for an incomplete .audiosnap-ab-*.tmp file.";}
        finally {auditionCancellation=null;analyzing=false;if(currentPage=="EQ")Open("EQ");}
    }

    internal static AuditionComparison.Result SaveAuditionNew(string source,string target,EqPreset preset,CancellationToken cancellationToken=default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if(File.Exists(target)||Directory.Exists(target))throw new IOException("The audition destination exists.");
        var directory=Path.GetDirectoryName(target)??throw new ArgumentException("Missing destination directory.",nameof(target));
        // Reject redirected paths as well as UNC/mapped paths at the file picker.
        CheckOrdinaryPath(source);CheckOrdinaryPath(directory);
        var stage=Path.Combine(directory,".audiosnap-ab-"+Guid.NewGuid().ToString("N")+".tmp");
        bool created=false;
        try
        {
            AuditionComparison.Result result;
            using(var input=new FileStream(source,FileMode.Open,FileAccess.Read,FileShare.Read,16384,FileOptions.SequentialScan))
            using(var output=new FileStream(stage,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                created=true;
                result=AuditionComparison.Render(input,output,preset,cancellationToken);
                output.Flush(true);
            }
            cancellationToken.ThrowIfCancellationRequested();
            CheckOrdinaryPath(directory);
            File.Move(stage,target,overwrite:false);
            created=false;
            return result;
        }
        finally
        {
            if(created)try {File.Delete(stage);}
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
            {throw new IOException("Could not remove incomplete A/B staging file.",ex);}
        }
    }

    private static void CheckOrdinaryPath(string path)
    {
        for(string? p=Path.GetFullPath(path);p is not null;p=Path.GetDirectoryName(p))
            if((File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)throw new IOException("Redirected paths are unsupported.");
    }

    private async Task ExportEqAsync()
    {
        if(designPreview||analyzing||presetBusy)return;
        presetBusy=true;
        try
        {
            var preset=CurrentEq(requireName:true);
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
        {eqStatus="EQ preset could not be saved. Choose a new writable filename; existing files were not overwritten. If cleanup failed, inspect the chosen folder for an incomplete .audiosnap-*.tmp file."; }
        finally {presetBusy=false;if(currentPage=="EQ")Open("EQ");}
    }

    internal static void SavePresetNew(string path,EqPreset preset)
    {
        if(File.Exists(path)||Directory.Exists(path))throw new IOException("The preset destination exists.");
        var directory=Path.GetDirectoryName(path)??throw new ArgumentException("Missing destination directory.",nameof(path));
        CheckOrdinaryPath(directory);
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
            CheckOrdinaryPath(directory);
            File.Move(stage,path,overwrite:false);
            created=false;
        }
        finally
        {
            if(created)try {CheckOrdinaryPath(directory);File.Delete(stage);}
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
            {throw new IOException("Could not remove incomplete preset staging file.",ex);}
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
