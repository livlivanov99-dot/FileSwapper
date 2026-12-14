using System.Windows;
using System.Windows.Controls;
namespace FileSwapper;
public sealed class ResetConfirmation : Window
{
    public ResetConfirmation()
    {
        Title="Сбросить настройки";Width=370;SizeToContent=SizeToContent.Height;WindowStyle=WindowStyle.None;ResizeMode=ResizeMode.NoResize;AllowsTransparency=true;Background=System.Windows.Media.Brushes.Transparent;ShowInTaskbar=false;Topmost=true;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var body=new StackPanel{Margin=new Thickness(21)};
        body.Children.Add(new TextBlock{Text="Сбросить настройки?",FontSize=17,FontWeight=FontWeights.SemiBold,Foreground=MainWindow.Brush("#EDF3FC")});
        body.Children.Add(new TextBlock{Text="Вернуть параметры приложения к начальным значениям? Привязки компьютеров и журнал передач сохранятся.",FontSize=13,Foreground=MainWindow.Brush("#A9BED5"),TextWrapping=TextWrapping.Wrap,LineHeight=20,Margin=new Thickness(0,12,0,19)});
        var row=new Grid();row.ColumnDefinitions.Add(new ColumnDefinition());row.ColumnDefinitions.Add(new ColumnDefinition());
        var no=new Button{Content="Нет",IsCancel=true,IsDefault=true,FontSize=13,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,0,5,0)};
        var yes=new Button{Content="Да",FontSize=13,FontWeight=FontWeights.SemiBold,Margin=new Thickness(5,0,0,0)};
        yes.Click+=(_,_)=>DialogResult=true;no.Click+=(_,_)=>DialogResult=false;Grid.SetColumn(yes,1);row.Children.Add(no);row.Children.Add(yes);body.Children.Add(row);
        Content=new Border{Child=body,Background=MainWindow.Brush("#101A2A"),BorderBrush=MainWindow.Brush("#3B536F"),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(14)};
        Loaded+=(_,_)=>no.Focus();PreviewKeyDown+=(_,e)=>{if(e.Key==System.Windows.Input.Key.Escape){DialogResult=false;e.Handled=true;}};
    }
}
