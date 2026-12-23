using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using AudioSnap.Core;
using AudioSnap.Dsp;

namespace AudioSnap.App;
public sealed partial class MainWindow : Window
{
    private static IBrush B(string c) => new SolidColorBrush(Color.Parse(c));
    private readonly SolidColorBrush CanvasColor=new(), Rail=new(), Surface=new(), Edge=new(), Ink=new(), Muted=new(),
        Gold=new(), Teal=new(), Warn=new(), Field=new(), AccentSurface=new(), AccentInk=new(), Hover=new(), Selection=new();
    private readonly DemoSession sample = new();
    private readonly bool designPreview;
    private readonly ContentControl pageHost = new();
    private readonly Dictionary<string,Button> nav = new(StringComparer.Ordinal);
    private Scene scene = DemoSession.Scenes[0];
    private Plan? plan;
    private string? activity;
    private bool parametric, bypass;
    private double preamp = -3;
    private readonly double[] graphGains = [0,-1,0,0,2,2.5,0.5,0,-1,0];
    private int eqRevision;
    private string? eqStatus;
    private CancellationTokenSource? auditionCancellation;
    private bool analyzing, presetBusy;
    private string graphicPresetName="AudioSnap Graphic", parametricPresetName="AudioSnap Parametric";
    private PendingPresetImport? pendingPresetImport;
    private readonly double[] paramGains = [1,2.5,-1];
    private readonly double[] freqs=[80,1000,8000], widths=[.707,1,.707];

