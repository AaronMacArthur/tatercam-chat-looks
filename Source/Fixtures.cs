using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows.Controls;

namespace ChatLooks;

internal static class Fixtures
{
    internal const string Page="""
      <!doctype html><meta charset="utf-8">
      <div id="live-chat-view-selector-sub-menu"><div id="menu"><a aria-selected="true">Live chat</a></div></div>
      <yt-live-chat-item-list-renderer><div id="items"></div></yt-live-chat-item-list-renderer>
      <script>
      function add(id,text,age=0) {
        const m=document.createElement("yt-live-chat-text-message-renderer");
        m.data={timestampUsec:String((Date.now()-age)*1000)};m.id=id;
        const body=document.createElement("span");body.id="message";body.textContent=text;
        m.appendChild(body);document.querySelector("#items").append(m);
      }
      add("a","!ghost");
      function postTestMessages(){
        add("b","try !ghost"); add("c","!ghost !extra"); add("d","!ghost",80000);
        add("e","!secret");add("f","");add("h","!ghost;dir");
        const f=document.getElementById("f");
        f.polymerController={data:f.data};delete f.data;
      }
      function finishTestMessages(){
        document.getElementById("f").querySelector("#message").textContent=" \u200b!GhOsT ";
        add("g","!pilot");
      }
      </script>
      """;

    internal static Preferences Sample() => new() {
        Code="0000-0000-0000", Listen=true,
        Mappings=[
            new(){Name="Ghost",Command="!ghost",Id="one",Enabled=true},
            new(){Name="Pilot",Command="!pilot",Id="two",Enabled=true},
            new(){Name="Personal",Command="!secret",Id="three",Enabled=false}]
    };
    public static void Verify(bool yes) { if (!yes) throw new InvalidDataException("Test failed."); }
    public static async Task CoreAsync()
    {
        Discovery.Test();
        LiveChoices.Test();
        await TaterTests.Run();
        var p=Sample();
        var c=new Commands();
        c.Arm(100000);
        Verify(c.Accept(new("1",100000,"!ghost"),p,102000,false)==null);
        Verify(c.Accept(new("2",100001,"!ghost"),p,102000,true)==null);
        Verify(c.Accept(new("2",100001,"!ghost"),p,102001,false)==null);
        Verify(c.Accept(new("3",100002,"!secret"),p,102001,false)==null);
        Verify(c.Accept(new("4",100002,"!ghost !pilot"),p,102001,false)==null);
        Verify(c.Accept(new("5",100002,"!GhoSt"),p,102001,false)?.Id=="one");
        Verify(c.Accept(new("6",101000,"!pilot"),p,103001,false)==null);
        Verify(c.Accept(new("7",116000,"!pilot"),p,116001,false)?.Id=="two");
        Verify(c.Accept(new("8",110000,"!ghost"),p,160000,false)==null);
        c.Disarm();
        Verify(c.Accept(new("9",160001,"!ghost"),p,160002,false)==null);
        p.Mappings[1].Command="!GHOST";
        Verify(p.Error()!=null);
        p.Refresh([new("one","Renamed"), new("four","Ghost")]);
        Verify(p.Mappings.All(x=>!x.Enabled) && p.Mappings[0].Command=="!renamed");
        var commands=new Preferences();
        commands.Refresh([new("1","Café Noir"),new("2","Cafe Noir"),new("3","??")]);
        Verify(commands.Mappings.Select(m=>m.Command).SequenceEqual(["!cafenoir","!cafenoir2","!look3"]));
        commands.Mappings[1].Enabled=true;
        commands.Refresh([new("2","Cafe Noir"),new("1","Café Noir")]);
        Verify(commands.Mappings[0].Enabled && commands.Mappings[0].Command=="!cafenoir2" && !commands.Mappings[1].Enabled);
        string file=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")+".bin");
        try {
            p.Save(file);
            Verify(Preferences.Read(file).Code==p.Code && !Encoding.UTF8.GetString(File.ReadAllBytes(file)).Contains(p.Code));
            Verify(!Preferences.Read(file).Listen);
            var current=Sample();
            current.Channel=new ChannelInfo("UC"+new string('A',22),"@Example","Example","abc_123-XYZ","Test stream");
            current.Save(file);
            var reloaded=Preferences.Read(file);
            Verify(reloaded.Listen && current.Channel==reloaded.Channel && reloaded.Mappings[1].Command=="!pilot");
        } finally { if(File.Exists(file))File.Delete(file); }
        const string url="https://www.youtube.com/live_chat?is_popout=1&v=abc-123_XYZ&hl=en";
        Verify(ChatReader.Allowed(url,"abc-123_XYZ") && !ChatReader.Allowed(url,"xyz-123_ABZ") &&
               !ChatReader.Allowed(url.Replace("youtube.com","youtube.com.example.com"),"abc-123_XYZ"));
        Console.WriteLine("PASS discovery, credentials, TaterCam API, command matching and time limits.");
    }

    private sealed class FakeBridge:HttpMessageHandler
    {
        internal int Writes;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken token)
        {
            Verify(req.RequestUri!.AbsolutePath=="/api/v1/looks/apply" && req.Method==HttpMethod.Post);
            using var json=JsonDocument.Parse(await req.Content!.ReadAsStringAsync(token));
            Verify(json.RootElement.GetProperty("lookId").GetString()=="one");
            Writes++;
            return new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent("{\"ok\":true}")};
        }
    }
    public static async Task RunReaderAsync(Grid host,string? handle)
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var reader=new ChatReader(host);
        var clock=new Commands();
        var p=Sample();
        var fake=new FakeBridge();
        using var bridge=new TaterClient(p.Code,fake);
        bool online=handle!=null;
        var channel=handle!=null ? await Discovery.ResolveAsync(handle,timeout.Token) : null;
        var video=channel!=null ? await Discovery.LiveVideoAsync(channel,timeout.Token) : "abc_123-XYZ";
        if(channel!=null)Console.WriteLine("Verified channel: "+channel.Handle);
        if(channel?.VideoId is {} pinned){
            Verify(video==pinned);
            Console.WriteLine("Verified exact live video: "+pinned);
        }
        if (video==null) {Console.WriteLine("Channel offline."); return;}
        int rounds=0;
        var targets=new List<Entry>();
        using var end=CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        try {
            await reader.WatchAsync(video,result=>{
                long now=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                if(++rounds==1) {
                    clock.Arm(now);
                    Console.WriteLine("Chat view: "+result.Mode+" / "+result.Count+" messages on load");
                    Verify(result.Batch.Length==0);
                }
                if(!online) foreach(var m in result.Batch)
                    if(clock.Accept(m,p,now,false) is {} target) targets.Add(target);
                if(rounds>=(online?8:4))end.Cancel();
            },end.Token,!online);
        } catch(OperationCanceledException) when(!timeout.IsCancellationRequested && end.IsCancellationRequested){}
        if(!online) {
            if(targets.Count!=1 || targets[0].Id!="one")
                throw new InvalidDataException("Expected only the delayed command. Received "+targets.Count+" targets.");
            await bridge.ApplyAsync(targets.Single().Id,timeout.Token);
            Verify(fake.Writes==1);
            Console.WriteLine("PASS mock chat to fake saved Look. Old, disabled and rapid commands ignored.");
        } else Console.WriteLine("PASS public chat reader, no real or simulated Look commands sent.");
    }
}
