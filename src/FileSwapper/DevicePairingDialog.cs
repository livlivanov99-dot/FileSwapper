using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Windows.Devices.Enumeration;
namespace FileSwapper;
public static class DevicePairingDialog
{
    public static bool CanConfirmRemembered(bool remembered,DevicePairingKinds kind)=>remembered&&kind==DevicePairingKinds.ConfirmOnly;
    public static async Task PairAsync(App app,DeviceInformation info,CancellationToken token,IDevicePairingSettings? settings=null,DevicePairingKinds kinds=DevicePairingKinds.ConfirmOnly|DevicePairingKinds.ConfirmPinMatch|DevicePairingKinds.DisplayPin|DevicePairingKinds.ProvidePin,bool allowRememberedConfirmation=false)
    {
        if(info.Pairing.IsPaired)return;
        var custom=info.Pairing.Custom;
        async void Requested(DeviceInformationCustomPairing sender,DevicePairingRequestedEventArgs args)
        {
            var deferral=args.GetDeferral();
            try
            {
                await app.Dispatcher.InvokeAsync(()=>
                {
                    if(token.IsCancellationRequested)return;
                    if(CanConfirmRemembered(allowRememberedConfirmation,args.PairingKind)){args.Accept();return;}
                    app.ShowPanel();using var hold=app.Panel.HoldOpen();
                    var dialog=new PairingPrompt(info.Name,args.PairingKind,args.Pin){Owner=app.Panel};
                    using var registration=token.Register(()=>app.Dispatcher.BeginInvoke(()=>{if(dialog.IsVisible)dialog.Close();}));
                    if(dialog.ShowDialog()==true&&!token.IsCancellationRequested)
                    {if(args.PairingKind==DevicePairingKinds.ProvidePin)args.Accept(dialog.Pin);else args.Accept();}
                });
            }
            catch(Exception ex){App.Log("Сопряжение: "+ex.Message);}
            finally{deferral.Complete();}
        }
        custom.PairingRequested+=Requested;
        try
        {
            var operation=settings==null?custom.PairAsync(kinds,DevicePairingProtectionLevel.Default):custom.PairAsync(kinds,DevicePairingProtectionLevel.Default,settings);
            var result=await operation.AsTask(token);
            if(result.Status is not(DevicePairingResultStatus.Paired or DevicePairingResultStatus.AlreadyPaired))throw new InvalidOperationException("Сопряжение не выполнено: "+result.Status);
        }
        finally{custom.PairingRequested-=Requested;}
    }
}
sealed class PairingPrompt:Window
{
    readonly TextBox input=new(){MaxLength=16,FontSize=22,HorizontalContentAlignment=HorizontalAlignment.Center};
    public string Pin=>input.Text.Trim();
    public PairingPrompt(string name,DevicePairingKinds kind,string pin)
    {
        Title="Сопряжение устройства";Width=380;SizeToContent=SizeToContent.Height;WindowStyle=WindowStyle.None;ResizeMode=ResizeMode.NoResize;AllowsTransparency=true;Background=System.Windows.Media.Brushes.Transparent;ShowInTaskbar=false;Topmost=true;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var panel=new StackPanel{Margin=new Thickness(21)};
        panel.Children.Add(new TextBlock{Text="Сопряжение · "+name,FontSize=17,FontWeight=FontWeights.SemiBold,Foreground=MainWindow.Brush("#EDF3FC"),TextWrapping=TextWrapping.Wrap});
        string text=kind switch{DevicePairingKinds.ConfirmPinMatch=>"Убедитесь, что на втором устройстве показан тот же код:",DevicePairingKinds.DisplayPin=>"Введите этот код на втором устройстве:",DevicePairingKinds.ProvidePin=>"Введите код, показанный на втором устройстве:",_=>"Разрешить системное сопряжение с этим устройством?"};
        panel.Children.Add(new TextBlock{Text=text,FontSize=13,Foreground=MainWindow.Brush("#A9BED5"),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,14,0,14)});
        if(kind is DevicePairingKinds.DisplayPin or DevicePairingKinds.ConfirmPinMatch)panel.Children.Add(new TextBlock{Text=pin,FontSize=28,Foreground=MainWindow.Brush("#6AE3F7"),HorizontalAlignment=HorizontalAlignment.Center,Margin=new Thickness(0,0,0,18)});
        if(kind==DevicePairingKinds.ProvidePin)panel.Children.Add(input);
        var row=new Grid{Margin=new Thickness(0,12,0,0)};row.ColumnDefinitions.Add(new ColumnDefinition());row.ColumnDefinitions.Add(new ColumnDefinition());
        var no=new Button{Content="Отмена",IsCancel=true,IsDefault=true,Margin=new Thickness(0,0,5,0)};var yes=new Button{Content=kind==DevicePairingKinds.ConfirmPinMatch?"Код совпадает":"Подтвердить",Margin=new Thickness(5,0,0,0)};
        no.Click+=(_,_)=>DialogResult=false;yes.Click+=(_,_)=>{if(kind!=DevicePairingKinds.ProvidePin||Pin.Length>0)DialogResult=true;};Grid.SetColumn(yes,1);row.Children.Add(no);row.Children.Add(yes);panel.Children.Add(row);
        Content=new Border{Child=panel,Background=MainWindow.Brush("#101A2A"),BorderBrush=MainWindow.Brush("#3B536F"),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(14)};
    }
}