    public MainWindow():this(false, appearancePath: Appearance.ProfilePath){}
    internal MainWindow(bool samplePreview,IAudioBackend? testBackend=null,string? appearancePath=null, Func<bool>? contrastOverride=null,
        Func<Version,bool,CancellationToken,Task<UpdateCheck>>? updateCheck=null, Func<Uri,Task<bool>>? openUri=null)
    {
        checkUpdates=updateCheck??CheckOfficialUpdatesAsync;
        openUpdateLink=openUri??(uri=>Launcher.LaunchUriAsync(uri));
        this.appearancePath=appearancePath;
        highContrast=contrastOverride??Appearance.WindowsContrast;
        (savedAppearance,appearanceMessage)=Appearance.Read(appearancePath);
        draftAppearance=savedAppearance;
        designPreview=samplePreview;
        ApplyAppearance();
        if(!samplePreview)ConfigureNative(testBackend);
        Title=designPreview?"AudioSnap — Design preview":"AudioSnap"; Width=1070; Height=720; MinWidth=680; MinHeight=480;
        Background=CanvasColor; Foreground=Ink;
        Icon=new WindowIcon(AssetLoader.Open(new Uri("avares://AudioSnap/Assets/AudioSnap-App.ico")));
        using var logoStream=AssetLoader.Open(new Uri("avares://AudioSnap/Assets/AudioSnap-App.png"));
        var logo=new Image{Source=new Bitmap(logoStream),Width=62,Height=62,HorizontalAlignment=HorizontalAlignment.Left};
        AutomationProperties.SetName(logo,"Patch wearing gold headphones");
        var shell=new Grid { ColumnDefinitions=new("172,*"), ClipToBounds=true };
        var rail=Stack(5,logo,
            T("AudioSnap",20,Ink,FontWeight.Bold), T("Degenerate Apps",11,Muted), Spacer(8), T("WORKSPACE",10,Muted,FontWeight.SemiBold));
        foreach(var (id,label) in new [] {("Scenes","Scenes"),("Devices","Devices"),("EQ","EQ"),("Settings","Settings"),("Appearance","Appearance"),("Updates","Updates"),("Help","Help & About")})
        {
            if(id=="Settings")rail.Children.Add(T("APP",10,Muted,FontWeight.SemiBold));
            var button=Button(id+"Nav",label,()=>Open(id),full:true,automation:id);
            button.MinHeight=30;
            button.Padding=new Thickness(8,4);
            nav.Add(id,button);rail.Children.Add(button);
        }
        rail.Children.Add(Pill(designPreview?"◉  SAMPLE MODE":"◉  LOCAL AUDIO",Gold));
        rail.Children.Add(T(designPreview?"No Windows devices are connected to this preview.":"No background listening or automatic playback.",11,Muted));
        shell.Children.Add(new Border { Background=Rail,BorderBrush=Edge,BorderThickness=new Thickness(0,0,1,0),Padding=new Thickness(12,14),Child=new ScrollViewer{Padding=new Thickness(0,0,5,0),Content=rail,HorizontalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled} });
        var frame=new Grid { RowDefinitions=new("Auto,*,Auto") };
        frame.Children.Add(new Border{Padding=new Thickness(20,13),BorderBrush=Edge,BorderThickness=new Thickness(0,0,0,1),
            Child=Stack(2,T("DEGENERATE APPS  /  AUDIO UTILITIES",11,Gold,FontWeight.SemiBold),
                T(designPreview?"Design preview • simulated levels only • no audio playback":"Scenes, endpoint inventory, and offline equalizer",11,Muted))});
        pageScroll=new ScrollViewer{Name="PageScroll",Content=pageHost,HorizontalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled};
        var scroll=pageScroll;
        var backgroundLayer=new Grid();
        backgroundLayer.Children.Add(artImage);
        backgroundLayer.Children.Add(new Border {Background=CanvasColor,Opacity=.89,IsHitTestVisible=false});
        backgroundLayer.Children.Add(frame);
        Grid.SetColumn(backgroundLayer,1);
        shell.Children.Add(backgroundLayer);
        Grid.SetRow(appearanceFooter,2);frame.Children.Add(appearanceFooter);
        Grid.SetRow(scroll,1);frame.Children.Add(scroll);
        Content=shell;
        SizeChanged+=(_,_)=>shell.ColumnDefinitions[0].Width=new GridLength(Bounds.Width<800?144:172);
        Activated+=(_,_)=>ApplyAppearance();
        var platform=Application.Current?.PlatformSettings;
        if(platform is not null)platform.ColorValuesChanged+=OnPlatformColors;
        Closed+=(_,_)=>{if(platform is not null)platform.ColorValuesChanged-=OnPlatformColors;foreach(var image in artCache.Values)image.Dispose();};
        Closed+=(_,_)=>{updateWindowClosed=true; updateRequest?.Cancel();};
        Open(designPreview?"Scenes":"Devices");
    }

    private void Open(string id)
    {
        currentPage=id;
        foreach(var (name,button) in nav)
        {
            button.Background=name==id?Field:Rail;
            button.Foreground=name==id?Ink:Muted;
            button.BorderBrush=name==id?AccentSurface:Edge;
        }
        appearanceFooter.IsVisible=id=="Appearance";
        if(id=="Appearance"){appearanceFooter.Child=BuildAppearanceFooter();}
        pageHost.Content=id switch
        {
            "Devices"=>designPreview?DevicesPage():LiveDevicesPage(), "EQ"=>EqPage(),
            "Settings"=>SettingsPage(), "Appearance"=>AppearancePage(), "Updates"=>UpdatesPage(), "Help"=>HelpPage(),
            _=>designPreview?ScenesPage():LiveScenesPage()
        };
        pageScroll.Offset=default;
    }

