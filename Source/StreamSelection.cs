using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ChatLooks;

public partial class MainWindow
{
    private CancellationTokenSource? choiceRequest;
    private void CancelChoices()
    {
        var pending=choiceRequest;
        choiceRequest=null;
        pending?.Cancel();
    }
    private void ShowCandidate(ChannelInfo match)
    {
        candidate=match;
        bool exact=match.VideoId!=null;
        MatchName.Text=exact?match.VideoTitle??match.Name:match.Name;
        MatchHandle.Text=exact?ChannelLabel(match)+"  ·  "+match.VideoId:
            string.IsNullOrWhiteSpace(match.Handle)?match.Id:match.Handle;
        MatchName.ToolTip=MatchName.Text;
        MatchHandle.ToolTip=MatchHandle.Text;
        MatchPanel.Visibility=Visibility.Visible;
        UseButton.Content=exact?"Use this stream":"Use this channel";
        FindButton.IsDefault=false;
        UseButton.IsDefault=true;
        Tell(exact?"Only this video’s chat will control Looks.":"Chat Looks will find this channel’s live stream automatically.");
    }
    private async Task<List<LiveChoice>> ChoicesFor(ChannelInfo channel,CancellationToken ct)
    {
        if(mockPort!=null && simulateMultiple)return TestChoices();
        if(preview || mockPort!=null)return [];
        try {return await LiveChoices.ListAsync(channel,ct);}
        catch(Exception){return [];} // A direct video link still works if the channel has no public Live tab.
    }
    private async Task<bool> LoadChoicesAsync(ChannelInfo channel)
    {
        CancelChoices();
        using var request=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        choiceRequest=request;
        var choices=await ChoicesFor(channel,request.Token);
        if(request.IsCancellationRequested || choiceRequest!=request || page!=Page.Channel)return false;
        choiceRequest=null;
        if(choices.Count<2)return false;
        DisplayChoices(channel,choices);
        return true;
    }
    private void DisplayChoices(ChannelInfo channel,List<LiveChoice> choices)
    {
        candidate=null;
        MatchPanel.Visibility=Visibility.Collapsed;
        UseButton.IsDefault=false;
        ChoiceList.Children.Clear();
        ChoiceTitle.Text=ChannelLabel(channel)+"  ·  "+choices.Count+" live streams";
        ChoicePanel.Visibility=Visibility.Visible;
        foreach(var choice in choices) {
            var card=new StackPanel();
            card.Children.Add(new TextBlock{Text=choice.Title,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap,MaxHeight=40});
            card.Children.Add(new TextBlock{Text=choice.Id,Foreground=Amber,FontFamily=new FontFamily("Consolas"),FontSize=13,Margin=new Thickness(0,4,0,0)});
            var select=new Button {Content=card,Margin=new Thickness(0,3,0,3),Padding=new Thickness(12,8,12,8),ToolTip=choice.Title};
            select.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            select.Click+=async (_,_)=>await SelectChoiceAsync(channel,choice);
            ChoiceList.Children.Add(select);
        }
        if(WindowState==WindowState.Normal) {
            Height=Math.Min(730,SystemParameters.WorkArea.Height-18);
            Top=Math.Max(SystemParameters.WorkArea.Top+6,Math.Min(Top,SystemParameters.WorkArea.Bottom-Height-8));
        }
        Tell("Choose the video where viewers are chatting. The ID appears at the end of the video link.");
        ChannelView.ScrollToTop();
    }
    private async Task SelectChoiceAsync(ChannelInfo owner,LiveChoice choice)
    {
        if(page!=Page.Channel || lookup!=null || !Discovery.ValidVideoId(choice.Id))return;
        using var check=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        lookup=check;
        FindButton.IsEnabled=false;
        ChoiceList.IsEnabled=false;
        Tell("Checking this stream…");
        try {
            var match=mockPort==null?await Discovery.ResolveAsync("https://www.youtube.com/watch?v="+choice.Id,check.Token)
                :owner with {VideoId=choice.Id,VideoTitle=choice.Title};
            if(lookup!=check || check.IsCancellationRequested || page!=Page.Channel)return;
            if(match.Id!=owner.Id || match.VideoId!=choice.Id)throw new InvalidOperationException();
            ChoicePanel.Visibility=Visibility.Collapsed;
            ChannelView.ScrollToTop();
            ShowCandidate(match);
        }catch(Exception){
            if(lookup==check && !check.IsCancellationRequested)Tell("Couldn’t verify this live stream. Check its video link or choose another.",true);
        }finally{
            if(lookup==check){lookup=null;FindButton.IsEnabled=true;ChoiceList.IsEnabled=true;}
        }
    }
    private void StreamLabel(ChannelInfo channel,string? id)
    {
        StreamInfo.Text=channel.VideoId!=null ? channel.VideoId+"  ·  "+channel.VideoTitle :
            id==null?"Automatic stream selection":"Auto  ·  "+id;
        StreamInfo.ToolTip=StreamInfo.Text;
        StreamInfo.Visibility=Visibility.Visible;
    }
}
