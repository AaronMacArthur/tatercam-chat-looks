using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ChatLooks;

public partial class MainWindow
{
    private bool listeningNow;
    private long nextLiveCheck;
    private string? displayedChannel;
    private CancellationTokenSource? liveCheck;

    // The broadcast is independent of the listener. Idle checks read only the
    // selected public channel's live metadata, never its chat or viewer messages.
    private void ShowBroadcast(bool? live, bool checking=false)
    {
        StreamState.Text=checking?"Checking…":live switch { true=>"LIVE",false=>"Offline",null=>"Status unknown" };
        LiveBadge.Background=new SolidColorBrush(live==true?Color.FromRgb(174,39,56):Color.FromRgb(53,58,65));
        nextLiveCheck=Environment.TickCount64+(live.HasValue?120_000:60_000);
    }
    private void CancelLiveCheck()
    {
        var pending=liveCheck;
        liveCheck=null;
        pending?.Cancel();
        if(pending!=null)nextLiveCheck=0;
    }
    private void RefreshIndicators()
    {
        if(page!=Page.Commands || prefs.Channel is not {} channel || lifetime.IsCancellationRequested)return;
        string sourceKey=channel.Id+"/"+channel.VideoId;
        if(displayedChannel!=sourceKey) {
            CancelLiveCheck();
            displayedChannel=sourceKey;
            StreamLabel(channel,null);
            ShowBroadcast(null,true);
            nextLiveCheck=0;
        }
        if(prefs.Listen && reader!=null)return;
        if(!connected)Status("Waiting for TaterCam");
        else if(!ready)Status("Save a Look in TaterCam first");
        else if(prefs.Listen)Status("Connecting to chat…");
        else if(applying)Status("Commands off · Finishing Look change…");
        else if(!prefs.Mappings.Any(item=>item.Enabled))Status("No commands enabled");
        else if(prefs.Error()!=null)Status("Check your commands");
        else Status("Commands off · Click Start listening");
        if(prefs.Listen || liveCheck!=null || Environment.TickCount64<nextLiveCheck)return;
        if(preview || mockPort!=null){ShowBroadcast(true);return;}
        if(WindowState==WindowState.Minimized)return;
        liveCheck=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        _=CheckBroadcastAsync(channel,liveCheck);
    }
    private async Task CheckBroadcastAsync(ChannelInfo channel,CancellationTokenSource check)
    {
        try {
            var id=await Discovery.LiveVideoAsync(channel,check.Token);
            if(liveCheck==check && !check.IsCancellationRequested){StreamLabel(channel,id);ShowBroadcast(id!=null);}
        }catch(Exception){if(liveCheck==check && !check.IsCancellationRequested)ShowBroadcast(null);}
        finally {if(liveCheck==check)liveCheck=null;check.Dispose();}
    }
    private void Status(string message,bool live=false)
    {
        ChatStatus.Text=message;
        ChatDot.Fill=live?Green:prefs.Listen?Amber:Gray;
        listeningNow=live;
    }
    private void StopReader()
    {
        gate.Disarm();
        var old=reader;reader=null;old?.Cancel();
        listeningNow=false;
        RefreshIndicators();
    }
    private void EnsureReader()
    {
        if(preview || reader!=null || !prefs.Listen || lifetime.IsCancellationRequested || prefs.Channel==null || page!=Page.Commands)return;
        if(!ready || !connected || prefs.Error()!=null){StopReader();return;}
        CancelLiveCheck();
        reader=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        _=ListenAsync(reader);
    }
    private async Task ListenAsync(CancellationTokenSource run)
    {
        var ct=run.Token;
        var channel=prefs.Channel!;
        var source=new ChatReader(WebHost);
        try {
            while(!ct.IsCancellationRequested)
            {
                gate.Disarm();
                Status("Checking channel…");
                try {
                    var id=await DiscoverAsync(channel,ct);
                    ct.ThrowIfCancellationRequested();
                    if(id==null){
                        Status(channel.VideoId==null?"Waiting for a live stream":"That video is offline · Change chat");
                        await Task.Delay(TimeSpan.FromSeconds(60),ct);
                        continue;
                    }
                    if(channel.VideoId==null){
                        var choices=await ChoicesFor(channel,ct);
                        ct.ThrowIfCancellationRequested();
                        if(choices.Count>1 && reader==run){
                            Navigate(Page.Channel);
                            DisplayChoices(channel,choices);
                            return;
                        }
                    }
                    Status("Opening chat…");
                    using var session=CancellationTokenSource.CreateLinkedTokenSource(ct);
                    bool fresh=true;
                    var watch=source.WatchAsync(id, result=>{
                        if(run!=reader || ct.IsCancellationRequested || !connected || !prefs.Listen || !ready)return;
                        if(fresh){gate.Arm(Now); Tell("Listening on "+ChannelLabel(channel)+". Send a new command in the selected chat.");}
                        Status(result.Mode=="live"?"Listening for commands":"Listening for commands · Top chat",true);
                        if(!fresh)foreach(var line in result.Batch) {
                            var target=gate.Accept(line,prefs,Now,applying);
                            if(target!=null)_=ApplyAsync(target,true);
                        }
                        fresh=false;
                    },session.Token,mockPort!=null);
                    try {
                        while(!watch.IsCompleted){
                            if(await Task.WhenAny(watch,Task.Delay(TimeSpan.FromMinutes(2),ct))==watch)break;
                            ct.ThrowIfCancellationRequested();
                            if(await DiscoverAsync(channel,ct)!=id)break;
                        }
                    }
                    finally {
                        session.Cancel();
                        try {await watch;} catch(OperationCanceledException) when(session.IsCancellationRequested){}
                    }
                }
                catch(OperationCanceledException) when(ct.IsCancellationRequested){return;}
                catch(Microsoft.Web.WebView2.Core.WebView2RuntimeNotFoundException) {
                    if(run!=reader || ct.IsCancellationRequested)return;
                    prefs.Listen=false;gate.Disarm();Save();Draw();Status("Commands off · WebView2 required");
                    Tell("Install Microsoft Edge WebView2 Runtime, then reopen Chat Looks.",true);return;
                }
                catch(Exception ex) {
                    if(run!=reader || ct.IsCancellationRequested)return;
                    gate.Disarm();
                    Status("Can’t connect to chat · Retrying");
                    Tell(ex is IOException or TimeoutException or InvalidDataException ? ex.Message :
                        "The chat reader disconnected. Retrying automatically.",true);
                    await Task.Delay(TimeSpan.FromSeconds(45),ct);
                }
            }
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested){}
        finally { if(reader==run)reader=null; run.Dispose(); }
    }