    private Control ScenesPage()
    {
        var content=Page("Scenes","Change only the levels you review.",
            "Preview changes first. A missing endpoint blocks the entire scene.");
        var choices=new Grid{ColumnDefinitions=new("*,12,*")};
        var pick=Stack(9,T("SCENE LIBRARY",12,Gold,FontWeight.SemiBold));
        foreach(var item in DemoSession.Scenes)
        {
            var chosen=item;
            var row=Stack(3,T(item.Symbol+"   "+item.Name,14,Ink,FontWeight.SemiBold),T(item.Detail,11,Muted));
            var btn=Button("Scene"+item.Symbol,row,()=>{scene=chosen;plan=null;activity=null;Open("Scenes");Focus("Scene"+chosen.Symbol);},
                full:true,automation:item.Name);
            btn.BorderBrush=item==scene?AccentSurface:Edge;btn.Background=item==scene?Field:Surface;
            pick.Children.Add(btn);
        }
        pick.Children.Add(T("Scenes in this preview adjust sample volume and mute. Output or input routing is not changed.",11,Muted));
        choices.Children.Add(Card(pick));
        var review=Stack(9,T("SCENE REVIEW",12,Gold,FontWeight.SemiBold),T(scene.Name,21,Ink,FontWeight.SemiBold));
        if(plan is null)review.Children.Add(T("Choose Preview to inspect every affected endpoint.",13,Muted));
        else
        {
            foreach(var m in plan.Missing)review.Children.Add(Card(Stack(3,T("BLOCKED • Missing endpoint",12,Warn,FontWeight.Bold),T(m,13,Ink),T("Nothing will be applied.",11,Muted)),Field));
            foreach(var c in plan.Changes)review.Children.Add(DeviceChange(c));
            if(plan.Changes.Length==0 && plan.Missing.Length==0)review.Children.Add(T("No sample changes to apply.",13,Teal));
        }
        var actions=Wrap(
            Button("Preview","Preview",()=>{plan=sample.Preview(scene);activity=null;Open("Scenes");Focus(plan.CanApply?"Apply":"Preview");}),
            DoButton("Apply","Apply to sample",plan?.CanApply==true,()=>{if(plan!=null&&sample.Apply(plan)){activity="Sample scene applied. No Windows audio settings changed.";plan=null;}Open("Scenes");Focus("Undo");},accent:true),
            DoButton("Undo","Undo",sample.CanUndo,()=>{if(sample.Undo()){plan=null;activity="Previous sample levels restored. No Windows audio settings changed.";}Open("Scenes");Focus("Preview");}));
        review.Children.Add(actions);
        if(activity is not null)review.Children.Add(Status("SceneFeedback",activity));
        var details=Card(review);Grid.SetColumn(details,2);choices.Children.Add(details);
        content.Children.Add(choices);
        content.Children.Add(Card(Stack(4,T("ROUTING IS READ-ONLY IN THIS PREVIEW",11,Teal,FontWeight.SemiBold),
            T("See the example playback and communications routes under Devices. This build never queries the Windows audio stack.",12,Muted))));
        return content;
    }

    private Control DeviceChange(Change c)
    {
        var delta="Volume  "+c.Before.Volume+"%  →  "+c.After.Volume+"%";
        var mute="Mute  "+(c.Before.Muted?"On":"Off")+"  →  "+(c.After.Muted?"On":"Off");
        return Card(Stack(4,T(c.Before.Name,13,Ink,FontWeight.SemiBold),T(delta+"   •   "+mute,11,Teal)),Field);
    }

    private Control DevicesPage()
    {
        var content=Page("Devices","Know what is routed where.",
            "These are example endpoints and defaults, not a live inventory.");
        var routes=new Grid { ColumnDefinitions=new("*,12,*") };
        routes.Children.Add(Card(Stack(5,T("PLAYBACK DEFAULT",11,Gold,FontWeight.SemiBold),T("USB gaming headset",17,Ink,FontWeight.SemiBold),T("Sample route • Console + multimedia",11,Teal))));
        var comm=Card(Stack(5,T("COMMUNICATIONS INPUT",11,Gold,FontWeight.SemiBold),T("USB desk microphone",17,Ink,FontWeight.SemiBold),T("Sample route • Communications",11,Teal)));
        Grid.SetColumn(comm,2); routes.Children.Add(comm);content.Children.Add(routes);
        var list=Stack(7,T("SAMPLE ENDPOINTS",12,Gold,FontWeight.SemiBold));
        foreach(var e in sample.Endpoints)
        {
            var row=new Grid{ColumnDefinitions=new("*,Auto")};
            row.Children.Add(Stack(3,T(e.Name,13,Ink,FontWeight.SemiBold),T(e.Kind==Kind.Playback?"Playback":"Microphone",11,Muted)));
            var label = e.Connected ? e.Volume+"%  ·  "+(e.Muted?"Muted":"Unmuted") : "Disconnected";
            var state=Pill(label,e.Connected?Teal:Warn);GroupRight(row,state);
            list.Children.Add(Card(row,Field));
        }
        content.Children.Add(Card(list));
        return content;
    }

