using System.Threading.Tasks;
using System;
using System.ComponentModel;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using FileSwapper.Core;
using Forms = System.Windows.Forms;

namespace FileSwapper;
public partial class MainWindow : Window
{
    readonly App app;
    readonly DispatcherTimer timer, dismiss;
    DateTime codeExpires,fieldCodeExpires;
    string fieldCode="";
    string currentCode = "", devicesSignature = "";
    readonly System.Collections.Generic.Dictionary<string,TextBlock> ipLabels=new();
    int modalDepth;
    bool updatingSoundChoice;
    public void SetScrollLimit(bool clipped) => ContentScroll.VerticalScrollBarVisibility=clipped?ScrollBarVisibility.Auto:ScrollBarVisibility.Hidden;
    public double PreferredHeight { get { var page=autonomousPage?AutonomousPage:infoPage?InfoPage:settingsPage?SettingsPage:DevicesPage; page.Measure(new Size(Math.Max(280,Width-52),double.PositiveInfinity)); return page.DesiredSize.Height+160+(StatusPanel.Visibility==Visibility.Visible?StatusPanel.ActualHeight+8:0); } }
    public bool InspectionMode { get; set; }
    public bool DismissPending => dismiss.IsEnabled;
    public MainWindow(App app)
    {
        this.app = app; InitializeComponent(); LocalName.Text = "Этот компьютер · " + app.Settings.Name;
        AutonomousSwitch.IsChecked=app.Settings.Autonomous;
        NameInput.Text = app.Settings.Name; AutoStartInput.IsChecked = Settings.AutoStart;
        WindowAnimationInput.IsChecked=app.Settings.WindowAnimations;
        WindowAnimationInput.Checked+=(_,_)=>SetWindowAnimation(true); WindowAnimationInput.Unchecked+=(_,_)=>SetWindowAnimation(false);
        UpdateColorButton(); RenderHistory();
        foreach(var sound in ReceiveSounds.Choices)ReceiveSoundChoice.Items.Add(new ComboBoxItem{Content=sound.Name,Tag=sound.Id});UpdateSoundControls();
        app.DevicesChanged += RenderDevices;
        timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) }; timer.Tick += (_, _) => UpdatePairCode();
        dismiss = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) }; dismiss.Tick += (_, _) =>
        {
            dismiss.Stop(); if (!InspectionMode && !app.Exiting && !IsActive && modalDepth == 0) Hide();
        };
        Deactivated += (_, _) => { if (!InspectionMode && modalDepth == 0 && !app.Exiting) dismiss.Start(); };
        Activated += (_, _) => dismiss.Stop();
        IsVisibleChanged += (_, _) => { if (IsVisible) { RenderDevices(); UpdatePairCode(); timer.Start(); } else { timer.Stop(); dismiss.Stop(); } };
        Loaded += (_, _) => FlyoutPlacement.Place(this);
        Closing += OnClosing;
    }
    public static SolidColorBrush Brush(string value) => new((Color)ColorConverter.ConvertFromString(value));
    public static string Bytes(long value) => value >= 1L << 30 ? $"{value / (double)(1L << 30):0.0} ГБ" : value >= 1L << 20 ? $"{value / (double)(1L << 20):0.0} МБ" : value >= 1024 ? $"{value / 1024.0:0.0} КБ" : $"{value} Б";
    public void ShowFlyout()
    {
        dismiss.Stop(); devicesSignature = ""; PanelRoot.Opacity = app.Settings.Animations && glass == null ? 0 : 1;
        Show(); if(glass!=null)PanelRoot.Opacity=1; WindowState = WindowState.Normal; RenderDevices(); FlyoutPlacement.Place(this); Activate();
        if (app.Settings.Animations && glass == null)
        {
            PanelRoot.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150)));
            ((TranslateTransform)PanelRoot.RenderTransform).BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(180)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        }
    }
    public IDisposable HoldOpen()
    {
        modalDepth++; dismiss.Stop(); return new Release(() => { modalDepth--; if (IsVisible && !IsActive && modalDepth == 0) dismiss.Start(); });
    }
    sealed class Release : IDisposable { Action? action; public Release(Action action) => this.action = action; public void Dispose() { action?.Invoke(); action = null; } }
    string DeviceSignature()=>app.Settings.FieldPaused+"|"+app.Settings.Autonomous+"|"+app.Paused+"|"+app.Autonomous?.Status+"|"+app.Bluetooth?.Status
        +string.Join(";",new[]{false,true}.SelectMany(field=>app.Settings.PeersFor(field).Select(p=>field+p.Id+p.Side+p.Enabled+app.OnlinePeer(p.Id,field))))
        +string.Join(";",new[]{false,true}.SelectMany(field=>app.NearbyFor(field).Select(p=>field+p.ToString())))
        +string.Join(";",app.Autonomous?.Candidates.Select(d=>d.ToString())??Enumerable.Empty<string>())+string.Join(";",app.Bluetooth?.Candidates.Select(d=>d.ToString())??Enumerable.Empty<string>());
    public void RenderDevices()
    {
        FieldOnlineCount.Text=app.Settings.FieldPeers.Count(p=>app.OnlinePeer(p.Id,true)!=null)+" в сети";EmptyFieldPaired.Visibility=app.Settings.FieldPeers.Count==0?Visibility.Visible:Visibility.Collapsed;
        
        BluetoothStatus.Text=app.Bluetooth?.Status??"Bluetooth выключен";
        AutonomousStatus.Text=app.Autonomous?.Status??"Автономный режим · Wi-Fi Direct";
        DirectScanButton.IsEnabled=app.Settings.Autonomous&&app.Autonomous?.IsConnecting!=true;
        if (!IsVisible || Mouse.LeftButton == MouseButtonState.Pressed) return;
        string signature = DeviceSignature(); if (signature == devicesSignature)return; devicesSignature = signature;
        TransferSwitch.IsChecked = !app.Paused;
        PairedList.Children.Clear(); NearbyList.Children.Clear();DirectList.Children.Clear();BluetoothList.Children.Clear();FieldPairedList.Children.Clear();FieldNearbyList.Children.Clear();FieldAllowPairButton.IsEnabled=app.Settings.Autonomous;ipLabels.Clear();
        NetworkStatus.Text = app.ActivePaused ? "⏸  Передача на паузе" : app.Settings.Autonomous?"●  Автономный режим":"●  Локальная сеть";
        NetworkStatus.Foreground = Brush(app.ActivePaused ? "#DEBB88" : "#70CDBA");
        int online=app.Settings.Peers.Count(p=>app.OnlinePeer(p.Id,false)!=null);
        foreach(var peer in app.Settings.Peers.ToArray())PairedList.Children.Add(PeerCard(peer,false));
        foreach(var peer in app.Settings.FieldPeers.ToArray())FieldPairedList.Children.Add(PeerCard(peer,true));
        if(IsVisible) Dispatcher.BeginInvoke(() => FlyoutPlacement.Place(this));
        OnlineCount.Text = online + " в сети"; EmptyPaired.Visibility = app.Settings.Peers.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var found = app.Nearby.Where(p => !app.Settings.Peers.Any(saved => saved.Id == p.Id)).ToList();
        if (found != null) foreach (var peer in found)
        {
            var dock = new DockPanel(); var pair = new Button { Content = "Привязать", FontSize=13, Padding = new Thickness(9, 6, 9, 6), VerticalAlignment = VerticalAlignment.Center }; DockPanel.SetDock(pair, Dock.Right); dock.Children.Add(pair);
            var text = new StackPanel { Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center }; text.Children.Add(new TextBlock { Text = peer.Name, FontSize=12, TextTrimming = TextTrimming.CharacterEllipsis }); text.Children.Add(new TextBlock { Text = peer.Address, FontSize=10, Foreground = Brush("#849AB8"), Margin = new Thickness(0, 4, 0, 0) }); dock.Children.Add(text);
            pair.Click += async (_, _) =>
            {
                using var hold = HoldOpen(); var dialog = new PairDialog(peer.Name) { Owner = this }; if (dialog.ShowDialog() != true) return;
                pair.IsEnabled = false;
                try { using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(28)); await app.Node.PairAsync(peer, dialog.Code, timeout.Token); SetStatus("Компьютер привязан. Выберите край и перетащите файлы."); }
                catch (Exception ex) { App.Log(ex.ToString()); SetStatus("Не удалось привязать: " + ex.Message); }
                finally { pair.IsEnabled = true; }
            };
            NearbyList.Children.Add(Card(dock));
        }
        if(app.Settings.Autonomous&&app.Autonomous!=null)
        {

            foreach(var candidate in app.Autonomous.Candidates)
            {
                DirectList.Children.Add(RadioCard(candidate.Name,"Wi-Fi Direct","Подключить",()=>app.Autonomous.ConnectAsync(candidate.Id)));

            }
        }
        foreach(var peer in app.NearbyFor(true).Where(p=>!app.Settings.FieldPeers.Any(x=>x.Id==p.Id)))FieldNearbyList.Children.Add(FieldPairCard(peer));
        if(app.Settings.Autonomous&&app.Bluetooth!=null)foreach(var candidate in app.Bluetooth.Candidates)
        {
            BluetoothList.Children.Add(RadioCard(candidate.Name,"Bluetooth","Сопрячь",()=>app.Bluetooth.PairDeviceAsync(candidate.Id)));

        }
        EmptyNearby.Visibility = found is { Count: > 0 } ? Visibility.Collapsed : Visibility.Visible;
    }
    Border RadioCard(string name,string transport,string label,Func<Task> action)
    {
        var row=new DockPanel();var button=new Button{Content=label,FontSize=13,Padding=new Thickness(9,6,9,6),VerticalAlignment=VerticalAlignment.Center};DockPanel.SetDock(button,Dock.Right);row.Children.Add(button);
        var text=new StackPanel{Margin=new Thickness(0,0,8,0),VerticalAlignment=VerticalAlignment.Center};text.Children.Add(new TextBlock{Text=name,FontSize=13,FontWeight=FontWeights.SemiBold,TextTrimming=TextTrimming.CharacterEllipsis});text.Children.Add(new TextBlock{Text=transport,FontSize=11,Foreground=Brush("#849AB8"),Margin=new Thickness(0,4,0,0)});row.Children.Add(text);
        button.Click+=async(_,_)=>{using var hold=HoldOpen();button.IsEnabled=false;try{await action();}finally{button.IsEnabled=true;}};return Card(row);
    }
    Border FieldPairCard(DiscoveredPeer peer)
    {
        var row=new StackPanel();row.Children.Add(new TextBlock{Text=peer.Name+" · "+(peer.Address.StartsWith("bt:")?"Bluetooth":"Wi-Fi Direct"),FontSize=13});
        var pair=new Button{Content="Привязать кодом",Margin=new Thickness(0,8,0,0)};
        pair.Click+=async(_,_)=>{using var hold=HoldOpen();var dialog=new PairDialog(peer.Name){Owner=this};if(dialog.ShowDialog()!=true)return;pair.IsEnabled=false;try{using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(45));await app.FieldNode.PairAsync(peer,dialog.Code,timeout.Token);SetStatus("Компьютер привязан.");}catch(Exception ex){SetStatus(ex.Message);}finally{pair.IsEnabled=true;}};
        row.Children.Add(pair);return Card(row);
    }
    Border PeerCard(Peer peer,bool field)
    {
            var live = app.OnlinePeer(peer.Id,field);
            var stack = new StackPanel(); var header = new Grid();
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0) }); header.ColumnDefinitions.Add(new ColumnDefinition()); header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(94) }); header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(57) }); header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var name = new StackPanel(); name.Children.Add(new TextBlock { Text = live?.Name ?? peer.Name, FontSize=13, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            name.Children.Add(new TextBlock { Text = (live?.Paused == true ? "● Пауза" : live != null ? "● В сети" : "○ Не в сети") + (app.IsPaused(field) ? " · Пауза" : ""), FontSize=13, FontWeight = FontWeights.Medium, Foreground = Brush(live?.Paused == true ? "#E9BE62" : live != null ? "#7CDDC5" : "#8396B0"), Margin = new Thickness(0, 4, 0, 0) }); Grid.SetColumn(name, 1); header.Children.Add(name);
            var ip=new TextBlock{Text=(live?.Address??peer.Address).StartsWith("bt:")?"Bluetooth · RFCOMM":"IP: "+(live?.Address??peer.Address),FontSize=11,Foreground=Brush("#7893AF"),Margin=new Thickness(0,3,0,0),TextTrimming=TextTrimming.CharacterEllipsis};name.Children.Add(ip);ipLabels[peer.Id]=ip;name.VerticalAlignment=VerticalAlignment.Center;
            var cross=new System.Windows.Shapes.Path{Data=Geometry.Parse("M 2,2 L 8,8 M 8,2 L 2,8"),Stroke=Brush("#9BB3CF"),StrokeThickness=1.8,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round};var crossCanvas=new Canvas{Width=10,Height=10};crossCanvas.Children.Add(cross);
            var forget = new Button {Style=(Style)FindResource("CardClose"),Content=crossCanvas,Width=20,Height=20,Padding=new Thickness(0),Margin=new Thickness(5,-2,-3,0),ToolTip="Отвязать компьютер",Background=Brush("#15243A"),BorderBrush=Brush("#48617C"),VerticalAlignment=VerticalAlignment.Top};
            forget.Click += (_, _) => { using var hold = HoldOpen(); if (MessageBox.Show(this, "Отвязать «" + peer.Name + "»?", "File Swapper", MessageBoxButton.YesNo) == MessageBoxResult.Yes) app.Forget(peer.Id,field); }; Grid.SetColumn(forget, 4); header.Children.Add(forget); stack.Children.Add(header);
            var controls=new Grid{Margin=new Thickness(0)};controls.ColumnDefinitions.Add(new ColumnDefinition());controls.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
            var toggleLine=new StackPanel{Orientation=Orientation.Vertical,Margin=new Thickness(5,0,3,0),VerticalAlignment=VerticalAlignment.Top}; toggleLine.Children.Add(new TextBlock{Text="Передача",FontSize=10,Foreground=Brush("#91ABC6"),HorizontalAlignment=HorizontalAlignment.Center,Margin=new Thickness(0,0,0,5)});
            var toggle=new CheckBox{IsChecked=peer.Enabled,Style=(Style)FindResource("PeerSwitch"),ToolTip="Включить или выключить отправку на этот ПК"};System.Windows.Automation.AutomationProperties.SetName(toggle,"Передача на «"+peer.Name+"»");toggleLine.Children.Add(toggle);Grid.SetColumn(toggleLine,3);header.Children.Add(toggleLine);stack.Children.Add(controls);
            var side = new SidePicker(peer.Side, live?.Name ?? peer.Name){IsEnabled=peer.Enabled,Opacity=peer.Enabled?1:.4};
            void SetEnabled(bool enabled){side.IsEnabled=enabled;side.Opacity=enabled?1:.4;app.SetPeerEnabled(peer.Id,enabled,field);devicesSignature=DeviceSignature();}
            toggle.Checked+=(_,_)=>SetEnabled(true);toggle.Unchecked+=(_,_)=>SetEnabled(false);
            side.Selected += selected =>
            {
                int index = app.Settings.PeersFor(field).FindIndex(p => p.Id == peer.Id); if (index < 0) return;
                app.Settings.PeersFor(field)[index] = app.Settings.PeersFor(field)[index] with { Side = selected }; app.NodeFor(field).Trust(app.Settings.PeersFor(field)[index]); app.Settings.Save(); devicesSignature = DeviceSignature(); app.Edges.Refresh();
            };
            Grid.SetColumn(side,2);header.Children.Add(side);
            var row = Card(stack); row.AllowDrop = true;
            row.DragOver += (_, e) => { e.Effects = app.OnlinePeer(peer.Id,field) is {Enabled:true,Paused:false} && !app.IsPaused(field) && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
            row.Drop += async (_, e) => { if (e.Data.GetData(DataFormats.FileDrop) is string[] paths) { e.Effects = DragDropEffects.Copy; e.Handled = true; await app.SendAsync(peer.Id, paths,fieldMode:field); } }; return row;
    }
    static Border Card(UIElement content) => new() { Child = content, Background = Brush("#16263B"), BorderBrush = Brush("#29415C"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(11), Padding = new Thickness(11,9,11,8), Margin = new Thickness(0, 0, 0, 8) };
    public void SetStatus(string text) { Status.Text = text; StatusPanel.Visibility = string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible; }
    public void AddActivity(string title, string details, string? folder=null,bool field=false)
    {
        app.Settings.HistoryFor(field).Add(new TransferHistoryEntry(DateTime.Now,title,details,folder));
        while(app.Settings.HistoryFor(field).Count>10)app.Settings.HistoryFor(field).RemoveAt(0);
        try{app.Settings.Save();}catch(Exception ex)when(ex is System.IO.IOException or UnauthorizedAccessException){App.Log("Журнал передач: "+ex.Message);}
        RenderHistory();if(IsVisible)FlyoutPlacement.Place(this);
    }
    void RenderHistory(){RenderHistoryList(HistoryList,false);RenderHistoryList(FieldHistoryList,true);}
    void RenderHistoryList(StackPanel target,bool field)
    {
        target.Children.Clear();(field?FieldActivity:Activity).Visibility=app.Settings.HistoryFor(field).Count==0?Visibility.Collapsed:Visibility.Visible;
        foreach(var entry in app.Settings.HistoryFor(field).AsEnumerable().Reverse())
        {
            var row=new Grid{Margin=new Thickness(0,0,0,5)};row.ColumnDefinitions.Add(new ColumnDefinition());row.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
            var text=new StackPanel{Margin=new Thickness(0,0,6,0)};
            text.Children.Add(new TextBlock{Text=entry.Time.ToString("dd.MM HH:mm")+" · "+entry.Title,FontSize=11,Foreground=Brush("#AEC4DB"),TextTrimming=TextTrimming.CharacterEllipsis});
            text.Children.Add(new TextBlock{Text=entry.Details,FontSize=10,Foreground=Brush("#7F99B6"),TextTrimming=TextTrimming.CharacterEllipsis,Margin=new Thickness(0,3,0,0)});row.Children.Add(text);
            if(!string.IsNullOrWhiteSpace(entry.Folder))
            {
                var open=new Button{Content="Папка ↗",FontSize=13,Padding=new Thickness(6,4,6,4),VerticalAlignment=VerticalAlignment.Center,Background=Brush("#1B3046"),BorderBrush=Brush("#35516D")};Grid.SetColumn(open,1);
                open.Click+=(_,_)=>{try{if(!System.IO.Directory.Exists(entry.Folder)){SetStatus("Папка больше недоступна: "+entry.Folder);return;}System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(entry.Folder){UseShellExecute=true});}catch(Exception ex){SetStatus("Не удалось открыть папку: "+ex.Message);}};row.Children.Add(open);
            }
            target.Children.Add(new Border{Child=row,Padding=new Thickness(8,7,8,2),Background=Brush("#132338"),CornerRadius=new CornerRadius(6),Margin=new Thickness(0,0,0,4)});
        }
    }
    void UpdatePairCode()
    {
        if(app.FieldNode.Pairing.IsOpen){FieldPairCode.Text=$"{fieldCode} · ещё {Math.Max(0,(int)(fieldCodeExpires-DateTime.UtcNow).TotalSeconds)} с";FieldAllowPairButton.Content="Новый код";}else{FieldPairCode.Text="Отдельный код автономного режима";FieldAllowPairButton.Content="Показать код";}
        if (app.Node.Pairing.IsOpen) { PairCode.Text = $"{currentCode} · ещё {Math.Max(0, (int)(codeExpires - DateTime.UtcNow).TotalSeconds)} с"; PairCode.Foreground = Brush("#6AE3F7"); }
        else { PairCode.Text = "Код действует 2 минуты"; PairCode.Foreground = Brush("#89AFC2"); AllowPairButton.Content = "Показать код"; }
    }
    void OnClosing(object? sender, CancelEventArgs e) { if (!app.Exiting) { e.Cancel = true; Hide(); } else { timer.Stop(); dismiss.Stop(); app.DevicesChanged -= RenderDevices; } }
    void WindowKeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Escape && modalDepth == 0) { Hide(); e.Handled = true; } }
    void CloseClick(object sender, RoutedEventArgs e) => Hide();
    void ClearStatusClick(object sender, RoutedEventArgs e) => SetStatus("");
    bool settingsPage,infoPage,autonomousPage;
    void UpdateSoundControls()
    {
        bool enabled=app.Settings.ReceiveSoundEnabled;
        SpeakerBody.Stroke=Brush(enabled?"#6AE3F7":"#91A4BD");
        SpeakerWaves.Visibility=enabled?Visibility.Visible:Visibility.Collapsed;
        SpeakerMute.Visibility=enabled?Visibility.Collapsed:Visibility.Visible;
        System.Windows.Automation.AutomationProperties.SetName(SoundToggle,enabled?"Звук приёма файлов включён":"Звук приёма файлов выключен");
        updatingSoundChoice=true;
        try{ReceiveSoundChoice.SelectedItem=ReceiveSoundChoice.Items.Cast<ComboBoxItem>().First(x=>(string)x.Tag==ReceiveSounds.Normalize(app.Settings.ReceiveSoundId));}finally{updatingSoundChoice=false;}
    }
    void SoundToggleClick(object sender,RoutedEventArgs e)
    {
        app.Settings.ReceiveSoundEnabled=!app.Settings.ReceiveSoundEnabled;
        if(!app.Settings.ReceiveSoundEnabled)app.Sounds.Stop();
        UpdateSoundControls();app.Settings.Save();
    }
    void ReceiveSoundChanged(object sender,SelectionChangedEventArgs e)
    {
        if(updatingSoundChoice||ReceiveSoundChoice.SelectedItem is not ComboBoxItem {Tag:string selected})return;
        app.Settings.ReceiveSoundId=selected;app.Settings.Save();_=app.Sounds.PlayAsync(selected);
    }
    void PreviewSoundClick(object sender,RoutedEventArgs e)=>_=app.Sounds.PlayAsync(app.Settings.ReceiveSoundId);
    void AutonomousSwitchClick(object sender,RoutedEventArgs e) { app.SetAutonomous(AutonomousSwitch.IsChecked==true);RenderDevices(); }
    void TransferSwitchClick(object sender, RoutedEventArgs e) => app.SetPaused(TransferSwitch.IsChecked != true);
    void AutonomousPageClick(object sender,RoutedEventArgs e)
    {
        autonomousPage=true;infoPage=false;settingsPage=false;DevicesPage.Visibility=SettingsPage.Visibility=InfoPage.Visibility=Visibility.Collapsed;AutonomousPage.Visibility=Visibility.Visible;
        SoundToggle.Visibility=TransferSwitchBox.Visibility=Visibility.Collapsed;HeaderNav.ToolTip="Назад к настройкам";HeaderGlyph.Data=Geometry.Parse("M 8.5,3 L 3.5,8 8.5,13 M 3.5,8 L 12.5,8");
        ContentScroll.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;ContentScroll.ScrollToTop();RenderDevices();if(IsVisible)FlyoutPlacement.Place(this);
    }
    async void BluetoothScanClick(object sender,RoutedEventArgs e){if(app.Bluetooth!=null)await app.Bluetooth.ScanAsync();}
    async void DirectScanClick(object sender,RoutedEventArgs e){app.Autonomous?.Scan();if(app.FieldDiscovery!=null)await app.FieldDiscovery.ScanAsync();RenderDevices();}
    void HeaderNavClick(object sender, RoutedEventArgs e) { if(autonomousPage)SelectPage(true);else if(infoPage)SelectPage(true);else SelectPage(!settingsPage); }
    void InfoClick(object sender,RoutedEventArgs e){SoundToggle.Visibility=TransferSwitchBox.Visibility=Visibility.Collapsed;HeaderNav.ToolTip="Назад к настройкам";infoPage=true;DevicesPage.Visibility=SettingsPage.Visibility=Visibility.Collapsed;InfoPage.Visibility=Visibility.Visible;ContentScroll.ScrollToTop();if(IsVisible)FlyoutPlacement.Place(this);}
    void SelectPage(bool settings)
    {
        autonomousPage=false;AutonomousPage.Visibility=Visibility.Collapsed;infoPage=false;InfoPage.Visibility=Visibility.Collapsed;
        TransferSwitchBox.Visibility = settings ? Visibility.Collapsed : Visibility.Visible;
        SoundToggle.Visibility=TransferSwitchBox.Visibility;

        settingsPage=settings; HeaderNav.ToolTip=settings ? "Назад к компьютерам" : "Настройки"; HeaderGlyph.Data=Geometry.Parse(settings ? "M 8.5,3 L 3.5,8 8.5,13 M 3.5,8 L 12.5,8" : "M 8.000,2.400 L 9.424,0.840 L 10.794,1.256 L 11.111,3.344 L 11.960,4.040 L 14.070,3.944 L 14.744,5.206 L 13.492,6.907 L 13.600,8.000 L 15.160,9.424 L 14.744,10.794 L 12.656,11.111 L 11.960,11.960 L 12.056,14.070 L 10.794,14.744 L 9.093,13.492 L 8.000,13.600 L 6.576,15.160 L 5.206,14.744 L 4.889,12.656 L 4.040,11.960 L 1.930,12.056 L 1.256,10.794 L 2.508,9.093 L 2.400,8.000 L 0.840,6.576 L 1.256,5.206 L 3.344,4.889 L 4.040,4.040 L 3.944,1.930 L 5.206,1.256 L 6.907,2.508 Z M 10.7,8 A 2.7,2.7 0 1 1 5.3,8 A 2.7,2.7 0 1 1 10.7,8");
        DevicesPage.Visibility = settings ? Visibility.Collapsed : Visibility.Visible; SettingsPage.Visibility = settings ? Visibility.Visible : Visibility.Collapsed;
        ContentScroll.VerticalScrollBarVisibility = settings ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        ContentScroll.ScrollToTop(); if(IsVisible) FlyoutPlacement.Place(this);
    }
    async void ScanClick(object sender, RoutedEventArgs e)
    {
        ScanButton.IsEnabled = false;
        try { if (app.Discovery != null) await app.Discovery.ScanAsync(); else SetStatus("Автопоиск сейчас недоступен."); }
        catch (Exception ex) { SetStatus(ex.Message); }
        finally { ScanButton.IsEnabled = true; }
    }
    void FieldAllowPairClick(object sender,RoutedEventArgs e){fieldCode=app.FieldNode.Pairing.Open();fieldCodeExpires=DateTime.UtcNow.AddMinutes(2);UpdatePairCode();}
    void AllowPairClick(object sender, RoutedEventArgs e)
    {
        currentCode = app.Node.Pairing.Open(); codeExpires = DateTime.UtcNow.AddMinutes(2); AllowPairButton.Content = "Новый код"; UpdatePairCode();
    }

    void SetWindowAnimation(bool enabled)
    {
        app.WindowEffects.SetEnabled(enabled);app.Settings.WindowAnimations=app.WindowEffects.Enabled;app.Settings.Save();
        if(enabled&&!app.WindowEffects.Enabled)SetStatus("Не удалось включить эффект окон.");
    }
    void UpdateColorButton(){GlowColorButton.Background=new SolidColorBrush(EffectColors.Parse(app.Settings.GlowColor));var c=EffectColors.Parse(app.Settings.GlowColor);GlowColorButton.Foreground=(c.R*.2126+c.G*.7152+c.B*.0722)>140?Brushes.Black:Brushes.White;}
    void GlowColorClick(object sender,RoutedEventArgs e)
    {
        using var hold=HoldOpen();var old=EffectColors.Parse(app.Settings.GlowColor);
        using var dialog=new Forms.ColorDialog{FullOpen=true,Color=System.Drawing.Color.FromArgb(old.R,old.G,old.B)};
        if(dialog.ShowDialog()!=Forms.DialogResult.OK)return;
        var color=dialog.Color;app.Settings.GlowColor=$"#{color.R:X2}{color.G:X2}{color.B:X2}";EffectColors.Accent=EffectColors.Parse(app.Settings.GlowColor);app.Settings.Save();UpdateColorButton();app.Edges.Refresh();app.Edges.Preview();
    }
    void ResetClick(object sender,RoutedEventArgs e)
    {
        using var hold=HoldOpen();if(new ResetConfirmation{Owner=this}.ShowDialog()!=true)return;
        var defaults=new Settings();app.Settings.Name=defaults.Name;app.Node.Name=defaults.Name;app.FieldNode.Name=defaults.Name;app.Settings.Animations=true;app.Settings.WindowAnimations=false;app.Settings.GlowColor=defaults.GlowColor;
        app.SetAutonomous(false);app.SetFieldPaused(false);AutonomousSwitch.IsChecked=false;
        app.Settings.ReceiveSoundEnabled=defaults.ReceiveSoundEnabled;app.Settings.ReceiveSoundId=defaults.ReceiveSoundId;app.Sounds.Stop();UpdateSoundControls();
        app.WindowEffects.SetEnabled(false);EffectColors.Accent=EffectColors.Parse(defaults.GlowColor);
        foreach(bool field in new[]{false,true})foreach(var peer in app.Settings.PeersFor(field).ToArray()){var list=app.Settings.PeersFor(field);int i=list.FindIndex(p=>p.Id==peer.Id);var restored=peer with{Side="Right",Enabled=true};list[i]=restored;app.NodeFor(field).Trust(restored);}
        if(Settings.AutoStart)Settings.AutoStart=false;
        app.SetPaused(false);app.Settings.Save();NameInput.Text=defaults.Name;LocalName.Text="Этот компьютер · "+defaults.Name;AutoStartInput.IsChecked=false;WindowAnimationInput.IsChecked=false;UpdateColorButton();devicesSignature="";app.Edges.Refresh();RenderDevices();SetStatus("");
    }
    void SaveClick(object sender, RoutedEventArgs e)
    {
        string name = NameInput.Text.Trim(); if (name.Length == 0) { SetStatus("Введите имя компьютера."); return; }
        try
        {
            if (Settings.AutoStart != (AutoStartInput.IsChecked == true)) Settings.AutoStart = AutoStartInput.IsChecked == true;
            app.Settings.Name = name; app.Node.Name = name;app.FieldNode.Name=name;
            app.Settings.Save(); LocalName.Text = "Этот компьютер · " + name; app.Edges.Refresh(); SetStatus("");
            using var hold=HoldOpen();new NoticeDialog("Настройки сохранены","Изменения успешно сохранены."){Owner=this}.ShowDialog();
        }
        catch (Exception ex) { SetStatus("Не удалось сохранить: " + ex.Message); }
    }
    async void QuitClick(object sender, RoutedEventArgs e) => await app.QuitAsync();
}

