using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using AudioSnap.Core;
using AudioSnap.Windows;

namespace AudioSnap.App;
public sealed partial class MainWindow
{
    private string currentPage="Scenes";
    private IAudioBackend? native;
    private SceneEngine? sceneEngine;
    private AudioSnapshot? snapshot;
    private ScenePlan? nativePlan;
    private SceneReceipt? nativeUndo;
    private bool busyNative;
    private string nativeStatus="No Windows devices have been read. Select Refresh devices to begin.";
    private string nativeSceneName="My audio scene";
    private readonly List<SceneTarget> nativeTargets=[];
    private readonly Dictionary<string,string> endpointNames=new(StringComparer.Ordinal);
    private sealed record EndpointChoice(AudioEndpoint Endpoint)
    {
        public override string ToString() => $"{Endpoint.Name} · {(Endpoint.Direction==AudioDirection.Playback?"Output":"Mic")}";
    }
    private static string KindOf(AudioDirection d)=>d==AudioDirection.Playback?"Playback":"Microphone";
    private static string LevelOf(double? l)=>l is double v?v.ToString("0.#",CultureInfo.CurrentCulture)+"%":"Unavailable";
    private static string MuteOf(bool? m)=>m is bool b?(b?"Muted":"Unmuted"):"Mute unavailable";

    private void ConfigureNative(IAudioBackend? testBackend)
    {
        native=testBackend;
        if(native is null&&OperatingSystem.IsWindowsVersionAtLeast(10,0,22000))
            native=new WindowsAudioReader(); // Construction does not enumerate or open any stream.
        if(native is not null)sceneEngine=new(native);
        else nativeStatus="Windows 11 is required for device inventory. Offline EQ tools are still available.";
    }

    private async Task RefreshNativeAsync()
    {
        var backend=native;
        if(backend is null||busyNative)return;
        busyNative=true;nativePlan=null;nativeStatus="Reading Windows device and route status…";Open(currentPage);
        try
        {
            snapshot=await Task.Run(backend.ReadSnapshot);
            foreach(var e in snapshot.Endpoints)endpointNames[e.Id]=e.Name;
            nativeStatus=snapshot.Endpoints.Count==0?"Windows reported no endpoints.":"Read "+snapshot.Endpoints.Count+" Windows endpoints. No audio settings changed.";
        }
        catch(Exception)
        {
            snapshot=null;nativeStatus="Windows audio state could not be read. The old inventory was discarded.";
        }
        finally {busyNative=false;Open(currentPage);}
    }

    private void OpenSoundSettings()
    {
        if(!OperatingSystem.IsWindowsVersionAtLeast(10,0,22000))return;
        try {WindowsSoundSettings.Open();}
        catch(Exception ex) when(ex is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException)
        {nativeStatus="Windows Sound Settings could not be opened. No route was changed.";Open(currentPage);}
    }

    private async Task PreviewNativeAsync()
    {
        var engine=sceneEngine;
        if(engine is null||busyNative||nativeTargets.Count==0)return;
        var draft=new AudioScene(nativeSceneName.Trim(),nativeTargets.ToArray());
        if(string.IsNullOrWhiteSpace(draft.Name))
        {nativeStatus="Enter a scene name before previewing.";Open(currentPage);return;}
        busyNative=true;nativePlan=null;nativeStatus="Checking the exact requested endpoints…";Open(currentPage);
        try
        {
            nativePlan=await Task.Run(()=>engine.Preview(draft));
            nativeStatus=nativePlan.CanApply?"Review the proposed changes below.":"Scene blocked. Nothing was changed.";
        }
        catch(Exception){nativeStatus="The scene could not be reviewed. Nothing was changed.";}
        finally {busyNative=false;Open(currentPage);if(currentPage=="Scenes")Focus(nativePlan?.CanApply==true&&native?.CanWriteLevels==true?"NativeApply":"NativePreview");}
    }

