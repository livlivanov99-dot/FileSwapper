using System;
using System.Drawing;
using System.Linq;
namespace FileSwapper;
public static class MonitorEdges
{
    public static bool Exposed(Rectangle screen,string side,Point point,Rectangle[] screens)
    {
        var outside=side switch {"Left"=>new Point(screen.Left-1,point.Y),"Top"=>new Point(point.X,screen.Top-1),"Bottom"=>new Point(point.X,screen.Bottom),_=>new Point(screen.Right,point.Y)};
        return !screens.Any(other=>other!=screen&&other.Contains(outside));
    }
}