public sealed class PairDialog : Window
{
    readonly TextBox input;
    public string Code => input.Text.Trim();
    public PairDialog(string name)
    {
        Title = "File Swapper · Привязка"; Width = 360; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false; Topmost = true; WindowStartupLocation = WindowStartupLocation.CenterOwner; Background = MainWindow.Brush("#101B2C");
        var stack = new StackPanel { Margin = new Thickness(22) };
        stack.Children.Add(new TextBlock { Text = "Привязать «" + name + "»", FontSize = 18, TextWrapping = TextWrapping.Wrap });
        stack.Children.Add(new TextBlock { Text = "На другом ПК нажмите «Показать код». Введите его здесь, затем подтвердите запрос на другом ПК.", Foreground = MainWindow.Brush("#9EB2CB"), FontSize=13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 14) });
        input = new TextBox { MaxLength = 6, FontSize = 24, HorizontalContentAlignment = HorizontalAlignment.Center };
        input.PreviewTextInput += (_, e) => e.Handled = !e.Text.All(char.IsAsciiDigit); stack.Children.Add(input);
        var button = new Button { Content = "Привязать", Margin = new Thickness(0, 14, 0, 0), Style = (Style)Application.Current.FindResource("Primary"), IsDefault = true };
        button.Click += (_, _) => { if (Code.Length == 6 && Code.All(char.IsAsciiDigit)) DialogResult = true; else input.Focus(); }; stack.Children.Add(button); Content = stack; Loaded += (_, _) => input.Focus();
    }
}
