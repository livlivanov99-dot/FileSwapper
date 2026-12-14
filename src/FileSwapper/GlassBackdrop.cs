using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;

namespace FileSwapper;

internal sealed class GlassBackdrop : IDisposable
{
    private const string ClassName = "FileSwapperGlassBackdrop";
    private const int WcaAccentPolicy = 19;
    private const int AccentEnableBlurBehind = 3;

    private const uint WsPopup = 0x80000000;
    private const uint WsExToolWindow = 0x00000080;
    private const uint WsExTransparent = 0x00000020;
    private const uint WsExNoActivate = 0x08000000;

    private const uint SwpNoActivate = 0x0010;
    private const uint SwpShowWindow = 0x0040;
    private const int SwHide = 0;

    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmWindowCornerRound = 2;

    private static bool _classReady;
    private readonly IntPtr _hwnd;

    private GlassBackdrop(IntPtr hwnd) => _hwnd = hwnd;

    public static GlassBackdrop? TryCreate()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return null;
        if (!SystemTransparencyEnabled()) return null;      // blur would not be drawn at all
        if (Environment.GetCommandLineArgs()
            .Any(a => a.Equals("--no-blur", StringComparison.OrdinalIgnoreCase)))
        {
            return null;                                    // QA: exercise the fallback surface
        }
        EnsureWindowClass();

        IntPtr hwnd = CreateWindowExW(
            WsExToolWindow | WsExTransparent | WsExNoActivate,
            ClassName, string.Empty, WsPopup,
            0, 0, 1, 1,
            IntPtr.Zero, IntPtr.Zero, GetModuleHandleW(null), IntPtr.Zero);
        if (hwnd == IntPtr.Zero) return null;

        var glass = new GlassBackdrop(hwnd);
        if (!glass.TryEnableBlur())
        {
            glass.Dispose();
            return null;
        }

        // DWM rounds the blur material itself; a window region is not honoured by it,
        // so the card's corner radius is matched to this system radius.
        int round = DwmWindowCornerRound;
        DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref round, sizeof(int));
        return glass;
    }

    /// <summary>Settings ▸ Personalization ▸ Colours ▸ Transparency effects.</summary>
    private static bool SystemTransparencyEnabled()
    {
        try
        {
            object? value = Microsoft.Win32.Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "EnableTransparency", 1);
            return value is not int i || i != 0;
        }
        catch
        {
            return true;
        }
    }

    /// <summary>Call once per process: a class with no background brush, so nothing is ever painted.</summary>
    private static void EnsureWindowClass()
    {
        if (_classReady) return;
        var wc = new WNDCLASSEXW
        {
            cbSize = Marshal.SizeOf<WNDCLASSEXW>(),
            lpfnWndProc = GetProcAddress(GetModuleHandleW("user32.dll"), "DefWindowProcW"),
            hbrBackground = IntPtr.Zero,
            lpszClassName = ClassName
        };
        if (RegisterClassExW(ref wc) != 0) _classReady = true;
    }

    private bool TryEnableBlur()
    {
        var policy = new AccentPolicy
        {
            AccentState = AccentEnableBlurBehind,
            AccentFlags = 0,
            GradientColor = 0 // no OS tint: the WPF card owns the colour
        };
        int size = Marshal.SizeOf<AccentPolicy>();
        IntPtr ptr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(policy, ptr, false);
            var data = new WindowCompositionAttributeData
            {
                Attribute = WcaAccentPolicy,
                Data = ptr,
                SizeOfData = size
            };
            return SetWindowCompositionAttribute(_hwnd, ref data);
        }
        catch (EntryPointNotFoundException)
        {
            return false;
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    /// <summary>Places the blur window at <paramref name="rect"/> (physical px), directly below
    /// <paramref name="belowHwnd"/>.</summary>
    public void Show(IntPtr belowHwnd, Int32Rect rect)
    {
        SetWindowPos(_hwnd, belowHwnd, rect.X, rect.Y, rect.Width, rect.Height,
            SwpNoActivate | SwpShowWindow);
    }

    public void Hide() => ShowWindow(_hwnd, SwHide);

    public void Dispose()
    {
        if (_hwnd != IntPtr.Zero) DestroyWindow(_hwnd);
    }

    // ---- native interop ----

    [StructLayout(LayoutKind.Sequential)]
    private struct AccentPolicy
    {
        public int AccentState;
        public int AccentFlags;
        public int GradientColor;
        public int AnimationId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowCompositionAttributeData
    {
        public int Attribute;
        public IntPtr Data;
        public int SizeOfData;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEXW
    {
        public int cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassExW(ref WNDCLASSEXW windowClass);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(
        uint exStyle, string className, string windowName, uint style,
        int x, int y, int width, int height,
        IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int command);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter,
        int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowCompositionAttribute(
        IntPtr hwnd, ref WindowCompositionAttributeData data);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(
        IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? moduleName);

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
    private static extern IntPtr GetProcAddress(IntPtr module, string procName);
}