    private async Task<string?> DiscoverAsync(ChannelInfo channel,CancellationToken token)
    {
        try {
            var id=mockPort==null?await Discovery.LiveVideoAsync(channel,token):channel.VideoId??"abc_123-XYZ";
            token.ThrowIfCancellationRequested();
            StreamLabel(channel,id);
            ShowBroadcast(id!=null);
            return id;
        }catch{if(!token.IsCancellationRequested)ShowBroadcast(null);throw;}
    }

    private bool simulateMultiple;
    private static List<LiveChoice> TestChoices() => [
        new("abc_123-XYZ","Morning show · Main stage"),
        new("def_456-YZA","Side stage · Community Q&A"),
        new("ghi_789-ZAB","Evening show · Creator lounge"),
        new("jkl_123-ABC","Behind the scenes · Workshop stream"),
        new("mno_456-DEF","Weekend hangout · Community spotlight"),
        new("pqr_789-GHI","Night shift · Live conversation")];
    private static ChannelInfo TestChannel(string value) => value=="@second"
        ? new("UC"+new string('B',22),"@second","Second channel")
        : new("UC"+new string('A',22),"@examplecreator","Example Creator");

    private static void Click(System.Windows.Controls.Button button)
    {
        Fixtures.Verify(button.IsEnabled);
        button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
    }
    private System.Windows.Controls.Button ActionButton(int row,int index)
    {
        var border=(System.Windows.Controls.Border)Rows.Children[row];
        return (System.Windows.Controls.Button)((System.Windows.Controls.Grid)border.Child).Children[index];
    }