    private Control EqPage()
    {
        var content=Page("EQ","Shape a draft, not your system.",
            "Edit the DSP response, analyze a WAV, or export a short A/B audition WAV. No in-app playback or system audio changes.");
        var editorMode=parametric;
        var bands=parametric?paramGains:graphGains;
        var heading=Wrap(
            Button("GraphicMode","Graphic",()=>{parametric=false;eqRevision++;pendingPresetImport=null;eqStatus=null;Open("EQ");Focus("GraphicMode");},accent:!parametric),
            Button("ParametricMode","Parametric",()=>{parametric=true;eqRevision++;pendingPresetImport=null;eqStatus=null;Open("EQ");Focus("ParametricMode");},accent:parametric));
        var peak=T("",11,Muted);peak.Name="EqLevels";
        var line=new Polyline { Stroke=Teal,StrokeThickness=2.4 };
        var chart=new Canvas{Width=490,Height=85};
        for(int i=0;i<5;i++)
        {
            var y=i*20+2;
            chart.Children.Add(new Line { StartPoint=new Point(0,y),EndPoint=new Point(490,y),Stroke=i==2?Edge:Field,StrokeThickness=1 });
        }
        chart.Children.Add(line);
        void Curve()
        {
            var processor=new EqProcessor(CurrentEq(),48000,1);
            line.Points=Enumerable.Range(0,72).Select(i=>
            {
                double x=i/71d,f=20*Math.Pow(1000,x);
                double db=bypass?0:processor.ResponseDb(f);
                return new Point(x*490,42-Math.Clamp(db,-12,12)*2.8);
            }).ToList();
            peak.Text=bypass?"BYPASS · Flat response":"DSP MODEL · 48 kHz · predicted peak boost "+processor.EstimateBoostDb().ToString("+0.0;-0.0;0.0")+" dB";
        }
        var importPanel=Stack(6);
        void Changed(){eqRevision++;eqStatus=null;pendingPresetImport=null;importPanel.IsVisible=false;Curve();}
        var scope=Stack(6,T("DRAFT RESPONSE",11,Gold,FontWeight.SemiBold),
            new Viewbox{Stretch=Stretch.Fill,Height=92,Child=chart},peak);
        content.Children.Add(Card(Stack(8,heading,Card(scope,CanvasColor))));
        var controls=Stack(6,T("DRAFT CONTROLS",11,Gold,FontWeight.SemiBold));
        var files=Stack(6,T("PRESET & OFFLINE AUDITION",11,Gold,FontWeight.SemiBold));
        var named=new TextBox{Name="EqPresetName",Text=parametric?parametricPresetName:graphicPresetName,
            MaxLength=EqLimits.MaxNameLength,MinWidth=210,HorizontalAlignment=HorizontalAlignment.Left,Background=Field,Foreground=Ink};
        AutomationProperties.SetName(named,"EQ preset name");
        named.TextChanged+=(_,_)=>{
            string next=named.Text??"";
            if(parametric!=editorMode||next==(editorMode?parametricPresetName:graphicPresetName))return;
            if(editorMode)parametricPresetName=next;else graphicPresetName=next;
            Changed();
        };
        files.Children.Add(Stack(3,T("Preset name",11,Muted),named));
        var pre=Number("Preamp","Preamp (dB)",-12,6,0.5,preamp,d=>{preamp=d;Changed();});controls.Children.Add(pre);
        var numericNames=parametric?new[]{"Low shelf","Presence bell","High shelf"}:GraphicEq.FrequenciesHz.Select(h=>h>=1000?(h/1000).ToString("0.#")+" kHz":h.ToString("0.##")+" Hz").ToArray();
        for(int index=0;index<bands.Length;index++)
        {
            int i=index;
            var row=Wrap(Number("Gain"+i,numericNames[i]+"  /  Gain (dB)",-12,12,.5,bands[i],d=>{bands[i]=d;Changed();}));
            if(parametric)
            {
                row.Children.Add(Number("Frequency"+i,"Frequency (Hz)",20,20000,10,freqs[i],d=>{freqs[i]=d;Changed();}));
                row.Children.Add(Number("Width"+i,"Q / width",.2,10,.1,widths[i],d=>{widths[i]=d;Changed();}));
            }
            controls.Children.Add(row);
        }
        var bypassControl=new CheckBox{Name="EqBypass",Content="Bypass (drawing only)",IsChecked=bypass,Foreground=Ink};
        bypassControl.IsCheckedChanged+=(_,_)=>{var next=bypassControl.IsChecked==true;if(next==bypass)return;bypass=next;Changed();};
        files.Children.Add(Wrap(bypassControl,DoButton("Audition",analyzing?"Working…":"Export A/B WAV",!designPreview&&!analyzing&&!presetBusy,async()=>await ExportAuditionAsync())));
        if(auditionCancellation is not null)files.Children.Add(Button("CancelAudition","Cancel A/B export",()=>auditionCancellation?.Cancel()));
        files.Children.Add(Wrap(DoButton("AnalyzeWav",analyzing?"Analyzing…":"Analyze WAV",!analyzing&&!presetBusy,async()=>await InspectWavAsync()),
            DoButton("ImportEq","Import EQ preset",!designPreview&&!analyzing&&!presetBusy,async()=>await ImportEqAsync()),
            DoButton("ExportEq","Export EQ preset",!designPreview&&!analyzing&&!presetBusy,async()=>await ExportEqAsync())));
        if(pendingPresetImport is { } pending)
        {
            var mode=pending.Draft.Parametric?"Parametric":"Graphic";
            var preview=pending.Draft.Preset;
            importPanel.Children.Add(T($"Review: {preview.Name} · {mode} · {preview.Bands.Count} bands · preamp {preview.PreampDb:0.##} dB",12,Gold));
            importPanel.Children.Add(T(string.Join(" · ",preview.Bands.Select(b=>$"{(pending.Draft.Parametric?b.Kind.ToString()+" ":"")}{b.FrequencyHz:0.##} Hz {b.GainDb:+0.##;-0.##;0} dB"+(pending.Draft.Parametric?$" Q {b.Q:0.####}":""))),11,Muted));
            importPanel.Children.Add(T("Applying replaces this mode's current draft controls and shared preamp. Nothing changes until you choose Apply; the original JSON stays unchanged.",11,Muted));
            importPanel.Children.Add(Wrap(Button("ApplyImportedEq","Apply imported preset",()=>{ApplyPendingPresetImport();Open("EQ");},accent:true),
                Button("CancelImportedEq","Cancel import",()=>{CancelPendingPresetImport();Open("EQ");})));
        }
        else importPanel.IsVisible=false;
        files.Children.Add(importPanel);
        if(eqStatus is not null)files.Children.Add(Status("EqFeedback",eqStatus));
        files.Children.Add(T("Analysis reads up to 30 seconds. A/B export uses the current EQ snapshot (even when graph bypass is on): the first 10 seconds dry, a short pause, then EQ. Mono/stereo PCM or float WAV only; no in-app playback.",11,Muted));
        content.Children.Add(Card(files));content.Children.Add(Card(controls));Curve();
        return content;
    }

