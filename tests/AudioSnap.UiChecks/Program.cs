using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AudioSnap.App;
using AudioSnap.Core;
using AudioSnap.Dsp;

AppBuilder.Configure<App>().UseSkia().WithInterFont()
    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
    .SetupWithoutStarting();
var window = new MainWindow(true);
window.Show(); Pump();
int checks=0;
void Expect(bool pass,string note)
{
    if(!pass)throw new Exception(note);
    checks++;
}
T Control<T>(string name) where T:Control =>
    window.GetVisualDescendants().OfType<T>().Single(x=>x.Name==name);
void Click(string name){Control<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Pump();}
bool Has(string text)=>window.GetVisualDescendants().OfType<TextBlock>().Any(t=>t.Text?.Contains(text,StringComparison.OrdinalIgnoreCase)==true);
void Capture(string name)
{
    Pump();using var png=window.CaptureRenderedFrame()??throw new Exception("No headless frame");
    var previews=Directory.CreateDirectory(Path.Combine("artifacts","previews")).FullName;
    png.Save(Path.Combine(previews,name+".png"),new PngBitmapEncoderOptions());
}
static void Pump(){Dispatcher.UIThread.RunJobs();AvaloniaHeadlessPlatform.ForceRenderTimerTick();Dispatcher.UIThread.RunJobs();}

Expect(Has("simulated levels only"),"Simulation disclosure is visible");
Expect(!Control<Button>("Apply").IsEnabled&&!Control<Button>("Undo").IsEnabled,"Preview before apply");
Expect(Control<Button>("DevicesNav").Focus(),"Devices nav is keyboard focusable");
window.KeyPress(Key.Space,RawInputModifiers.None,PhysicalKey.Space," ");
window.KeyRelease(Key.Space,RawInputModifiers.None,PhysicalKey.Space," ");Pump();
Expect(Has("Know what is routed"),"Space invokes the actual Devices navigation");
Expect(Control<Button>("ScenesNav").Focus(),"Scene nav is keyboard focusable");
window.KeyPress(Key.Space,RawInputModifiers.None,PhysicalKey.Space," ");
window.KeyRelease(Key.Space,RawInputModifiers.None,PhysicalKey.Space," ");Pump();
Expect(Has("Change only the levels"),"Space returns to Scenes");
Click("Preview");
Expect(Control<Button>("Apply").IsEnabled,"Connected scene may be applied to sample");
Expect(Control<Button>("Apply").IsFocused,"Keyboard focus goes to next reviewed action");
Expect(Has("44%  →  62%")&&Has("70%  →  78%"),"All changed endpoint amounts are displayed");
Capture("AudioSnap-Scene-Preview");
Click("Apply");
Expect(Has("No Windows audio settings changed")&&Control<Button>("Undo").IsEnabled,"Apply only mutates sample levels");
Click("DevicesNav");
Expect(Has("62%")&&Has("78%")&&Has("Communications")&&Has("Disconnected"),"Device routes and sample values reflect state");
Capture("AudioSnap-Devices");
Click("ScenesNav");Click("Preview");Expect(Has("No sample changes")&&!Control<Button>("Apply").IsEnabled,"Repeat Apply is not a new transaction");
Click("Scene03");Click("Preview");Expect(Control<Button>("Undo").IsEnabled&&!Control<Button>("Apply").IsEnabled,"Missing endpoint never removes a prior undo receipt");
Click("Undo");Click("Scene01");Click("Preview");
Expect(Has("44%  →  62%")&&Has("70%  →  78%"),"Undo recovers the previous sample state");
Click("Scene03");Click("Preview");
Expect(Has("BLOCKED")&&Has("HDMI dock audio")&&Has("Nothing will be applied")&&!Control<Button>("Apply").IsEnabled,
    "Missing endpoint blocks whole review despite valid mic change");
