using System;

using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

using FileSwapper.Core;

namespace FileSwapper;
public sealed class TransferToast : Window
{
    public double VerticalOffset {get;set;}
    readonly App app;
    readonly TextBlock title, detail, stats;
    readonly ProgressBar progress;
    readonly Button cancel;


    long lastDone=-1;
    DateTime lastTick = DateTime.UtcNow;
    public TransferToast(App app)
    {
        this.app = app; Width = 365; Height = 149; WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; AllowsTransparency = true; Background = Brushes.Transparent; Topmost = true; ShowInTaskbar = false; ShowActivated = false;
        var root = new Border { Background = MainWindow.Brush("#F0122134"), CornerRadius = new CornerRadius(13), BorderBrush = MainWindow.Brush("#3D657B"), BorderThickness = new Thickness(1), Padding = new Thickness(18, 14, 18, 14) };
        var stack = new StackPanel(); var dock = new DockPanel(); cancel = new Button { Content = "×", Padding = new Thickness(6, 0, 6, 0), FontSize = 18, Background = Brushes.Transparent, BorderBrush = Brushes.Transparent, ToolTip = "Отменить отправку" }; cancel.Click += (_, _) => app.Sending?.Cancel(); DockPanel.SetDock(cancel, Dock.Right); dock.Children.Add(cancel);
        title = new TextBlock { FontSize = 13, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center }; dock.Children.Add(title); stack.Children.Add(dock);
        detail = new TextBlock { FontSize = 11, Foreground = MainWindow.Brush("#9EB4CF"), Margin = new Thickness(0, 9, 0, 8), TextTrimming = TextTrimming.CharacterEllipsis }; stack.Children.Add(detail);
        progress = new ProgressBar { Height = 4, Minimum = 0, Maximum = 100, Foreground = MainWindow.Brush("#6AE3F7"), Background = MainWindow.Brush("#2B3E58"), BorderThickness = new Thickness(0) }; stack.Children.Add(progress);
        var bottom = new DockPanel { Margin = new Thickness(0, 9, 0, 0) };
        stats = new TextBlock { FontSize = 10, Foreground = MainWindow.Brush("#7CE1CF"), VerticalAlignment = VerticalAlignment.Center }; bottom.Children.Add(stats); stack.Children.Add(bottom); root.Child = stack; Content = root;
        SourceInitialized += (_, _) => { var hwnd = new WindowInteropHelper(this).Handle; NativeStyles.NoActivate(hwnd); };
    }
    void Reveal() { if (!OverlayPolicy.CanNotify) { if(IsVisible)Hide(); return; } var area = SystemParameters.WorkArea; Left = area.Right - Width - 20; Top = area.Bottom - Height - 20 - VerticalOffset; if (!IsVisible) Show(); }
    public void ResetTracking(){lastDone=-1;lastTick=DateTime.UtcNow;}
    public void Update(TransferProgress value)
    {
        Reveal(); title.Text = (value.Incoming ? "Получение ← " : "Отправка → ") + value.PeerName; detail.Text = value.File;
        progress.IsIndeterminate = value.Total==0; progress.Value = value.Total == 0 ? 100 : value.Done * 100.0 / value.Total;
        double seconds = (DateTime.UtcNow - lastTick).TotalSeconds; double speed = seconds > 0 && lastDone>=0 && value.Done >= lastDone ? (value.Done - lastDone) / seconds : 0; lastDone = value.Done; lastTick = DateTime.UtcNow;
        stats.Text = MainWindow.Bytes(value.Done) + " / " + MainWindow.Bytes(value.Total) + (speed > 0 ? " · " + MainWindow.Bytes((long)speed) + "/с" : ""); cancel.Visibility = value.Incoming ? Visibility.Collapsed : Visibility.Visible; 
    }
}
static class NativeStyles
{
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongW")] static extern int GetWindowLong(IntPtr hwnd, int index);
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SetWindowLongW")] static extern int SetWindowLong(IntPtr hwnd, int index, int value);
    public static void NoActivate(IntPtr hwnd) => SetWindowLong(hwnd, -20, GetWindowLong(hwnd, -20) | 0x08000000 | 0x00000080);
}
