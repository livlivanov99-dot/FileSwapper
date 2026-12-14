using System.Drawing;
namespace FileSwapper;
public static class EdgeLayout
{
    public static Rectangle Surface(Rectangle screen,string side,int depth=132)=>side switch
    {"Left"=>new(screen.Left,screen.Top,depth,screen.Height),"Top"=>new(screen.Left,screen.Top,screen.Width,depth),"Bottom"=>new(screen.Left,screen.Bottom-depth,screen.Width,depth),_=>new(screen.Right-depth,screen.Top,depth,screen.Height)};
    public static Rectangle DropZone(Rectangle screen,string side,int index,int count)
    {
        var result=Surface(screen,side);bool vertical=side is "Left" or "Right";
        int length=vertical?screen.Height:screen.Width,start=length*index/count,end=length*(index+1)/count;
        return vertical?new(result.X,screen.Top+start,result.Width,end-start):new(screen.Left+start,result.Y,end-start,result.Height);
    }
}