Expect(!Control<Button>("Undo").IsEnabled,"Blocked review did not create a new transaction");
Capture("AudioSnap-Scene-Blocked");
Click("Scene02");
Expect(!Control<Button>("Apply").IsEnabled,"Changing a scene invalidates previous plan");
Click("Preview");Expect(Has("28%  →  16%")&&Has("Off  →  On"),"Second scene previews the speaker and microphone mute");
Click("EQNav");
Expect(Has("DSP MODEL")&&!Control<Button>("Audition").IsEnabled&&Equals(Control<Button>("Audition").Content,"Export A/B WAV"),"Design preview does not open files; A/B export control is accurately labeled");
Expect(Control<Button>("ParametricMode").Focus(),"EQ mode is keyboard focusable");Click("ParametricMode");
Expect(Control<NumericUpDown>("Frequency0").Value==80&&Control<NumericUpDown>("Width0").Value==.707m,"Parametric fields exist");
Control<NumericUpDown>("Frequency0").Value=130;
Control<NumericUpDown>("Gain0").Value=3;
Pump();Expect(Control<NumericUpDown>("Frequency0").Value==130&&Control<NumericUpDown>("Gain0").Value==3,"EQ fields accept draft edits");
var curve=window.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Polyline>().Single();
Expect(curve.Points.Select(p=>p.Y).Distinct().Count()>3,"Illustrative curve responds to chosen draft");
Control<CheckBox>("EqBypass").IsChecked=true;Pump();
Expect(Has("BYPASS")&&curve.Points.Select(p=>p.Y).Distinct().Count()==1,"Bypass displays a flat sketch only");
Control<CheckBox>("EqBypass").IsChecked=false;Pump(); Capture("AudioSnap-EQ");
window.Width=680;window.Height=480; Click("ScenesNav");Click("Scene01");Click("Preview");Capture("AudioSnap-Compact");
foreach(var id in new[]{"ScenesNav","DevicesNav","EQNav"})
    Expect(Control<Button>(id).Bounds.Right<=172,"Compact navigation stays within its rail");
window.Close(); Pump();

var native=new NativeFixture();
window=new MainWindow(false,native);window.Show();Pump();
Expect(native.Reads==0&&!Has("sample mode"),"Live shell starts without querying or silently showing sample devices");
Click("DevicesNav");Expect(native.Reads==0&&Has("Refresh devices"),"Navigation never reads endpoints automatically");
Click("RefreshDevices");Until(()=>Has("Read 2 Windows endpoints"));
Expect(native.Reads==1&&Has("Real-shape fixture")&&Has("Communications")&&Has("No default"),"Explicit refresh reads exact ids, actual role status and unresolved defaults");
Capture("AudioSnap-Live-Devices-Fixture");
Click("ScenesNav");
var pick=Control<ComboBox>("LiveEndpoint");
pick.SelectedIndex=0;Control<NumericUpDown>("LiveVolume").Value=47;
Click("AddTarget");Click("NativePreview");Until(()=>Has("This backend can show levels only"));
Expect(!Control<Button>("NativeApply").IsEnabled&&!Control<Button>("NativeUndo").IsEnabled&&native.Writes==0,
    "Live-shape read-only provider displays changes but never permits real controls");
native.Disconnect=true;Click("NativePreview");Until(()=>Has("missing, disconnected"));
Expect(!Control<Button>("NativeApply").IsEnabled&&native.Writes==0,"Disappearing endpoint blocks without write or fallback");
window.Close();Pump();

