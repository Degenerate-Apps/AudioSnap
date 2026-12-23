using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia.Media;
using Avalonia.Platform;

namespace AudioSnap.App;

internal sealed record AppearanceState(string Theme = "AudioSnap", string Mode = "Theme default",
    string Font = "Inter", bool Artwork = true);
internal sealed record AppearanceTheme(string Name, string Accent, string[] Dark, string[] Light,
    bool PrefersLight, string? Background);
internal sealed record AppearanceData(AppearanceTheme[] Themes, string[] BundledFonts, string[] WindowsFonts, string[] Roles);
internal static class Appearance
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, MaxDepth = 8
    };
    private const string Asset = "avares://AudioSnap/Assets/Appearance/";
    private static AppearanceData LoadCatalog()
    {
        using var asset = AssetLoader.Open(new Uri(Asset + "Catalog.json"));
        return JsonSerializer.Deserialize<AppearanceData>(asset, Json) ?? throw new InvalidDataException("Missing theme catalog.");
    }
    internal static readonly AppearanceState Defaults = new();
    private static readonly AppearanceData Data = LoadCatalog();
    private static AppearanceTheme OriginalTheme => new("AudioSnap", "#F1BC66",
        ["#111316","#181B20","#1D2127","#242931","#F2F3F2","#AFB6C1","#393F47","#303740","#303740","#393F47","#393F47"],
        Data.Themes.Single(t => t.Name == "Light").Light, false, null);
    internal static IReadOnlyList<string> ThemeNames { get; } = Array.AsReadOnly(Data.Themes.Select(t=>t.Name).Prepend("AudioSnap").ToArray());
    internal static IReadOnlyList<string> FontNames { get; } = Array.AsReadOnly(Data.BundledFonts.Concat(Data.WindowsFonts).ToArray());
    internal static IReadOnlyList<string> Modes { get; } = Array.AsReadOnly<string>(["Theme default","System","Light","Dark"]);
    internal static AppearanceTheme Theme(AppearanceState p) => p.Theme == "AudioSnap" ? OriginalTheme : Data.Themes.Single(t=>t.Name==p.Theme);
    internal static bool IsLight(AppearanceState p, bool systemLight) => p.Mode switch
    { "Light"=>true, "Dark"=>false, "System"=>systemLight, _=>Theme(p).PrefersLight };
    internal static Uri ArtworkUri(string leaf) => new(Asset+"Backgrounds/"+leaf);
    internal static FontFamily Font(AppearanceState p) => Data.BundledFonts.Contains(p.Font)
        ? new FontFamily(Asset + "Fonts#" + p.Font + ", Segoe UI, sans-serif")
        : p.Font == "Windows system" ? FontFamily.Default : new FontFamily(p.Font + ", Segoe UI, sans-serif");
    private sealed record Stored(int Version, AppearanceState Appearance);
    internal static string? ProfilePath => ProfileUnder(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
    internal static string? ProfileUnder(string root) => Path.IsPathFullyQualified(root)
        ? Path.Combine(root, "Degenerate Apps", "AudioSnap Data", "appearance.json") : null;

    private static void CheckPlainStorage(string path)
    {
        if (!Path.IsPathFullyQualified(path) || Path.GetFullPath(path) != path ||
            path.StartsWith("//", StringComparison.Ordinal) || path.StartsWith(@"\\", StringComparison.Ordinal))
            throw new IOException("Expected a plain local appearance path.");
        var root = Path.GetPathRoot(path)!;
        var current = root;
        foreach (var piece in path[root.Length..].Split(Path.DirectorySeparatorChar))
        {
            current = Path.Combine(current, piece);
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Linked appearance paths are not used.");
            }
            catch (FileNotFoundException) { return; }
            catch (DirectoryNotFoundException) { return; }
        }
    }
    internal static bool Valid(AppearanceState? p) => p is not null && ThemeNames.Contains(p.Theme) &&
        Modes.Contains(p.Mode) && FontNames.Contains(p.Font);
    internal static (AppearanceState State, string? Warning) Read(string? path)
    {
        if (path is null) return (Defaults,null);
        try
        {
            CheckPlainStorage(path);
            using var file = File.OpenRead(path);
            byte[] buffer = new byte[4097];
            int length = file.ReadAtLeast(buffer,buffer.Length,false);
            if(length>4096) throw new InvalidDataException();
            var stored = JsonSerializer.Deserialize<Stored>(buffer.AsSpan(0,length), Json);
            if(stored?.Version!=1 || !Valid(stored.Appearance)) throw new InvalidDataException();
            return (stored.Appearance,null);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return (Defaults,null); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        { return (Defaults,"Saved appearance couldn't be read. It was left untouched; saving will require restoring or moving that file first."); }
    }
    internal static bool TrySave(string? path, AppearanceState state)
    {
        if(path is null || !Valid(state) || Read(path).Warning is not null) return false;
        string folder = Path.GetDirectoryName(path)!;
        string scratch = Path.Combine(folder, $".appearance-{Guid.NewGuid():N}.tmp");
        bool owned=false;
        try
        {
            CheckPlainStorage(folder);
            Directory.CreateDirectory(folder);
            CheckPlainStorage(folder);
            using(var file = new FileStream(scratch, FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                owned=true;
                JsonSerializer.Serialize(file,new Stored(1,state),Json);
                file.Flush(flushToDisk:true);
            }
            CheckPlainStorage(path);
            File.Move(scratch,path,true);
            owned=false;
            return true;
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) { return false; }
        finally{if(owned)try{CheckPlainStorage(scratch);File.Delete(scratch);}catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){}}
    }
    internal static Color Readable(Color source,Color background)
    {
        if(Contrast(source,background)>=4.5)return source;
        var best=Contrast(Colors.Black,background)>Contrast(Colors.White,background)?Colors.Black:Colors.White;
        for(int step=1;step<20;step++)
        {
            double mix=step*.05;
            byte Blend(byte a,byte b)=>(byte)Math.Round(a*(1-mix)+b*mix);
            var candidate=Color.FromRgb(Blend(source.R,best.R),Blend(source.G,best.G),Blend(source.B,best.B));
            if(Contrast(candidate,background)>=4.5)return candidate;
        }
        return best;
    }
    internal static double Contrast(Color a,Color b)
    {
        static double L(Color c)
        {
            static double Channel(byte value) { double n=value/255d; return n<=.04045?n/12.92:Math.Pow((n+.055)/1.055,2.4); }
            return .2126*Channel(c.R)+.7152*Channel(c.G)+.0722*Channel(c.B);
        }
        double x=L(a),y=L(b);
        return (Math.Max(x,y)+.05)/(Math.Min(x,y)+.05);
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct HighContrast { public uint Size; public uint Flags; public IntPtr Scheme; }
    [DllImport("user32.dll", SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfoW(uint action,uint size,ref HighContrast value,uint flags);
    [DllImport("user32.dll")] private static extern uint GetSysColor(int index);
    internal static bool WindowsContrast()
    {
        if(!OperatingSystem.IsWindows())return false;
        var hc = new HighContrast{Size=(uint)Marshal.SizeOf<HighContrast>()};
        return SystemParametersInfoW(0x42,hc.Size,ref hc,0) && (hc.Flags&1)!=0;
    }
    internal static Color WindowsColor(int index,Color fallback)
    {
        if(!OperatingSystem.IsWindows())return fallback;
        uint c=GetSysColor(index);
        return Color.FromRgb((byte)c,(byte)(c>>8),(byte)(c>>16));
    }
}