    private async Task WriteNativeAsync(bool undo)
    {
        var engine=sceneEngine;
        var reviewed=nativePlan;var receipt=nativeUndo;
        if(engine is null||native?.CanWriteLevels!=true||busyNative||
           (undo?receipt is null:reviewed?.CanApply!=true||reviewed.Changes.Count==0))return;
        busyNative=true;nativePlan=null;Open(currentPage);
        try
        {
            var result=await Task.Run(()=>undo?engine.Undo(receipt!):engine.Apply(reviewed!));
            nativeStatus=result.Message;
            if(undo&&(result.Status is SceneStatus.Success or SceneStatus.RecoveryRequired))nativeUndo=null;
            else if(!undo&&result.Receipt is not null)nativeUndo=result.Receipt;
            snapshot=null; // User explicitly refreshes rather than displaying stale values as live.
        }
        catch(Exception){snapshot=null;nativeStatus="The result could not be confirmed. Check Windows Sound Settings before trying again.";}
        finally {busyNative=false;Open(currentPage);}
    }

    private Control LiveDevicesPage()
    {
        var content=Page("Devices","See your Windows audio routes.","Refresh explicitly to read current defaults and available controls. Route changes stay in Windows.");
        content.Children.Add(Wrap(DoButton("RefreshDevices",busyNative?"Reading devices…":"Refresh devices",native is not null&&!busyNative,async()=>await RefreshNativeAsync(),true),
            DoButton("SoundSettings","Windows Sound Settings",OperatingSystem.IsWindowsVersionAtLeast(10,0,22000),OpenSoundSettings)));
        content.Children.Add(Status("InventoryStatus",nativeStatus));
        if(snapshot is not { } current)return content;
        var routes=Stack(7,T("WINDOWS DEFAULTS",12,Gold,FontWeight.SemiBold));
        foreach(var item in from d in Enum.GetValues<AudioDirection>() from r in Enum.GetValues<AudioRole>() select (d,r))
        {
            var identity=current.Defaults.SingleOrDefault(x=>x.Direction==item.d&&x.Role==item.r);
            var endpoint=current.Endpoints.SingleOrDefault(e=>e.Id==identity?.EndpointId&&e.Direction==item.d);
            var status=identity?.EndpointId is null?"No default":endpoint is null?"Default not in this inventory":endpoint.Name+(endpoint.IsActive?"":" (inactive)");
            routes.Children.Add(T(KindOf(item.d)+" · "+item.r+"  /  "+status,12,Ink));
        }
        content.Children.Add(Card(routes));
        var list=Stack(7,T("CURRENT INVENTORY",12,Gold,FontWeight.SemiBold));
        foreach(var e in current.Endpoints)
            list.Children.Add(Card(Stack(3,T(e.Name,13,Ink,FontWeight.SemiBold),
                T(KindOf(e.Direction)+" · "+(e.IsActive?LevelOf(e.VolumePercent)+" · "+MuteOf(e.IsMuted):"Inactive"),11,e.IsActive?Teal:Warn)),Field));
        content.Children.Add(Card(list));return content;
    }

