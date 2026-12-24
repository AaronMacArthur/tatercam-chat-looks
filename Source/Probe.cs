using System.Windows;
using System.Windows.Controls;
namespace ChatLooks;
internal static class Probe
{
    internal static int Run(string? handle)
    {
        var app=new Application();
        var host=new Grid();
        var w=new Window { Content=host,Width=420,Height=640,Left=-3000,Top=-3000,ShowInTaskbar=false,ShowActivated=false };
        w.Loaded+=async (_,_)=>{
            try
            {
                await Fixtures.CoreAsync();
                await Fixtures.RunReaderAsync(host, handle);
                app.Shutdown(0);
            } catch(Exception ex) {Console.Error.WriteLine(ex.ToString());app.Shutdown(1);}
        };
        return app.Run(w);
    }
    [STAThread] static int Main(string[] args)
    {
        if(args is ["--test"])return Run(null);
        if(args is ["--read-check",var channel])return Run(channel);
        int port=0;
        bool fixture=args is ["--mock-server",var p] && int.TryParse(p,out port) && port>1024 && port<=65535 && port!=5179;
        bool render=args is ["--snapshot"] || fixture;
        if(!render && args.Length>0)return 1;
        using var mutex=new Mutex(true,render?"TaterCamChatLooksPreview":"TaterCamChatLooksLocal",out bool first);
        if(!first){
            MessageBox.Show("Chat Looks is already running. Open it from the taskbar.","TaterCam Chat Looks");
            return 0;
        }
        var app=new Application();
        var window=new MainWindow();
        if(render) {
            window.ShowInTaskbar=false; window.ShowActivated=false;window.WindowStartupLocation=WindowStartupLocation.Manual;
            window.Left=-3000;window.Top=0;
            window.Loaded+=async (_,_)=>{
                try {
                    if(fixture) {
                        Fixtures.Verify(await CheckServer(port)==0);
                        await window.ExerciseAsync(port);
                    } else {
                        await window.SnapshotsAsync();
                    }
                    app.Shutdown();
                }catch(Exception ex){Console.Error.WriteLine(ex.ToString());app.Shutdown(1);}
            };
        }else window.Loaded+=async (_,_)=>await window.StartAsync();
        return app.Run(window);
    }

    internal sealed class TestRoute(int port):System.Net.Http.DelegatingHandler(new System.Net.Http.SocketsHttpHandler{AllowAutoRedirect=false,UseProxy=false})
    {
        protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage request,CancellationToken ct)
        {
            request.RequestUri=new UriBuilder(request.RequestUri!){Port=port}.Uri;
            return base.SendAsync(request,ct);
        }
    }
    static async Task<int> CheckServer(int port)
    {
        using var test=new TaterClient("ABCD-EF12-3456",new TestRoute(port));
        var state=await test.StatusAsync(default);
        Fixtures.Verify(!test.Legacy && state.Looks.Count==3 && state.Looks[0].Id=="look-one" && state.Looks[2].Id=="busy");
        await test.ApplyAsync("look-two",default);
        Fixtures.Verify((await test.StatusAsync(default)).ActiveId=="look-two");
        try { await test.ApplyAsync("busy",default);return 2; }
        catch(TaterException e) when(e.Message.Contains("busy")){}
        Console.WriteLine("PASS v1 HTTP list, apply, read back, busy response.");
        return 0;
    }
}
