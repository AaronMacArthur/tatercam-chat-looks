using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Web.WebView2.Core;

namespace ChatLooks;

// A separate, signed-out chat popout. It has no pairing code, native objects,
// web-to-host messaging, or access to the user's normal browser profile.
internal sealed class ChatReader(Grid host)
{
    private static readonly string Script = ReadScript();
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    private static string ReadScript()
    {
        using var text = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("ChatLooks.Chat.js")!);
        return text.ReadToEnd();
    }

    internal static bool Allowed(string url,string video) =>
        Uri.TryCreate(url,UriKind.Absolute,out var u) && u.Scheme=="https" && u.IsDefaultPort &&
        u.UserInfo=="" && u.Host=="www.youtube.com" && u.AbsolutePath=="/live_chat" &&
        Regex.IsMatch(video,@"\A[A-Za-z0-9_-]{11}\z") &&
        u.Query.TrimStart('?').Split('&').Where(s=>s.StartsWith("v=",StringComparison.Ordinal)).SequenceEqual(["v="+video]);

    public async Task WatchAsync(string video, Action<ChatResult> deliver, CancellationToken token,
        bool fixture=false)
    {
        var view = new WebView2 {Visibility=Visibility.Hidden,IsHitTestVisible=false,Focusable=false};
        host.Children.Add(view);
        try
        {
            var env = await CoreWebView2Environment.CreateAsync(null,Path.Combine(Preferences.Folder,"Reader"));
            token.ThrowIfCancellationRequested();
            var options = env.CreateCoreWebView2ControllerOptions();
            options.IsInPrivateModeEnabled=true;
            await view.EnsureCoreWebView2Async(env, options);
            token.ThrowIfCancellationRequested();
            var web = view.CoreWebView2;
            web.Settings.AreHostObjectsAllowed=false;
            web.Settings.IsWebMessageEnabled=false;
            web.Settings.AreDevToolsEnabled=false;
            web.Settings.AreDefaultScriptDialogsEnabled=false;
            web.Settings.IsGeneralAutofillEnabled=false;
            web.Settings.IsPasswordAutosaveEnabled=false;
            web.Settings.IsStatusBarEnabled=false;
            web.IsMuted=true;
            web.PermissionRequested+=(_,e)=>e.State=CoreWebView2PermissionState.Deny;
            web.NewWindowRequested+=(_,e)=>e.Handled=true;
            web.DownloadStarting+=(_,e)=>e.Cancel=true;
            web.LaunchingExternalUriScheme+=(_,e)=>e.Cancel=true;
            bool bad=false;
            web.NavigationStarting+=(_,e)=>{
                if (!(fixture ? e.Uri=="about:blank" || e.Uri.StartsWith("data:text/html") : Allowed(e.Uri,video)))
                    e.Cancel=bad=true;
            };
            web.NavigationCompleted+=(_,e)=>{if(!e.IsSuccess)bad=true;};
            web.ProcessFailed+=(_,_)=>bad=true;
            // Text is enough. Block video, avatar downloads and access to loopback.
            web.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All);
            web.WebResourceRequested+=(_,e)=>{
                if ((Uri.TryCreate(e.Request.Uri,UriKind.Absolute,out var u) && (u.IsLoopback || u.Scheme=="http")) ||
                    e.ResourceContext is CoreWebView2WebResourceContext.Image or CoreWebView2WebResourceContext.Media)
                    e.Response=env.CreateWebResourceResponse(null,403,"Blocked","");
            };
            if (fixture) web.NavigateToString(Fixtures.Page);
            else web.Navigate("https://www.youtube.com/live_chat?is_popout=1&v="+video+"&hl=en");
            var lastGood=Environment.TickCount64;
            while(true)
            {
                await Task.Delay(950,token);
                if (bad || Environment.TickCount64-lastGood>25_000) throw new IOException("Can’t open public chat. Retrying automatically.");
                if (!fixture && !Allowed(web.Source,video)) continue;
                var json = await web.ExecuteScriptAsync(Script).WaitAsync(TimeSpan.FromSeconds(8),token);
                token.ThrowIfCancellationRequested();
                if (bad || (!fixture && !Allowed(web.Source,video)) || json.Length>128000) continue;
                if (JsonSerializer.Deserialize<ChatResult>(json,Options) is not {Mode:"live" or "filtered", Batch:not null} data) continue;
                lastGood=Environment.TickCount64;
                deliver(data);
                // Hydrate the simulated message on the following read. Background
                // browser timer throttling must not determine the order of this test.
                if (fixture && data.Count==1) {
                    await Task.Delay(40,token);
                    await web.ExecuteScriptAsync("window.postTestMessages()");
                } else if (fixture && data.Count==7)
                    await web.ExecuteScriptAsync("window.finishTestMessages()");
            }
        }
        finally
        {
            host.Children.Remove(view);
            view.Dispose();
        }
    }
}
