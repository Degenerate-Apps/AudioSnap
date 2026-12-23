using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using AudioSnap.Core;

namespace AudioSnap.App;

public sealed partial class MainWindow
{
    private readonly Func<Version,bool,CancellationToken,Task<UpdateCheck>> checkUpdates;
    private readonly Func<Uri,Task<bool>> openUpdateLink;
    private bool includePreviewUpdates, updateWindowClosed;
    private CancellationTokenSource? updateRequest;
    private UpdateCheck? latestUpdateCheck;
    private string? updateLinkFeedback;
    private Button? updateCheckButton, cancelUpdateCheckButton;
    private CheckBox? updatePreviewToggle;
    private TextBlock? updateCheckStatus, updateBrowserStatus;

    private Control UpdatesPage()
    {
        var page=Page("Updates","AudioSnap updates","These updates cover AudioSnap only, not audio drivers or Windows.");
        updateCheckStatus=Status("UpdateCheckStatus","");
        updateBrowserStatus=Status("UpdateBrowserStatus","");
        updatePreviewToggle=new CheckBox{Name="PreviewUpdates",Content="Include preview releases for this session",IsChecked=includePreviewUpdates};
        AutomationProperties.SetName(updatePreviewToggle,"Include preview releases for this session");
        updatePreviewToggle.IsCheckedChanged+=(_,_) =>
        {
            if(updateRequest is not null)return;
            includePreviewUpdates=updatePreviewToggle?.IsChecked==true;
            latestUpdateCheck=null;
            ShowUpdateState();
        };
        updateCheckButton=Button("CheckUpdates","Check for updates",async()=>await CheckForUpdatesAsync(),accent:true);
        cancelUpdateCheckButton=Button("CancelUpdateCheck","Cancel check",()=>{updateRequest?.Cancel();ShowUpdateState();});
        page.Children.Add(Card(Stack(8,T("Current version "+AppVersion,16,Ink,FontWeight.SemiBold),
            T("Checking contacts GitHub for release information. It does not download an installer, open a webpage, or change your files.",12,Muted),
            updatePreviewToggle,
            T("Stable releases are used by default. Preview builds may be less reliable.",12,Muted),
            Wrap(updateCheckButton,cancelUpdateCheckButton),updateCheckStatus)));
        page.Children.Add(Card(Stack(8,T("Manual installation",16,Ink,FontWeight.SemiBold),
            T("Open official releases in your browser. Download and install the package you need yourself; AudioSnap does not install updates.",12,Muted),
            T(AudioSnapUpdates.ManualTrustNote,12,Muted),
            Wrap(Button("OpenOfficialReleases","Open official releases",async()=>await OpenUpdateLinkAsync(AudioSnapUpdates.OfficialReleases)),
                Button("OpenProvenance","Build verification guide",async()=>await OpenUpdateLinkAsync(AudioSnapUpdates.ProvenanceHelp))),
            updateBrowserStatus)));
        ShowUpdateState();
        return page;
    }

    private void ShowUpdateState()
    {
        if(updateWindowClosed||currentPage!="Updates")return;
        bool running=updateRequest is not null;
        if(updateCheckButton is not null)updateCheckButton.IsEnabled=!running;
        if(cancelUpdateCheckButton is not null)cancelUpdateCheckButton.IsEnabled=running&&!updateRequest!.IsCancellationRequested;
        if(updatePreviewToggle is not null)updatePreviewToggle.IsEnabled=!running;
        if(updateCheckStatus is not null)
        {
            updateCheckStatus.Text=running
                ? updateRequest!.IsCancellationRequested ? "Canceling update check…" : "Checking GitHub for "+(includePreviewUpdates?"stable and preview":"stable")+" releases…"
                : latestUpdateCheck?.Message??(includePreviewUpdates?"Not checked yet. Preview releases are included.":"Not checked yet. Stable releases only.");
        }
        if(updateBrowserStatus is not null)updateBrowserStatus.Text=updateLinkFeedback??"";
    }

    private async Task CheckForUpdatesAsync()
    {
        if(updateRequest is not null||updateWindowClosed)return;
        using var request=new CancellationTokenSource();
        updateRequest=request;
        latestUpdateCheck=null;
        ShowUpdateState();
        try
        {
            var result=await checkUpdates(Version.Parse(AppVersion),includePreviewUpdates,request.Token);
            request.Token.ThrowIfCancellationRequested();
            latestUpdateCheck=result;
        }
        catch(OperationCanceledException) when(request.IsCancellationRequested)
        { latestUpdateCheck=new(UpdateState.Unavailable,"Update check canceled. No changes were made."); }
        catch(OperationCanceledException)
        { latestUpdateCheck=new(UpdateState.Unavailable,"The update check timed out. No changes were made."); }
        catch(Exception ex) when(ex is HttpRequestException or IOException or InvalidOperationException)
        { latestUpdateCheck=new(UpdateState.Unavailable,"The official AudioSnap release information could not be checked. No changes were made."); }
        finally { updateRequest=null;ShowUpdateState(); }
    }

    private static async Task<UpdateCheck> CheckOfficialUpdatesAsync(Version version,bool previews,CancellationToken cancellation)
    {
        using var updates=new AudioSnapUpdates();
        return await updates.CheckAsync(version,previews,cancellation).ConfigureAwait(false);
    }

    private async Task OpenUpdateLinkAsync(Uri destination)
    {
        if(updateWindowClosed||!(destination==AudioSnapUpdates.OfficialReleases||destination==AudioSnapUpdates.ProvenanceHelp))return;
        bool opened=false;
        try { opened=await openUpdateLink(destination); }
        catch(Exception ex) when(ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException) { }
        updateLinkFeedback=opened?"Opened in your browser.":"Could not open the browser. Visit "+destination.AbsoluteUri;
        ShowUpdateState();
    }
}