var lookTemp=Directory.CreateTempSubdirectory("audiosnap-appearance-");
var lookFile=Path.Combine(lookTemp.FullName,"appearance.json");
try
{
    window=new MainWindow(false,new NativeFixture(),lookFile);window.Show();Pump();
    Expect(Appearance.ThemeNames.Count==54&&Appearance.FontNames.Count==26,"53 shared themes and native default, 26 shared font choices");
    Click("SettingsNav");Expect(Has("Privacy & audio"),"Settings is discoverable and distinct");
    Click("OpenAppearance");Expect(Has("Changes preview immediately"),"Settings routes to Appearance");
    var theme=Control<ComboBox>("ThemePicker"); var font=Control<ComboBox>("FontPicker"); var mode=Control<ComboBox>("ThemeMode");
    Expect(Equals(theme.SelectedItem,"AudioSnap")&&Equals(font.SelectedItem,"Inter")&&!Control<Button>("SaveAppearance").IsEnabled,
        "Fresh defaults preserve original theme and font");
    theme.SelectedItem="Grandaddy Purple";font.SelectedItem="Atkinson Hyperlegible";Pump();
    Expect(Has("Previewing unsaved")&&!File.Exists(lookFile),"Draft is not written");
    Expect(((Avalonia.Media.SolidColorBrush)window.Background!).Color==Avalonia.Media.Color.Parse("#190F26"),"Real shell brush updates with shared palette");
    Expect(window.FontFamily.ToString().Contains("Atkinson Hyperlegible"),"Font changes in real window");
    Expect(window.GetVisualDescendants().OfType<Image>().Count(x=>x.Source!=null)==2,"Selected shared preset displays artwork");
    Capture("AudioSnap-Appearance-Dark");
    Control<CheckBox>("ThemeArtwork").IsChecked=false;Pump();
    Expect(window.GetVisualDescendants().OfType<Image>().Count(x=>x.Source!=null)==1,"Artwork opt-out changes preview immediately");
    Click("DiscardAppearance");Expect(Equals(Control<ComboBox>("ThemePicker").SelectedItem,"AudioSnap")&&!File.Exists(lookFile),"Discard returns to prior visual state without writing");
    Control<ComboBox>("ThemePicker").SelectedItem="Arctic Day";Control<ComboBox>("ThemeMode").SelectedItem="Light";Pump();
    window.Width=680;window.Height=480;Pump();
    Expect(Control<Button>("SaveAppearance").TranslatePoint(new Point(0,0),window)?.Y < 450,"Save is pinned in compact window");
    Expect(Control<Button>("HelpNav").TranslatePoint(new Point(0,0),window)?.Y < 448,"Help is visible inside compact rail");
    Capture("AudioSnap-Appearance-Light-Compact");
    Click("SaveAppearance");Expect(Appearance.Read(lookFile).State.Theme=="Arctic Day"&&Has("Appearance saved"),"Save commits explicit draft");
    Click("ResetAppearance");Expect(Equals(Control<ComboBox>("ThemePicker").SelectedItem,"AudioSnap")&&Appearance.Read(lookFile).State.Theme=="Arctic Day","Defaults are previewed, not saved");
    Click("UpdatesNav");Expect(Has("AudioSnap only")&&Has("does not install updates"),"Updates honest and app-only");
    Click("HelpNav");Expect(Has("does not play")&&Has("accessibility"),"Help accurately explains limits");
    window.Close();Pump();
    window=new MainWindow(false,new NativeFixture(),lookFile,()=>true);window.Show();Pump();Click("AppearanceNav");
    Expect(Equals(Control<ComboBox>("ThemePicker").SelectedItem,"Arctic Day"),"Reopened window restores selected theme");
    Control<ComboBox>("ThemePicker").SelectedItem="Kush After Dark";Pump();
    Expect(window.GetVisualDescendants().OfType<Image>().Count(x=>x.Source!=null)==1&&Has("override colors"),"Contrast removes artwork without replacing saved theme");
    Capture("AudioSnap-Appearance-Contrast-Fixture");window.Close();Pump();
    File.WriteAllText(lookFile,"{broken");
    Expect(Appearance.Read(lookFile).Warning is not null&&!Appearance.TrySave(lookFile,new("Arctic Day"))&&File.ReadAllText(lookFile)=="{broken",
        "Unsupported/corrupt preference isn't silently overwritten");
}
finally {lookTemp.Delete(recursive:true);}
foreach(string face in Appearance.FontNames.Take(20))
{
    var fontFamily=Appearance.Font(new(Font:face));
    var typeface=new Avalonia.Media.Typeface(fontFamily);
    Expect(typeface.GlyphTypeface.FamilyName==face,"Bundled typeface resolves exact family: "+face);
}
List<bool> updateChannels=[];
List<Uri> browserLinks=[];
Version? observedVersion=null;
string updateScenario="stable";
window=new MainWindow(false,new NativeFixture(),updateCheck:async(version,previews,cancel)=>
{
    observedVersion=version;
    updateChannels.Add(previews);
    switch(updateScenario)
    {
        case "pending":await Task.Delay(Timeout.Infinite,cancel);break;
        case "offline":throw new HttpRequestException();
        case "timeout":throw new OperationCanceledException();
    }
    return previews ? new(UpdateState.ManualUpdateAvailable,"AudioSnap 0.2.0 is available as a manual preview. Nothing was downloaded or installed.")
        : new(UpdateState.NoEligibleRelease,"No stable Windows release was found. Preview releases are excluded.");
},openUri:uri=>{browserLinks.Add(uri);return Task.FromResult(uri==AudioSnapUpdates.OfficialReleases);});
window.Show();Pump();
Click("SettingsNav");Click("UpdatesNav");
Expect(updateChannels.Count==0&&browserLinks.Count==0&&Has("Stable releases only"),"No network or browser on new window or navigation; Stable is default");
Expect(Control<Button>("CheckUpdates").Focus(),"Check for updates is keyboard focusable");
window.KeyPress(Key.Space,RawInputModifiers.None,PhysicalKey.Space," ");
window.KeyRelease(Key.Space,RawInputModifiers.None,PhysicalKey.Space," ");Pump();
Expect(updateChannels.SequenceEqual(new[]{false})&&observedVersion==Version.Parse(typeof(MainWindow).Assembly.GetName().Version!.ToString(3))&&Has("No stable Windows release"),"Space explicitly requests stable using exact app version");
Expect(browserLinks.Count==0,"Checking does not open a browser");
Control<CheckBox>("PreviewUpdates").IsChecked=true;Pump();
Expect(updateChannels.Count==1&&Has("Preview releases are included")&&!Has("No stable Windows release"),"Changing channel resets status but does not check automatically");
Click("CheckUpdates");
Expect(updateChannels.SequenceEqual(new[]{false,true})&&Has("manual preview")&&Has("Nothing was downloaded or installed"),"Preview is explicit and never treated as installed");
Expect(Has("does not verify who built it")&&browserLinks.Count==0,"Provenance distinction is visible");
Capture("AudioSnap-Updates-Preview-Fixture");
Click("OpenOfficialReleases");Click("OpenProvenance");
Expect(browserLinks.SequenceEqual(new[]{AudioSnapUpdates.OfficialReleases,AudioSnapUpdates.ProvenanceHelp})&&Has("Could not open the browser"),
    "Explicit browser buttons open only fixed official links, giving a usable fallback");
