using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
namespace FileSwapper;
public sealed class SidePicker : Grid
{
    public static readonly (string Id,string Label)[] Directions = {("Left","← Слева"),("Top","↑ Сверху"),("Bottom","↓ Снизу"),("Right","Справа →")};
    public string SelectedSide { get; private set; }
    public event Action<string>? Selected;
    public SidePicker(string current,string peerName)
    {
        Width=90;Height=54;HorizontalAlignment=HorizontalAlignment.Center;
        SelectedSide=current is "Left" or "Top" or "Bottom" ? current : "Right";
        var monitor=new Border{Width=62,Height=32,CornerRadius=new CornerRadius(5),BorderThickness=new Thickness(1.5),BorderBrush=MainWindow.Brush("#6886A6"),Background=MainWindow.Brush("#122237"),VerticalAlignment=VerticalAlignment.Top,Margin=new Thickness(0,8,0,0),IsHitTestVisible=false};
        monitor.Child=new Border{Width=22,Height=1,Background=MainWindow.Brush("#476683"),VerticalAlignment=VerticalAlignment.Bottom,Margin=new Thickness(0,0,0,5)};Children.Add(monitor);
        Children.Add(new Border{Width=2,Height=6,Background=MainWindow.Brush("#6886A6"),VerticalAlignment=VerticalAlignment.Bottom,Margin=new Thickness(0,0,0,7),IsHitTestVisible=false});
        Children.Add(new Border{Width=22,Height=2,Background=MainWindow.Brush("#6886A6"),VerticalAlignment=VerticalAlignment.Bottom,Margin=new Thickness(0,0,0,7),IsHitTestVisible=false});
        string group="Side"+Guid.NewGuid().ToString("N");
        foreach(var side in Directions)
        {
            bool vertical=side.Id is "Left" or "Right";
            var button=new RadioButton{Tag=side.Id,GroupName=group,IsChecked=side.Id==SelectedSide,Width=vertical?5:50,Height=vertical?26:4,Padding=new Thickness(0),ToolTip=side.Label+" · "+peerName,
                HorizontalAlignment=side.Id=="Left"?HorizontalAlignment.Left:side.Id=="Right"?HorizontalAlignment.Right:HorizontalAlignment.Center,
                VerticalAlignment=side.Id=="Top"?VerticalAlignment.Top:side.Id=="Bottom"?VerticalAlignment.Bottom:VerticalAlignment.Center,
                Margin=side.Id=="Bottom"?new Thickness(0):new Thickness(0)};
            var template=new ControlTemplate(typeof(RadioButton));var border=new FrameworkElementFactory(typeof(Border));border.Name="Rail";border.SetValue(Border.CornerRadiusProperty,new CornerRadius(3));border.SetValue(Border.BackgroundProperty,MainWindow.Brush("#38516C"));template.VisualTree=border;
            var selected=new Trigger{Property=RadioButton.IsCheckedProperty,Value=true};selected.Setters.Add(new Setter(Border.BackgroundProperty,MainWindow.Brush("#68DFF4"),"Rail"));template.Triggers.Add(selected);
            var hover=new Trigger{Property=IsMouseOverProperty,Value=true};hover.Setters.Add(new Setter(Border.OpacityProperty,.7,"Rail"));template.Triggers.Add(hover);button.Template=template;
            System.Windows.Automation.AutomationProperties.SetName(button,peerName+": "+side.Label);
            button.Checked+=(_,_)=>{SelectedSide=side.Id;Selected?.Invoke(side.Id);};Children.Add(button);
        }
    }
}
