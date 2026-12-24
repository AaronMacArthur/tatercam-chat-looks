using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace ChatLooks;

public partial class MainWindow
{
    private void UpdateButtons()
    {
        bool valid=ready && connected && prefs.Channel!=null && prefs.Error()==null;
        int count=prefs.Mappings.Count(m=>m.Enabled);
        Delay.Content=prefs.Seconds+" sec";
        CamDot.Fill=connected?Green:Gray;
        CamStatus.Text=connected?"TaterCam connected":"Waiting for TaterCam";
        Channel.Text=prefs.Channel is {} info?ChannelLabel(info):"Choose a channel";
        Channel.ToolTip=prefs.Channel?.Name;
        RefreshIndicators();
        CountLabel.Text=count+" enabled";
        Listen.Content=prefs.Listen?"Pause":"Start listening";
        Listen.IsEnabled=prefs.Listen || (valid && !applying);
        Copy.IsEnabled=valid;
        ChangeButton.IsEnabled=PairLink.IsEnabled=!applying;
        ApplyNow.IsEnabled=!applying && connected;
        Help.Text=prefs.Listen?"Anyone in chat can use enabled commands. Pause to edit.":
            count==0?"Click Enable beside a Look, then click Start listening.":
            "Choose which Looks viewers can switch to.";
        Empty.Text=!connected?"Open TaterCam to load your saved Looks.":!ready?
            "In TaterCam, save a Look. Its command will appear here.":"";
        Empty.Visibility=ShowIf(!ready || !connected);
        ListScroll.Visibility=RowLabels.Visibility=ShowIf(ready && connected);
    }