updateScenario="pending";Click("CheckUpdates");
Expect(!Control<Button>("CheckUpdates").IsEnabled&&!Control<CheckBox>("PreviewUpdates").IsEnabled&&Control<Button>("CancelUpdateCheck").IsEnabled,"Checking has visible busy and cancel controls");
Click("HelpNav");Click("UpdatesNav");
Expect(updateChannels.Count==3&&!Control<Button>("CheckUpdates").IsEnabled,"Leaving and returning does not duplicate requests");
Click("CancelUpdateCheck");Until(()=>Has("Update check canceled"));
Expect(Control<Button>("CheckUpdates").IsEnabled&&!Control<Button>("CancelUpdateCheck").IsEnabled,"Cancellation lets user retry");
updateScenario="offline";Click("CheckUpdates");Expect(Has("could not be checked")&&!Has("manual preview"),"Offline failure clears stale offer");
updateScenario="timeout";Click("CheckUpdates");Expect(Has("timed out")&&!Has("manual preview"),"Timeout is a distinct status");
window.Width=680;window.Height=480;Pump();Capture("AudioSnap-Updates-Timeout-Compact-Fixture");
window.Close();Pump();
window=new MainWindow(false,new NativeFixture(),updateCheck:(_,_,_)=>throw new Exception("No mount-time update call expected"));
window.Show();Pump();Click("UpdatesNav");
Expect(Control<CheckBox>("PreviewUpdates").IsChecked==false&&Has("Stable releases only"),"Preview opt-in never persists across sessions");
Click("EQNav");Expect(Control<Button>("Audition").IsEnabled&&Equals(Control<Button>("Audition").Content,"Export A/B WAV"),"Actual EQ page exposes the offline A/B export action");
Expect(Control<Button>("ImportEq").IsEnabled&&Control<Button>("ExportEq").IsEnabled&&Control<TextBox>("EqPresetName").Text=="AudioSnap Graphic","Actual EQ page exposes named preset file controls");
var namedDraft=GraphicEq.Create("Night listening",new[]{0d,1,2,3,4,5,6,7,8,9},-4);
var originalDraft=window.CurrentEq();
Expect(window.ReviewPresetImport(EditorPreset.Validate(namedDraft),window.EqDraftRevision),"Valid named preset review accepted");
Expect(window.CurrentEq().Bands.SequenceEqual(originalDraft.Bands)&&window.CurrentEq().Name==originalDraft.Name,"Review alone cannot change current draft");
Click("EQNav");
Expect(Control<Button>("ApplyImportedEq").IsEnabled&&Has("Review: Night listening"),"Actual import review shows the name and Apply control");
Click("CancelImportedEq");
Expect(!window.ApplyPendingPresetImport()&&window.CurrentEq().Bands.SequenceEqual(originalDraft.Bands),"Cancel cannot apply or alter current draft");
Expect(window.ReviewPresetImport(EditorPreset.Validate(namedDraft),window.EqDraftRevision),"Named graphic review available");
Click("EQNav");window.Width=1070;window.Height=840;Pump();Capture("AudioSnap-Preset-Review-Fixture");Click("ApplyImportedEq");
Expect(Control<TextBox>("EqPresetName").Text=="Night listening","Explicit Apply control commits the named draft");
Expect(window.CurrentEq().Name==namedDraft.Name&&window.CurrentEq().PreampDb==namedDraft.PreampDb&&window.CurrentEq().Bands.SequenceEqual(namedDraft.Bands),"Imported named graphic draft is exact");
Expect(!window.ApplyPendingPresetImport(),"Review is single-use");
var stale=window.EqDraftRevision;
Click("ParametricMode");
Expect(!window.ReviewPresetImport(EditorPreset.Validate(namedDraft),stale),"Stale revision refuses loaded preset");
var paramImport=new EqPreset("Voice", -2.5,[new(FilterKind.LowShelf,89,2,.707),new(FilterKind.Peak,1002,-1,1.2),new(FilterKind.HighShelf,9000,3,.9)]);
Expect(window.ReviewPresetImport(EditorPreset.Validate(paramImport),window.EqDraftRevision),"Parametric preset review accepted");
Click("EQNav");Capture("AudioSnap-Parametric-Preset-Review-Fixture");Click("ApplyImportedEq");
Expect(window.CurrentEq().Name=="Voice"&&window.CurrentEq().Bands.SequenceEqual(paramImport.Bands),"Parametric JSON retains precise Q/frequencies/gains");
Capture("AudioSnap-Preset-Applied-Fixture");
Click("GraphicMode");
Expect(window.CurrentEq().Name==namedDraft.Name&&window.CurrentEq().Bands.SequenceEqual(namedDraft.Bands),"Inactive graphic name and bands survived parametric import; preamp is shared by design");