    private Control LiveScenesPage()
    {
        var capable=native?.CanWriteLevels==true;
        var content=Page("Scenes","Review playback and microphone levels.",
            capable?"Choose exact endpoints, preview the full scene, then Apply. AudioSnap does not switch routes.":"Build and preview a scene. This backend reads levels but cannot apply or undo them.");
        content.Children.Add(Wrap(DoButton("RefreshDevices",busyNative?"Reading devices…":"Refresh devices",native is not null&&!busyNative,async()=>await RefreshNativeAsync())));
        content.Children.Add(Status("InventoryStatus",nativeStatus));
        var name=new TextBox{Name="LiveSceneName",Text=nativeSceneName,MaxLength=120,Width=210,HorizontalAlignment=HorizontalAlignment.Left,IsEnabled=!busyNative};
        Avalonia.Automation.AutomationProperties.SetName(name,"Scene name");
        Button? applyButton=null;
        name.TextChanged+=(_,_)=>{nativeSceneName=name.Text??"";nativePlan=null;if(applyButton is not null)applyButton.IsEnabled=false;};
        content.Children.Add(Stack(3,T("Scene name",11,Muted),name));
        if(snapshot is { } current)
        {
            var list=current.Endpoints.Where(e=>e.IsActive&&(e.VolumePercent.HasValue||e.IsMuted.HasValue)).Select(e=>new EndpointChoice(e)).ToArray();
            var choice=new ComboBox{Name="LiveEndpoint",ItemsSource=list,PlaceholderText="Choose endpoint",MinWidth=160,MaxWidth=300,IsEnabled=!busyNative};
            Avalonia.Automation.AutomationProperties.SetName(choice,"Endpoint");
            var volume=new NumericUpDown{Name="LiveVolume",Minimum=0,Maximum=100,Width=100,IsEnabled=!busyNative};
            Avalonia.Automation.AutomationProperties.SetName(volume,"Volume target percent; leave blank to preserve");
            var mute=new ComboBox{Name="LiveMute",ItemsSource=new[]{"Keep current mute","Mute","Unmute"},SelectedIndex=0,IsEnabled=!busyNative};
            Avalonia.Automation.AutomationProperties.SetName(mute,"Mute preference");
            choice.SelectionChanged+=(_,_)=>{var picked=(choice.SelectedItem as EndpointChoice)?.Endpoint;volume.Value=null;volume.IsEnabled=picked?.VolumePercent.HasValue==true;mute.SelectedIndex=0;mute.IsEnabled=picked?.IsMuted.HasValue==true;};
            var add=DoButton("AddTarget","Add target",list.Length>0&&!busyNative,()=>
            {
                if(choice.SelectedItem is not EndpointChoice selected)return;
                var e=selected.Endpoint;
                var newTarget=new SceneTarget(e.Id,e.Direction,volume.Value is decimal v?(double)v:null,mute.SelectedIndex switch{1=>true,2=>false,_=>null});
                if(newTarget.VolumePercent is null&&newTarget.IsMuted is null)
                {nativeStatus="Set a volume or mute target first.";Open("Scenes");return;}
                var index=nativeTargets.FindIndex(t=>t.EndpointId==e.Id);
                if(index<0&&nativeTargets.Count>=32){nativeStatus="A scene supports at most 32 endpoints.";Open("Scenes");return;}
                if(index<0)nativeTargets.Add(newTarget);else nativeTargets[index]=newTarget;
                nativePlan=null;nativeStatus="Draft changed. Preview again before applying.";Open("Scenes");Focus("NativePreview");
            });
            content.Children.Add(Card(Wrap(Stack(3,T("Endpoint",11,Muted),choice),Stack(3,T("Volume %",11,Muted),volume),Stack(3,T("Mute",11,Muted),mute),add)));
        }
        if(nativeTargets.Count>0)
        {
            var targets=Stack(7,T("DRAFT TARGETS",12,Gold,FontWeight.SemiBold));
            foreach(var t in nativeTargets)
                targets.Children.Add(T(endpointNames.GetValueOrDefault(t.EndpointId,"Previously chosen endpoint")+" · "+
                    (t.VolumePercent is null?"Keep volume":LevelOf(t.VolumePercent))+" · "+(t.IsMuted is null?"Keep mute":MuteOf(t.IsMuted)),12,Ink));
            targets.Children.Add(DoButton("ClearTargets","Clear targets",!busyNative,()=>{nativeTargets.Clear();nativePlan=null;Open("Scenes");}));
            content.Children.Add(Card(targets));
        }
        var review=Stack(7,T("REVIEW",12,Gold,FontWeight.SemiBold));
        if(nativePlan is { } p)
        {
            foreach(var reason in p.Reasons)review.Children.Add(T(reason,12,Warn));
            foreach(var note in p.Notes)review.Children.Add(T(note,11,Muted));
            foreach(var c in p.Changes)review.Children.Add(T(c.Before.Name+" · "+LevelOf(c.Before.VolumePercent)+" → "+LevelOf(c.After.VolumePercent)+" · "+MuteOf(c.Before.IsMuted)+" → "+MuteOf(c.After.IsMuted),12,Teal));
            if(p.CanApply&&p.Changes.Count==0)review.Children.Add(T("Requested state is already active.",12,Teal));
        }
        applyButton=DoButton("NativeApply","Apply",capable&&!busyNative&&nativePlan is {CanApply:true,Changes.Count:>0},async()=>await WriteNativeAsync(false),true);
        review.Children.Add(Wrap(DoButton("NativePreview","Preview scene",sceneEngine is not null&&!busyNative&&nativeTargets.Count>0,async()=>await PreviewNativeAsync()),
            applyButton,
            DoButton("NativeUndo","Undo",capable&&!busyNative&&nativeUndo is not null,async()=>await WriteNativeAsync(true))));
        content.Children.Add(Card(review));return content;
    }
}
