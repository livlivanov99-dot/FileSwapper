using System.Windows;
using System.Windows.Controls;
namespace FileSwapper;
public sealed class NoticeDialog:Window
{
    public NoticeDialog(string title,string message)
    {
        Title=title;Width=370;SizeToContent=SizeToContent.Height;WindowStyle=WindowStyle.None;ResizeMode=ResizeMode.NoResize;AllowsTransparency=true;Background=System.Windows.Media.Brushes.Transparent;ShowInTaskbar=false;Topmost=true;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var body=new StackPanel{Margin=new Thickness(21)};
        body.Children.Add(new TextBlock{Text=title,FontSize=17,FontWeight=FontWeights.SemiBold,Foreground=MainWindow.Brush("#EDF3FC")});
        body.Children.Add(new TextBlock{Text=message,FontSize=13,Foreground=MainWindow.Brush("#A9BED5"),TextWrapping=TextWrapping.Wrap,LineHeight=20,Margin=new Thickness(0,12,0,19)});
        var ok=new Button{Content="Хорошо",IsDefault=true,IsCancel=true,FontSize=13,FontWeight=FontWeights.SemiBold};ok.Click+=(_,_)=>Close();body.Children.Add(ok);
        Content=new Border{Child=body,Background=MainWindow.Brush("#101A2A"),BorderBrush=MainWindow.Brush("#3B536F"),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(14)};
    }
}