window.Close();Pump();

using var wav=new MemoryStream();
using(var w=new BinaryWriter(wav,System.Text.Encoding.ASCII,true))
{
    w.Write("RIFF"u8);w.Write(44);w.Write("WAVEfmt "u8);w.Write(16);w.Write((short)1);w.Write((short)1);
    w.Write(48000);w.Write(96000);w.Write((short)2);w.Write((short)16);w.Write("data"u8);w.Write(8);
    w.Write((short)10000);w.Write((short)-12000);w.Write((short)8000);w.Write((short)-9000);
}
wav.Position=0;var unchanged=MainWindow.AnalyzeWav(wav,new("QA",9,[]),true);
wav.Position=0;var amplified=MainWindow.AnalyzeWav(wav,new("QA",9,[]));
Expect(unchanged.Rate==48000&&unchanged.Channels==1&&unchanged.Before==unchanged.After&&unchanged.Clip==0,"Selected WAV bypass analysis is dry only");
Expect(amplified.After>amplified.Before&&amplified.Clip>0,"WAV offline analysis uses actual DSP and measures pre-clamp clipping");

void Until(Func<bool> condition)
{
    for(var i=0;i<100&&!condition();i++){Thread.Sleep(5);Pump();}
    Expect(condition(),"Timed headless async fixture result");
}
var temp=Path.Combine(Path.GetTempPath(),"audiosnap-export-check-"+Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(temp);var dest=Path.Combine(temp,"fixture.json");
try
{
    MainWindow.SavePresetNew(dest,new("Offline",0,[]));
    var exact=File.ReadAllBytes(dest);
    using(var exported=File.OpenRead(dest))Expect(PresetJson.Read(exported).Name=="Offline","Export uses validated portable preset format");
    var exactNamed=GraphicEq.Create("File import",new double[10],-3);var namedFile=Path.Combine(temp,"named.json");
    MainWindow.SavePresetNew(namedFile,exactNamed);var loaded=MainWindow.ReadEditorPreset(namedFile);
    Expect(loaded.Preset.Name==exactNamed.Name&&loaded.Preset.Bands.SequenceEqual(exactNamed.Bands)&&loaded.Preset.PreampDb==exactNamed.PreampDb,"Actual named JSON export helper and exact import helper roundtrip");
    try{MainWindow.ReadEditorPreset(dest);throw new Exception("Unsupported shape accepted");}catch(InvalidDataException){}
    Expect(File.ReadAllBytes(dest).SequenceEqual(exact),"Unsupported preset file stays untouched");
    File.Delete(namedFile);

    try {MainWindow.SavePresetNew(dest,new("Overwrite",0,[]));throw new Exception("Existing file was overwritten");}
    catch(IOException){}
    Expect(File.ReadAllBytes(dest).SequenceEqual(exact)&&Directory.EnumerateFiles(temp).Count()==1,"Existing EQ export preserved; no staging leftover");
    var source=Path.Combine(temp,"input.wav");var audition=Path.Combine(temp,"ab.wav");
    File.WriteAllBytes(source,wav.ToArray());
    var original=File.ReadAllBytes(source);
    try
    {
        var result=MainWindow.SaveAuditionNew(source,audition,new("QA",9,[]));
        var produced=File.ReadAllBytes(audition);
        using(var r=WavReader.Open(File.OpenRead(audition)))Expect(r.Channels==1&&r.FrameCount==result.ExcerptFrames*2+result.GapFrames,"Actual file helper produces readable mono A/B");
        try{MainWindow.SaveAuditionNew(source,audition,new("Overwrite",0,[]));throw new Exception("Audition overwrite accepted");}catch(IOException){}
        Expect(File.ReadAllBytes(audition).SequenceEqual(produced)&&File.ReadAllBytes(source).SequenceEqual(original)&&Directory.EnumerateFiles(temp).Count()==3,"A/B file helper preserves source and existing targets; no staging residue");
        var bad=Path.Combine(temp,"bad.wav");File.WriteAllBytes(bad,[0,1,2]);var failed=Path.Combine(temp,"failed.wav");
        try{MainWindow.SaveAuditionNew(bad,failed,new("QA",0,[]));throw new Exception("Invalid source exported");}catch(InvalidDataException){}
        Expect(!File.Exists(failed)&&Directory.EnumerateFiles(temp).Count()==4,"Invalid WAV leaves no output or staging residue");File.Delete(bad);
        using var canceled=new CancellationTokenSource();canceled.Cancel();
        try{MainWindow.SaveAuditionNew(source,failed,new("QA",0,[]),canceled.Token);throw new Exception("Canceled source exported");}catch(OperationCanceledException){}
        Expect(!File.Exists(failed)&&Directory.EnumerateFiles(temp).Count()==3,"Canceled file helper leaves no output or staging residue");
        try{MainWindow.SaveAuditionNew(source,source,new("QA",0,[]));throw new Exception("Same-path source overwritten");}catch(IOException){}
        Expect(File.ReadAllBytes(source).SequenceEqual(original),"Same-path audition export preserves the input");
    }
    finally{File.Delete(source);File.Delete(audition);}
}
finally{File.Delete(dest);Directory.Delete(temp);}
var fixtureRoot = Path.Combine(Path.GetTempPath(), "audiosnap-profile-" + Guid.NewGuid().ToString("N"));
var profile = Appearance.ProfileUnder(fixtureRoot);
var runtime = Path.Combine(fixtureRoot, "Degenerate Apps", "AudioSnap");
Expect(profile == Path.Combine(fixtureRoot, "Degenerate Apps", "AudioSnap Data", "appearance.json") &&
    !profile!.StartsWith(runtime + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
    Appearance.ProfileUnder("relative") is null, "Normal portable and installed launches share a sibling data path");
try
{
    Expect(Appearance.TrySave(profile, Appearance.Defaults) && Appearance.Read(profile).State == Appearance.Defaults &&
        !Directory.Exists(runtime), "Appearance saves separately without creating the install directory");
}
finally { if (Directory.Exists(fixtureRoot)) Directory.Delete(fixtureRoot, true); }
Console.WriteLine($"PASS {checks} headless AudioSnap checks; no audio endpoint, playback, registry or network access.");

internal sealed class NativeFixture:IAudioBackend
{
    private int reads;
    public int Reads=>reads;
    public int Writes {get;private set;}
    public bool Disconnect;
    public bool CanWriteLevels=>false;
    public AudioSnapshot ReadSnapshot()
    {
        Interlocked.Increment(ref reads);
        return new([new("opaque-out","Real-shape fixture",AudioDirection.Playback,!Disconnect,39,false),
            new("opaque-in","Fixture mic",AudioDirection.Microphone,true,52,true)],
            [new(AudioDirection.Playback,AudioRole.Multimedia,"opaque-out"),new(AudioDirection.Microphone,AudioRole.Communications,"opaque-in")]);
    }
    public WriteResult CompareAndWrite(AudioEndpoint expected,AudioEndpoint desired)
    {Writes++;throw new InvalidOperationException("Read-only fixture cannot write");}
}
