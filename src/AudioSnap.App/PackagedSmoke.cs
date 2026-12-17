using System.Runtime.InteropServices;
using System.Text.Json;
using AudioSnap.Dsp;

namespace AudioSnap.App;

internal static class PackagedSmoke
{
    internal static int Run(string[] args)
    {
        if(args is not ["--smoke-test","--report",var report] ||
           Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
           Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
           Environment.GetEnvironmentVariable("GITHUB_REPOSITORY")!="Degenerate-Apps/AudioSnap" ||
           !OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture!=Architecture.X64)
            return 2;
        try
        {
            var root=Environment.GetEnvironmentVariable("RUNNER_TEMP");
            if(string.IsNullOrWhiteSpace(root)||!Path.IsPathFullyQualified(root)||!Path.IsPathFullyQualified(report))
                return 2;
            var full=Path.GetFullPath(report);
            var temp=Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            // Exactly one new file in the hosted temp root (not device paths, ADS, or links).
            var name=Path.GetFileName(full);
            if(name.Length is <6 or >160||!name.EndsWith(".json",StringComparison.OrdinalIgnoreCase)||
               name.Any(c=>!char.IsAsciiLetterOrDigit(c)&&c is not '-' and not '_' and not '.')||
               !string.Equals(Path.GetDirectoryName(full),temp,StringComparison.OrdinalIgnoreCase)||
               (File.GetAttributes(temp)&FileAttributes.ReparsePoint)!=0||
               File.Exists(full)||Directory.Exists(full))
                return 2;
            var engine=new EqProcessor(new EqPreset("Smoke",0,[]),48000,1);
            var dry=new float[]{0.125f,-0.25f,0.5f};
            engine.Process(dry,bypass:true);
            if(!dry.SequenceEqual(new float[]{0.125f,-0.25f,0.5f}))return 3;
            using var stream=File.Open(full,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            JsonSerializer.Serialize(stream,new {schema=1,result="ok",runtime="win-x64",backend="synthetic",
                outputStarted=false,microphoneStarted=false,endpointEnumeration="not-run"});
            return 0;
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return 4; }
    }
}
