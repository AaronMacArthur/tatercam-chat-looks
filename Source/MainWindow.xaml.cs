using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;

namespace ChatLooks;

public partial class MainWindow : Window
{
    private Preferences prefs = new();
    private readonly Commands gate=new();
    private readonly CancellationTokenSource lifetime=new();
    private CancellationTokenSource? reader;
    private TaterClient? client;
    private bool connected, applying, syncing, ready, preview, saveError;
    private string? activeId;
    private int? mockPort;
    private static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    private static readonly Brush Green = new SolidColorBrush(Color.FromRgb(101,216,159));
    private static readonly Brush Gray = new SolidColorBrush(Color.FromRgb(146,154,164));
    private static readonly Brush Amber = new SolidColorBrush(Color.FromRgb(246,190,106));

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd,int key,ref int value,int size);

    public MainWindow()
    {
        InitializeComponent();

        SourceInitialized+=(_,_)=>{int value=1; DwmSetWindowAttribute(new WindowInteropHelper(this).Handle,20,ref value,sizeof(int));};
        Closed+=(_,_)=>{
            lifetime.Cancel(); StopReader(); CancelLiveCheck(); client?.Dispose();
        };
    }

    private void Tell(string message,bool warn=false)
    {
        Note.Text=message;
        Note.Foreground=warn ? Amber : (Brush)FindResource("Muted");
    }
    private bool Save()
    {
        if(preview || mockPort!=null)return true;
        try {prefs.Save(Preferences.FileName);saveError=false;return true;}
        catch {
            prefs.Listen=false;saveError=true;StopReader();
            Tell("Couldn’t save the settings. Check your Windows user folder.",true);
            return false;
        }
    }

    private enum Page { Pair, Channel, Commands, Edit }
    private Page page=Page.Pair;
    private Entry? editing;
    private ChannelInfo? candidate;
    private CancellationTokenSource? lookup;
    private static Visibility ShowIf(bool yes)=>yes?Visibility.Visible:Visibility.Collapsed;
    private static string ChannelLabel(ChannelInfo c) => string.IsNullOrWhiteSpace(c.Handle) ? c.Name : c.Handle;

    private void Navigate(Page next)
    {
        if(next!=Page.Commands && (prefs.Listen || reader!=null)){
            prefs.Listen=false;StopReader();Save();
        }
        if(next!=Page.Commands)CancelLiveCheck();
        CancelChoices();
        lookup?.Cancel();
        lookup=null;
        if(next!=Page.Edit)editing=null;
        page=next;
        PairView.Visibility=ShowIf(page==Page.Pair);
        ChannelView.Visibility=ShowIf(page==Page.Channel);
        Library.Visibility=ShowIf(page==Page.Commands);
        Editor.Visibility=ShowIf(page==Page.Edit);
        PairLink.Visibility=ShowIf(page==Page.Commands || (page==Page.Channel && prefs.Channel==null));
        PairTitle.Text=client!=null?"Change TaterCam pairing":"Connect TaterCam";
        PairCancel.Visibility=Forget.Visibility=ShowIf(client!=null);
        PairButton.IsDefault=page==Page.Pair;
        SaveButton.IsDefault=page==Page.Edit;
        Step.Visibility=ShowIf(page==Page.Pair || (page==Page.Channel && prefs.Channel!=null));
        Step.Text=client==null?"Step 1 of 2":"Commands off";
        ChannelTitle.Text=prefs.Channel==null?"Choose a YouTube chat":"Change YouTube chat";
        ChannelBack.Content=prefs.Channel==null?"Back to pairing":"Cancel";
        if(page==Page.Channel){
            ChannelInput.Text="";ChannelInput.IsEnabled=true;
            ResetSearch();
            if(prefs.Channel==null){
                PairLink.Visibility=Visibility.Collapsed;
                Step.Visibility=Visibility.Visible;
                Step.Text="Step 2 of 2";
            }
        } else {FindButton.IsDefault=UseButton.IsDefault=false;}
        if(WindowState==WindowState.Normal){
            Height=Math.Max(MinHeight, Math.Min(page==Page.Commands?690:494,SystemParameters.WorkArea.Height-18));
            Top=Math.Max(SystemParameters.WorkArea.Top+6,Math.Min(Top,SystemParameters.WorkArea.Bottom-Height-8));
        }
        if(page==Page.Pair) { Code.Clear();Code.Focus(); }
        if(page==Page.Channel){ChannelView.ScrollToTop();ChannelInput.Focus();}
        if(page==Page.Commands)Draw();
        UpdateButtons();
    }

    private void Back(object sender,RoutedEventArgs e)
    {
        if(page==Page.Channel && prefs.Channel==null){Navigate(Page.Pair); Tell("Use your existing pairing or paste a new code.");return;}
        Navigate(client==null?Page.Pair:prefs.Channel==null?Page.Channel:Page.Commands);
        Tell(page==Page.Commands?"Your saved commands are ready to edit.":"Enter your channel link or @handle.");
    }

    private void ChangePair(object sender,RoutedEventArgs e)
    {
        if(applying)return;
        Navigate(Page.Pair);Tell("Copy a new pairing code from TaterCam. Your YouTube channel stays the same.");
    }

    private void PasteCode(object sender,RoutedEventArgs e)
    {
        try {
            if(TaterClient.Normalize(Clipboard.GetText()) is not string code){Tell("In TaterCam, click Copy code first.",true);return;}
            Code.Password=code;PairButton.Focus();Tell("Code pasted. Select Connect TaterCam.");
        }catch{Tell("Paste the code with Ctrl+V.",true);}
    }

    public async Task StartAsync()
    {
        try {
            prefs=Preferences.Read(Preferences.FileName);
            if(!string.IsNullOrEmpty(prefs.Code))client=new TaterClient(prefs.Code);
        } catch { prefs=new();Tell("Pair again to restore this connection.",true); }
        Navigate(client==null?Page.Pair:prefs.Channel==null?Page.Channel:Page.Commands);
        if(client!=null)Tell(prefs.Channel==null?"You can choose your channel even when you’re offline.":"Looking for TaterCam…");
        while(!lifetime.IsCancellationRequested)
        {
            if(page==Page.Commands && client!=null && !syncing)await RefreshAsync();
            try {await Task.Delay(8000,lifetime.Token);}
            catch(OperationCanceledException){return;}
        }
    }

    private async void Pair(object sender,RoutedEventArgs e)
    {
        if(syncing || page!=Page.Pair)return;
        if(TaterClient.Normalize(Code.Password) is not string code){
            Tell("Paste the pairing code from TaterCam.",true);Code.Focus();return;
        }
        syncing=true;PairButton.IsEnabled=PairCancel.IsEnabled=Forget.IsEnabled=false;
        Tell("Checking the code…");
        var attempt=new TaterClient(code, mockPort is int port ? new Probe.TestRoute(port) : null);
        try {
            var state=await attempt.StatusAsync(lifetime.Token);
            if(lifetime.IsCancellationRequested || page!=Page.Pair)return;
            client?.Dispose();
            prefs.Code=code;prefs.Listen=false;Code.Clear();
            client=attempt;
            Update(state,true);
            Navigate(prefs.Channel==null?Page.Channel:Page.Commands);
            if(Save())Tell(prefs.Channel==null?"TaterCam connected. You can choose your channel even when you’re offline.":"TaterCam connected. Check your commands before listening.");
        }catch(TaterException err){Tell(err.Message,true);}
        catch(OperationCanceledException){}
        finally {if(attempt!=client)attempt.Dispose();syncing=false;PairButton.IsEnabled=PairCancel.IsEnabled=Forget.IsEnabled=true;}
    }

    private void ChangeChannel(object sender,RoutedEventArgs e)
    {
        if(applying)return;
        Navigate(Page.Channel);Tell("Commands are off. Your saved commands will stay the same.");
        if(prefs.Channel!=null)_=LoadChoicesAsync(prefs.Channel);
    }

    private void ResetSearch()
    {
        candidate=null;MatchPanel.Visibility=Visibility.Collapsed;
        CancelChoices();ChoicePanel.Visibility=Visibility.Collapsed;ChoiceList.IsEnabled=true;ChoiceList.Children.Clear();
        FindButton.Content="Find chat";FindButton.IsEnabled=true;
        UseButton.IsDefault=false;FindButton.IsDefault=page==Page.Channel;
        Placeholder.Visibility=ShowIf(ChannelInput.Text.Length==0);
    }
    private void ChannelTyping(object sender,TextChangedEventArgs e)
    {
        if(!IsLoaded || page!=Page.Channel)return;
        lookup?.Cancel();lookup=null;ResetSearch();
        Tell("Use the link from the video where viewers are chatting.");
    }
    private async void FindChannel(object sender,RoutedEventArgs e)
    {
        if(page!=Page.Channel || lookup!=null)return;
        var input=ChannelInput.Text.Trim();
        if(input.Length==0){Tell("Enter a YouTube link or @handle first.",true);ChannelInput.Focus();return;}
        ResetSearch();
        FindButton.Content="Checking…";FindButton.IsEnabled=false;
        using var check=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        lookup=check;
        try {
            var match=mockPort==null?await Discovery.ResolveAsync(input,check.Token):TestChannel(input);
            if(check.IsCancellationRequested || check!=lookup || page!=Page.Channel)return;
            if(match.VideoId==null && await LoadChoicesAsync(match))return;
            if(check.IsCancellationRequested || check!=lookup || page!=Page.Channel)return;
            ShowCandidate(match);
        } catch(OperationCanceledException) when(check.IsCancellationRequested){}
        catch(Exception error) {
            if(check==lookup)Tell(error is IOException or InvalidDataException or ArgumentException or TimeoutException ? error.Message :
                "Couldn’t find that YouTube channel. Check your @handle or link.",true);
        }
        finally{ if(check==lookup){lookup=null;FindButton.Content="Find chat"; FindButton.IsEnabled=true;} }
    }
    private async void UseChannel(object sender,RoutedEventArgs e)
    {
        if(page!=Page.Channel || candidate==null || (client==null && !preview))return;
        prefs.Channel=candidate;prefs.Listen=false;
        if(!Save())return;
        Navigate(Page.Commands);
        Tell("Your channel and commands are saved automatically.");
        if(!preview)await RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        var current=client;
        if(syncing || current==null || applying)return;
        syncing=true;
        try {
            var state=await current.StatusAsync(lifetime.Token);
            if(current==client && !lifetime.IsCancellationRequested)Update(state);
        }
        catch(TaterException error) { if(current==client)Lost(error); }
        catch(OperationCanceledException){}
        catch(ObjectDisposedException){}
        finally {syncing=false;}
    }

    private void Lost(TaterException error)
    {
        connected=false;
        if(error.PairingError){
            client?.Dispose();client=null; prefs.Code="";prefs.Listen=false;Save();Navigate(Page.Pair);
        }
        StopReader();UpdateButtons();Tell(error.Message,true);
    }

    private void Update(TaterState state,bool first=false)
    {
        bool recovering=!connected;
        connected=true;
        bool changed=!state.Looks.SequenceEqual(prefs.Mappings.Select(m=>new Look(m.Id,m.Name)));
        // The local API also returns an empty list during Studio startup.
        // Leave saved permissions intact until the catalog is populated.
        if(changed && state.Looks.Count>0){
            prefs.Refresh(state.Looks);
            if(prefs.Error()!=null)prefs.Listen=false;
            Save();
        }
        bool wasReady=ready;
        ready=state.Looks.Count>0;
        if(!ready || !prefs.Listen)StopReader();
        if(changed || first || recovering || wasReady!=ready || state.ActiveId!=activeId){
            activeId=state.ActiveId;
            if(page==Page.Commands)Draw();
        }
        if(page==Page.Commands && recovering && !first && !saveError)Tell(prefs.Listen?"Waiting for a new chat command.":"Connected. You can edit your commands.");
        UpdateButtons(); EnsureReader();
    }

    private void Toggle(object sender,RoutedEventArgs e)
    {
        if(page!=Page.Commands || prefs.Channel==null)return;
        if(!prefs.Listen && (!connected || !ready || prefs.Error()!=null))return;
        prefs.Listen=!prefs.Listen;
        if(!prefs.Listen)StopReader();
        if(Save()) Tell(prefs.Listen?"Connecting to YouTube…":"Commands off. Viewers can’t switch Looks.");
        Draw(); EnsureReader();
    }

    private void NextDelay(object sender,RoutedEventArgs e)
    {
        prefs.Seconds=prefs.Seconds switch{5=>10,10=>15,15=>30,30=>60,_=>5};
        Save();UpdateButtons();
    }
    private async void Reload(object sender,RoutedEventArgs e)
    {
        if(!syncing && !applying){
            if(!listeningNow)StopReader();
            if(!prefs.Listen)nextLiveCheck=0;
            await RefreshAsync();
            if(connected && !prefs.Listen && !saveError)Tell("Look list refreshed.");
        }
    }
    private void Unpair(object sender,RoutedEventArgs e)
    {
        if(prefs.Listen || applying || client==null)return;
        if(MessageBox.Show(this,"Disconnect TaterCam and remove the saved channel and commands from Chat Looks?", "Unpair TaterCam",
            MessageBoxButton.OKCancel,MessageBoxImage.Question,MessageBoxResult.Cancel)!=MessageBoxResult.OK)return;
        client?.Dispose();client=null;connected=ready=false;
        StopReader();prefs=new Preferences();Save();Navigate(Page.Pair);
        if(!saveError)Tell("TaterCam disconnected.");
    }
    private void CopyCommands(object sender,RoutedEventArgs e)
    {
        try{
            Clipboard.SetText(string.Join("   ",prefs.Mappings.Where(m=>m.Enabled).Select(m=>m.Command)));
            Tell("Commands copied. Paste them into chat when you’re ready.");
        }catch{Tell("Clipboard is busy. Try again.",true);}
    }

    private async Task ApplyAsync(Entry target,bool chat)
    {
        var current=client;
        if(current==null || !connected || applying || !ready || preview)return;
        applying=true;UpdateButtons();
        gate.Cooldown(Now,prefs.Seconds);
        Tell("Applying "+target.Name+"…");
        try {
            await current.ApplyAsync(target.Id,lifetime.Token);
            activeId=target.Id;
            Tell((chat?target.Command+"   →   ":"")+"Applied "+target.Name+"   ·   "+DateTime.Now.ToString("t"));
            if(page==Page.Commands)Draw();
        }catch(TaterException error){
            if(error.PairingError)Lost(error);else Tell(error.Message,true);
        }catch(OperationCanceledException){}
        catch(ObjectDisposedException){}
        finally {applying=false;UpdateButtons();}
    }
}