    private Control Number(string id,string title,double min,double max,double step,double val,Action<double> change)
    {
        var control=new NumericUpDown{Name=id,Minimum=(decimal)min,Maximum=(decimal)max,Increment=(decimal)step,
            Value=(decimal)val,MinWidth=118,HorizontalAlignment=HorizontalAlignment.Left,Background=Field,Foreground=Ink};
        AutomationProperties.SetName(control,title);
        decimal last=(decimal)val;
        control.ValueChanged+=(_,_)=>{if(control.Value is decimal v&&v!=last){last=v;change((double)v);}};
        return Stack(3,T(title,11,Muted),control);
    }
    private void Focus(string name)
    {
        if(pageHost.Content is not Control scope)return;
        Avalonia.Threading.Dispatcher.UIThread.Post(()=>
        {
            var target=Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(scope).OfType<Button>().FirstOrDefault(x=>x.Name==name&&x.IsEnabled);
            if(target is not null)target.Focus();
        },Avalonia.Threading.DispatcherPriority.Input);
    }
    private static void GroupRight(Grid g,Control x){Grid.SetColumn(x,1);x.VerticalAlignment=VerticalAlignment.Center;g.Children.Add(x);}
    private StackPanel Page(string name,string title,string subtitle)
    {
        var p=Stack(12,T(name.ToUpperInvariant(),11,Teal,FontWeight.SemiBold),T(title,27,Ink,FontWeight.Bold),T(subtitle,13,Muted));
        p.Margin=new Thickness(20,16); return p;
    }
    private Border Card(Control child,IBrush? bg=null) => new() { Child=child, Background=bg??Surface,BorderBrush=Edge,
        BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(9),Padding=new Thickness(12) };
    private Border Pill(string title,IBrush color)=>new(){Background=Field,Child=T(title,10,color,FontWeight.SemiBold),
        Padding=new Thickness(7,4),CornerRadius=new CornerRadius(4),HorizontalAlignment=HorizontalAlignment.Left};
    private TextBlock Status(string id,string text){var t=T(text,12,Teal);t.Name=id;AutomationProperties.SetLiveSetting(t,AutomationLiveSetting.Polite);return t;}
    private TextBlock T(string value,double size,IBrush? color=null,FontWeight? weight=null)=>new()
        {Text=value,FontSize=size,Foreground=color??Ink,FontWeight=weight??FontWeight.Normal,TextWrapping=TextWrapping.Wrap};
    private static Border Spacer(double h)=>new(){Height=h};
    private static StackPanel Stack(double gap,params Control[] children)
    { var s=new StackPanel{Spacing=gap};foreach(var c in children)s.Children.Add(c);return s; }
    private static WrapPanel Wrap(params Control[] children)
    {var p=new WrapPanel();foreach(var c in children){c.Margin=new Thickness(0,0,6,5);p.Children.Add(c);}return p;}
    private Button DoButton(string id,string title,bool enabled,Action action,bool accent=false)
    {var b=Button(id,title,action,accent:accent);b.IsEnabled=enabled;return b;}
    private Button Button(string id,object text,Action action,bool full=false,string? automation=null,bool accent=false)
    {
        var b=new Button { Name=id,Content=text,MinHeight=34,Padding=new Thickness(9,6),Background=accent?AccentSurface:Rail,Foreground=accent?AccentInk:Ink,
            BorderBrush=Edge,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(5),HorizontalAlignment=full?HorizontalAlignment.Stretch:HorizontalAlignment.Left };
        if((automation??text as string) is string label)AutomationProperties.SetName(b,label);
        b.Click+=(_,_)=>action();return b;
    }
}