    internal async Task ExerciseAsync(int port)
    {
        mockPort=port;
        Navigate(Page.Pair);
        Code.Password="ABCD-EF12-3456";
        Click(PairButton);
        for(int i=0;i<100 && !ready;i++)await Task.Delay(50);
        Fixtures.Verify(ready && page==Page.Channel && !prefs.Listen && prefs.Mappings.All(m=>!m.Enabled));
        ChannelInput.Text="@examplecreator";
        Click(FindButton);
        Fixtures.Verify(candidate!=null && prefs.Channel==null);
        Click(UseButton);
        for(int i=0;i<100 && syncing;i++)await Task.Delay(25);
        Fixtures.Verify(page==Page.Commands && !Listen.IsEnabled && StreamState.Text=="LIVE" && ChatStatus.Text=="No commands enabled");
        Click(ActionButton(0,4));
        Fixtures.Verify(StreamState.Text=="LIVE" && ChatStatus.Text.Contains("Click Start listening"));
        Fixtures.Verify(Listen.IsEnabled && prefs.Mappings[0].Id=="look-one" && prefs.Mappings[0].Command=="!cafenoir");
        Click(ActionButton(0,3));
        CommandInput.Text="ghost";
        Fixtures.Verify(Example.Text.Contains("!ghost") && Example.Text.Contains("Café Noir"));
        Click(SaveButton);
        Click(ActionButton(1,3));
        CommandInput.Text="!GHOST";
        Fixtures.Verify(!SaveButton.IsEnabled && CommandInput.Text=="GHOST" && Example.Text.Contains("Café Noir"));
        Click(SuggestButton);
        Fixtures.Verify(CommandInput.Text=="nightshift");
        Back(this,new RoutedEventArgs());
        simulateMultiple=true;
        Click(Listen);
        Fixtures.Verify(page==Page.Channel && !prefs.Listen && ChoiceList.Children.Count==6 && reader==null);
        Click((System.Windows.Controls.Button)ChoiceList.Children[3]);
        Fixtures.Verify(candidate?.VideoId=="jkl_123-ABC" && UseButton.Content.ToString()=="Use this stream");
        Click(UseButton);
        for(int i=0;i<100 && syncing;i++)await Task.Delay(25);
        Fixtures.Verify(prefs.Channel?.VideoId=="jkl_123-ABC" && StreamInfo.Text.Contains("jkl_123-ABC"));
        Console.WriteLine("PASS simultaneous broadcasts require explicit choice. Fourth stream confirmed and saved.");
        Click(Listen);
        simulateMultiple=false;
        WindowState=WindowState.Minimized;
        for(int i=0;i<150 && activeId!="look-one";i++)await Task.Delay(100);
        if(activeId!="look-one")throw new Exception("Background flow failed: "+Note.Text);
        Fixtures.Verify((await client!.StatusAsync(default)).ActiveId=="look-one" && listeningNow);
        Click(ChangeButton);
        Fixtures.Verify(!listeningNow && !prefs.Listen && reader==null && prefs.Channel?.Handle=="@examplecreator");
        ChannelInput.Text="@second";Click(FindButton);
        ChannelInput.Text="@third";Fixtures.Verify(candidate==null && MatchPanel.Visibility==Visibility.Collapsed);
        ChannelInput.Text="@second";Click(FindButton);Click(UseButton);
        for(int i=0;i<100 && syncing;i++)await Task.Delay(25);
        Fixtures.Verify(page==Page.Commands && prefs.Channel?.Handle=="@second" && !prefs.Listen && Listen.IsEnabled);
        Fixtures.Verify(prefs.Mappings[0].Command=="!ghost" && prefs.Mappings[0].Enabled);
        Click(Listen);
        Fixtures.Verify(reader!=null);
        var renamed=prefs.Mappings.Select(m=>new Look(m.Id,m.Name+" 2")).ToList();
        Update(new TaterState(renamed,null));
        Fixtures.Verify(reader==null && !prefs.Listen && !Listen.IsEnabled && ChatStatus.Text=="No commands enabled");
        Console.WriteLine("PASS live channel with commands off, enabled, listening, and stopped after a Look rename.");
        await Task.Delay(300);
        Console.WriteLine("PASS pairing, channel confirmation, auto command, edit preview, duplicate block, minimized chat to Look, switch channel and disarm.");
    }

    internal async Task SnapshotsAsync()
    {
        preview=true;
        Navigate(Page.Pair);
        await Capture("pair.png");
        prefs=Fixtures.Sample();prefs.Listen=false;connected=ready=true;activeId="one";
        prefs.Mappings.Add(new Entry{Id="four",Name="Night Shift",Command="!tv",Enabled=true});
        Navigate(Page.Channel);
        ChannelInput.Text="@examplecreator";
        candidate=TestChannel(ChannelInput.Text);
        MatchName.Text=candidate.Name;MatchHandle.Text=candidate.Handle;
        MatchPanel.Visibility=Visibility.Visible;
        Tell("Check that this is your channel, then select Use this channel.");
        await Capture("channel.png");
        ChannelInput.Text="";
        DisplayChoices(TestChannel("example"),TestChoices());
        await Capture("choices.png");
        ChoicePanel.Visibility=Visibility.Collapsed;
        ShowCandidate(TestChannel("example") with {VideoId="jkl_123-ABC", VideoTitle=TestChoices()[3].Title});
        UseChannel(this,new RoutedEventArgs());
        await Capture("library.png");
        foreach(var item in prefs.Mappings)item.Enabled=false;
        Draw();
        await Capture("first-look.png");
        prefs.Mappings[3].Enabled=true;
        OpenEditor(prefs.Mappings[3]);
        await Capture("editor.png");
    }

    private async Task Capture(string file)
    {
        await Task.Delay(260);
        UpdateLayout();
        var image=new RenderTargetBitmap((int)ActualWidth,(int)ActualHeight,96,96,PixelFormats.Pbgra32);
        var drawing=new DrawingVisual();
        using(var dc=drawing.RenderOpen()) {
            dc.DrawRectangle(Background,null,new Rect(0,0,ActualWidth,ActualHeight));
        }
        image.Render(drawing);
        image.Render((Visual)Content);
        var png=new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(image));
        using var stream=File.Create(file);
        png.Save(stream);
    }
}
