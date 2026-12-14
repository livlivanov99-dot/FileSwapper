using System;
using System.Windows.Media;
namespace FileSwapper;
public static class EffectColors
{
    public static Color Accent { get; set; } = Color.FromRgb(70,215,255);
    public static Color Parse(string value) { try { return (Color)ColorConverter.ConvertFromString(value); } catch { return Color.FromRgb(70,215,255); } }
    public static Color Tint(Color source)
    {
        double max=Math.Max(source.R,Math.Max(source.G,source.B));if(max==0)return source;
        double white=Math.Min(source.R,Math.Min(source.G,source.B))/max;
        byte channel(byte value)=>(byte)Math.Clamp(Math.Round(max*(white+(1-white)*value/255d)),0,255);
        return Color.FromArgb(source.A,channel(Accent.R),channel(Accent.G),channel(Accent.B));
    }
}