    private void Draw()
    {
        Rows.Children.Clear();
        if(connected && ready)foreach(var item in prefs.Mappings)
        {
            var row=new Grid{Margin=new Thickness(0,8,0,8)};
            foreach(var size in new[]{new GridLength(156),new GridLength(34),new GridLength(1,GridUnitType.Star),GridLength.Auto,GridLength.Auto})
                row.ColumnDefinitions.Add(new ColumnDefinition{Width=size});
            var name=new TextBlock{Text=item.Name,TextTrimming=TextTrimming.CharacterEllipsis,
                Foreground=activeId==item.Id?Green:Brushes.WhiteSmoke,
                FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,0,6,0),ToolTip=item.Name};
            var arrow=new TextBlock{Text="→",Foreground=Gray,FontSize=19};
            var label=new TextBlock{Text=item.Command,FontSize=15,FontFamily=new FontFamily("Consolas"),
                FontWeight=FontWeights.SemiBold,Foreground=Amber,TextTrimming=TextTrimming.CharacterEllipsis,ToolTip=item.Command};
            var edit=new Button{Content="Edit",Style=(Style)FindResource("Quiet"),Margin=new Thickness(0,0,8,0),
                IsEnabled=!prefs.Listen,ToolTip="Choose another command for "+item.Name};
            var enable=new Button{MinWidth=96,Padding=new Thickness(9,6,9,6),IsEnabled=!prefs.Listen};
            void Paint()
            {
                enable.Content=item.Enabled?"✓  Enabled":"Enable";
                enable.Foreground=item.Enabled?Green:Brushes.WhiteSmoke;
                enable.Background=item.Enabled?new SolidColorBrush(Color.FromRgb(30,58,49)):new SolidColorBrush(Color.FromRgb(51,57,66));
                enable.ToolTip=item.Enabled?"Disable "+item.Command:"Enable "+item.Command;
                AutomationProperties.SetName(enable,(item.Enabled?"Disable ":"Enable ")+item.Command+" for "+item.Name);
                if(prefs.Listen){enable.IsEnabled=true;enable.IsHitTestVisible=false;enable.Focusable=false;enable.Cursor=System.Windows.Input.Cursors.Arrow;
                    enable.Content=item.Enabled?"✓  Enabled":"Off";edit.Visibility=Visibility.Hidden;}
            }
            Paint();
            enable.Click+=(_,_)=>{
                if(prefs.Listen || !prefs.Mappings.Contains(item))return;
                if(!item.Enabled && (!Commands.Valid(item.Command)||prefs.Mappings.Any(m=>m.Enabled && m!=item && string.Equals(m.Command,item.Command,StringComparison.OrdinalIgnoreCase)))){
                    OpenEditor(item);return;
                }
                item.Enabled=!item.Enabled;
                Paint();UpdateButtons();
                if(Save())Tell(item.Enabled?$"Once listening, {item.Command} will switch to {item.Name}.":item.Command+" is off.");
            };
            AutomationProperties.SetName(edit,"Edit command for "+item.Name);
            edit.Click+=(_,_)=>OpenEditor(item);
            int column=0;
            foreach(var element in new UIElement[]{label,arrow,name,edit,enable}){
                Grid.SetColumn(element,column++);row.Children.Add(element);
            }
            Rows.Children.Add(new Border{BorderThickness=new Thickness(0,1,0,0),
                BorderBrush=new SolidColorBrush(Color.FromRgb(48,52,59)),Child=row});
        }
        UpdateButtons();
    }

    private void OpenEditor(Entry entry)
    {
        if(prefs.Listen || !ready || !connected || !prefs.Mappings.Contains(entry))return;
        editing=entry;
        Navigate(Page.Edit);
        EditTitle.Text="Command for "+entry.Name;
        EditTitle.ToolTip=entry.Name;
        CommandInput.Text=entry.Command.TrimStart('!');
        ShowExample();
        CommandInput.Focus();CommandInput.SelectAll();
        Tell("Apply Look now switches your full Look immediately, including on stream.");
    }
    private string CommandValue() => "!"+CommandInput.Text.Trim().TrimStart('!').ToLowerInvariant();
    private void CommandTyping(object sender,TextChangedEventArgs e)
    {
        if(page!=Page.Edit)return;
        if(CommandInput.Text.StartsWith('!')){
            var pos=CommandInput.CaretIndex;
            var value=CommandInput.Text.TrimStart('!');
            var removed=CommandInput.Text.Length-value.Length;
            CommandInput.Text=value;
            CommandInput.CaretIndex=Math.Clamp(pos-removed,0,value.Length);
        }
        ShowExample();
    }
    private void ShowExample()
    {
        if(editing==null)return;
        string value=CommandValue();
        var match=prefs.Mappings.FirstOrDefault(m=>m!=editing && m.Enabled &&
            string.Equals(m.Command,value,StringComparison.OrdinalIgnoreCase));
        bool valid=Commands.Valid(value);
        SaveButton.IsEnabled=valid && match==null;
        SaveButton.Content=editing.Enabled?"Save command":"Save & enable";
        Example.Foreground=SaveButton.IsEnabled?Brushes.WhiteSmoke:Amber;
        Example.Text=!valid?"Use 1–32 letters A–Z, numbers, dashes or underscores. Leave out spaces.":
            match!=null?$"{value} already switches to {match.Name}. Try another word.":
            $"When a viewer types {value}, TaterCam switches to {editing.Name}.";
    }
    private void Suggest(object sender,RoutedEventArgs e)
    {
        if(editing==null)return;
        CommandInput.Text=prefs.Suggest(new Look(editing.Id,editing.Name),prefs.Mappings.IndexOf(editing))[1..];
        CommandInput.Focus();CommandInput.SelectAll();
    }
    private void SaveCommand(object sender,RoutedEventArgs e)
    {
        ShowExample();
        if(editing==null || !SaveButton.IsEnabled || prefs.Listen || !prefs.Mappings.Contains(editing))return;
        var item=editing;
        item.Command=CommandValue();item.Enabled=true;
        if(!Save())return;
        Navigate(Page.Commands);
        Tell($"Once listening, {item.Command} will switch to {item.Name}.");
    }
    private async void TryLook(object sender,RoutedEventArgs e)
    {
        if(editing!=null && !prefs.Listen)await ApplyAsync(editing,false);
    }
}
