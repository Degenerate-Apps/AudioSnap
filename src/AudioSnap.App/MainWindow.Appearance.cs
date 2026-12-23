using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;

namespace AudioSnap.App;
public sealed partial class MainWindow
{
    private readonly Func<bool> highContrast;
    private readonly string? appearancePath;
    private AppearanceState savedAppearance, draftAppearance;
    private string? appearanceMessage;
    private TextBlock? appearanceStatus;
    private Button? saveAppearance, discardAppearance;
    private ScrollViewer pageScroll=null!;
    private readonly Border appearanceFooter=new();
    private readonly Image artImage=new(){Stretch=Stretch.UniformToFill,Opacity=1,IsHitTestVisible=false};
    private readonly Dictionary<string,Bitmap> artCache = new(StringComparer.Ordinal);
    private bool contrastOn;
    private void OnPlatformColors(object? sender, PlatformColorValues e) =>
        Avalonia.Threading.Dispatcher.UIThread.Post(ApplyAppearance);
    private static Color C(string hex)=>Color.Parse(hex);
    private void ApplyAppearance()
    {
        bool systemLight=Application.Current?.PlatformSettings?.GetColorValues().ThemeVariant==PlatformThemeVariant.Light;
        var theme=Appearance.Theme(draftAppearance);
        bool light=Appearance.IsLight(draftAppearance,systemLight);
        string[] p=light?theme.Light:theme.Dark;
        contrastOn=highContrast();
        if(contrastOn)
            light=Appearance.Contrast(Appearance.WindowsColor(5,Colors.Black),Colors.Black)>
                Appearance.Contrast(Appearance.WindowsColor(5,Colors.Black),Colors.White);
        RequestedThemeVariant=light?ThemeVariant.Light:ThemeVariant.Dark;
        CanvasColor.Color=C(p[0]);Rail.Color=C(p[1]);Surface.Color=C(p[2]);Field.Color=C(p[3]);
        Edge.Color=C(p[6]);Hover.Color=C(p[7]);Selection.Color=C(p[8]);
        AccentSurface.Color=C(theme.Accent);
        if(contrastOn)
        {
            CanvasColor.Color=Rail.Color=Surface.Color=Field.Color=Appearance.WindowsColor(5,Colors.Black);
            Ink.Color=Muted.Color=Gold.Color=Teal.Color=Warn.Color=Appearance.WindowsColor(8,Colors.White);
            AccentSurface.Color=Hover.Color=Selection.Color=Appearance.WindowsColor(13,Colors.Navy);
            AccentInk.Color=Appearance.WindowsColor(14,Colors.White);
            Edge.Color=Ink.Color;
        }
        else
        {
            // Check the actual darkest/lightest surface used for text, including photo scrim variation.
            Color Hardest(Color source,params Color[] bg)=>bg.OrderBy(x=>Appearance.Contrast(source,x)).First();
            static Color PhotoExtreme(Color canvas,byte extreme)
            {
                byte Mix(byte value)=>(byte)Math.Round(.89*value+.11*extreme);
                return Color.FromRgb(Mix(canvas.R),Mix(canvas.G),Mix(canvas.B));
            }
            Color[] surfaces=[CanvasColor.Color,Rail.Color,Surface.Color,Field.Color,
                PhotoExtreme(CanvasColor.Color,0),PhotoExtreme(CanvasColor.Color,255)];
            Color Fix(Color source)=>Appearance.Readable(source,Hardest(source,surfaces));
            Ink.Color=Fix(C(p[4]));Muted.Color=Fix(C(p[5]));Gold.Color=Fix(AccentSurface.Color);
            Teal.Color=Fix(C(light?"#176A55":"#83DAC5"));Warn.Color=Fix(C(light?"#9B371A":"#FFAE94"));
            AccentInk.Color=Appearance.Readable(CanvasColor.Color,AccentSurface.Color);
        }
        FontFamily=Appearance.Font(draftAppearance);
        // Standard Fluent controls inherit the same visual tokens, including transient menus and focus.
        Resources["SystemAccentColor"]=AccentSurface.Color;
        Resources["SystemControlFocusVisualPrimaryBrush"]=contrastOn?Ink:AccentSurface;
        Resources["TextControlForeground"]=Ink;
        Resources["TextControlBackground"]=Field;
        Resources["TextControlBorderBrush"]=Edge;
        Resources["ComboBoxForeground"]=Ink;
        Resources["ComboBoxBackground"]=Field;
        Resources["ComboBoxBorderBrush"]=Edge;
        Resources["ComboBoxDropDownBackground"]=Surface;
        Resources["ButtonBackgroundPointerOver"]=Hover;
        Resources["ButtonForegroundPointerOver"]=Ink;
        Resources["ButtonBorderBrushPointerOver"]=Edge;
        foreach(string suffix in new[]{"","PointerOver","Pressed"})
        {
            Resources["CheckBoxCheckBackgroundFillChecked"+suffix]=AccentSurface;
            Resources["CheckBoxCheckGlyphForegroundChecked"+suffix]=AccentInk;
            Resources["CheckBoxForegroundChecked"+suffix]=Ink;
        }
        Resources["ButtonBackgroundPressed"]=Selection;
        Resources["ButtonForegroundPressed"]=Ink;
        artImage.Source=null;
        if(!contrastOn && draftAppearance.Artwork && theme.Background is string leaf)
        {
            if(!artCache.TryGetValue(leaf,out var image))
            {
                using var stream=AssetLoader.Open(Appearance.ArtworkUri(leaf));
                artCache[leaf]=image=Bitmap.DecodeToWidth(stream,1280);
            }
            artImage.Source=image;
        }
        UpdateAppearanceFooter();
    }
    private void UpdateAppearanceFooter()
    {
        bool dirty=draftAppearance!=savedAppearance;
        if(saveAppearance is not null)saveAppearance.IsEnabled=dirty;
        if(discardAppearance is not null)discardAppearance.IsEnabled=dirty;
        if(appearanceStatus is not null)
            appearanceStatus.Text=(appearanceMessage??(dirty?"Previewing unsaved changes. Save to keep them.":"Changes preview immediately. Save to keep them."))+
            (contrastOn?" Windows Contrast Themes override colors and artwork.":"");
    }
    private Control BuildAppearanceFooter()
    {
        appearanceStatus=Status("AppearanceStatus","");
        saveAppearance=Button("SaveAppearance","Save appearance",()=>
        {
            if(Appearance.TrySave(appearancePath,draftAppearance))
            { savedAppearance=draftAppearance;appearanceMessage="Appearance saved."; }
            else appearanceMessage="Appearance couldn't be saved. Your preview is still active; the prior settings were not changed.";
            UpdateAppearanceFooter();
            if(saveAppearance?.IsEnabled==false)FocusControl("ThemePicker");
        },accent:true);
        discardAppearance=Button("DiscardAppearance","Discard changes",()=>
        {
            draftAppearance=savedAppearance;appearanceMessage=null;ApplyAppearance();Open("Appearance");FocusControl("ThemePicker");
        });
        appearanceFooter.Background=Surface;appearanceFooter.BorderBrush=Edge;
        appearanceFooter.BorderThickness=new Thickness(0,1,0,0);
        appearanceFooter.Padding=new Thickness(20,9);
        UpdateAppearanceFooter();
        return Stack(2,Wrap(saveAppearance,discardAppearance),appearanceStatus);
    }
    private void FocusControl(string name)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(()=>
            Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(pageHost)
                .OfType<Control>().FirstOrDefault(x=>x.Name==name)?.Focus());
    }
    private Control AppearancePage()
    {
        var page=Page("Appearance","Make AudioSnap your own.","Try a theme or font before saving. This changes only the way AudioSnap looks.");
        Control Picker(string name,string label,IReadOnlyList<string> items,string value,Func<AppearanceState,string,AppearanceState> change)
        {
            var combo = new ComboBox{Name=name,ItemsSource=items,SelectedItem=value,MaxDropDownHeight=280,
                HorizontalAlignment=HorizontalAlignment.Stretch};
            AutomationProperties.SetName(combo,label);
            combo.SelectionChanged+=(_,_)=>{if(combo.SelectedItem is string next){
                draftAppearance=change(draftAppearance,next);appearanceMessage=null;ApplyAppearance();
            }};
            return Stack(4,T(label,12,Ink,FontWeight.SemiBold),combo);
        }
        var art=new CheckBox{Name="ThemeArtwork",Content="Show bundled theme artwork",IsChecked=draftAppearance.Artwork};
        art.IsCheckedChanged+=(_,_)=>{draftAppearance=draftAppearance with {Artwork=art.IsChecked==true};appearanceMessage=null;ApplyAppearance();};
        page.Children.Add(Card(Stack(9,
            Picker("ThemeMode","Theme mode",Appearance.Modes,draftAppearance.Mode,(o,v)=>o with{Mode=v}),
            Picker("ThemePicker","Theme preset",Appearance.ThemeNames,draftAppearance.Theme,(o,v)=>o with{Theme=v}),
            Picker("FontPicker","Interface font",Appearance.FontNames,draftAppearance.Font,(o,v)=>o with{Font=v}),
            art,
            Button("ResetAppearance","Preview defaults",()=>
            {
                draftAppearance=Appearance.Defaults;appearanceMessage=null;ApplyAppearance();Open("Appearance");FocusControl("ResetAppearance");
            }))));
        var sample=Stack(6,T("Live preview",17,Ink,FontWeight.SemiBold),T("The sidebar, text and controls use this preview now.",12,Muted),
            Wrap(Pill("Preview status",Gold),new Border{Background=AccentSurface,CornerRadius=new CornerRadius(4),
                Padding=new Thickness(8,5),Child=T("Primary action",11,AccentInk,FontWeight.SemiBold)}));
        page.Children.Add(Card(sample));
        return page;
    }
    private Control SettingsPage()
    {
        var page=Page("Settings","Set up AudioSnap.","Appearance settings are separate from your Windows audio settings.");
        page.Children.Add(Card(Stack(9,T("Appearance",16,Ink,FontWeight.SemiBold),T("Preview and save themes, fonts and included artwork.",12,Muted),
            Button("OpenAppearance","Open Appearance",()=>{Open("Appearance");FocusControl("ThemePicker");}))));
        page.Children.Add(Card(Stack(7,T("Privacy & audio",16,Ink,FontWeight.SemiBold),
            T("Device inventory refreshes only when requested. AudioSnap does not listen to your microphone, start playback, or change default devices.",12,Muted))));
        return page;
    }
    private static string AppVersion => typeof(MainWindow).Assembly.GetName().Version?.ToString(3)??"Unknown";
    private Control HelpPage()
    {
        var page=Page("Help & About","Help with AudioSnap","AudioSnap "+AppVersion+" · Degenerate Apps");
        page.Children.Add(Card(Stack(8,T("What this build does",16,Ink,FontWeight.SemiBold),
            T("Devices shows Windows audio endpoints after you select Refresh devices. Scenes let you review proposed levels; this build cannot apply them to Windows.",12,Muted),
            T("EQ previews a response and analyzes a WAV offline. It does not play audio or apply system-wide EQ.",12,Muted))));
        page.Children.Add(Card(Stack(8,T("Appearance & accessibility",16,Ink,FontWeight.SemiBold),
            T("Use Tab and Space to navigate. Windows Contrast Themes override AudioSnap colors and artwork. Save appearance keeps your chosen theme and font.",12,Muted))));
        return page;
    }
}
