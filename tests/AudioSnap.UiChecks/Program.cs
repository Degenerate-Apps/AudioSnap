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
Expect(Has("DSP MODEL")&&!Control<Button>("Audition").IsEnabled,"No real audition is available");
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
    try {MainWindow.SavePresetNew(dest,new("Overwrite",0,[]));throw new Exception("Existing file was overwritten");}
    catch(IOException){}
    Expect(File.ReadAllBytes(dest).SequenceEqual(exact)&&Directory.EnumerateFiles(temp).Count()==1,"Existing EQ export preserved; no staging leftover");
}
finally{File.Delete(dest);Directory.Delete(temp);}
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
