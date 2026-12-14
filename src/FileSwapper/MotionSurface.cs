using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace FileSwapper;
// Shared by the actual screen overlay and the isolated effects preview.
public sealed class MotionSurface : Viewport3D
{
    const int Rows=18,Columns=6;
    readonly IReadOnlyList<MotionSprite> sprites;
    readonly Portal portal;
    readonly bool incoming;
    readonly System.Drawing.Rectangle screen;
    readonly List<(MeshGeometry3D Mesh,ImageBrush Brush)> meshes=new();
    double lastFrame=-1;
    readonly OrthographicCamera camera=new(){Position=new Point3D(0,0,100),LookDirection=new Vector3D(0,0,-1),UpDirection=new Vector3D(0,1,0),NearPlaneDistance=.1,FarPlaneDistance=1000};
    public MotionSurface(IReadOnlyList<MotionSprite> sprites,Portal portal,bool incoming,System.Drawing.Rectangle screen)
    {
        this.sprites=sprites;this.portal=portal;this.incoming=incoming;this.screen=screen;Camera=camera;IsHitTestVisible=false;
        var scene=new Model3DGroup();scene.Children.Add(new AmbientLight(Colors.White));
        for(int i=0;i<sprites.Count;i++)
        {
            var mesh=new MeshGeometry3D();var uv=new PointCollection();var indices=new Int32Collection();
            for(int row=0;row<=Rows;row++)for(int col=0;col<=Columns;col++)uv.Add(new Point(col/(double)Columns,row/(double)Rows));
            for(int row=0;row<Rows;row++)for(int col=0;col<Columns;col++)
            {int a=row*(Columns+1)+col,b=a+1,c=a+Columns+1,d=c+1;indices.Add(a);indices.Add(c);indices.Add(b);indices.Add(b);indices.Add(c);indices.Add(d);}
            uv.Freeze();indices.Freeze();mesh.TextureCoordinates=uv;mesh.TriangleIndices=indices;
            mesh.Positions=new Point3DCollection(Enumerable.Repeat(new Point3D(),(Rows+1)*(Columns+1)));
            var brush=new ImageBrush(sprites[i].Image){Opacity=0};RenderOptions.SetBitmapScalingMode(brush,BitmapScalingMode.HighQuality);
            var material=new DiffuseMaterial(brush);scene.Children.Add(new GeometryModel3D(mesh,material){BackMaterial=material});meshes.Add((mesh,brush));
        }
        Children.Add(new ModelVisual3D{Content=scene});
    }
    public void Frame(double seconds,double pixelScale=1)
    {
        if(ActualWidth<=0||ActualHeight<=0)return;if(seconds>=lastFrame&&seconds-lastFrame<1d/60)return;lastFrame=seconds;camera.Width=ActualWidth;
        for(int i=0;i<sprites.Count;i++)
        {
            double progress=(seconds-i*.085)/(incoming?1:.87);var mesh=meshes[i];mesh.Brush.Opacity=GenieGeometry.Alpha(progress,incoming);
            if(progress<=0||progress>=1)continue;
            var points=mesh.Mesh.Positions;mesh.Mesh.Positions=null;
            for(int row=0;row<=Rows;row++)for(int col=0;col<=Columns;col++)
            {
                Point p=GenieGeometry.Vertex(sprites[i].Bounds,portal.Anchor,portal.Side,col/(double)Columns,row/(double)Rows,progress,incoming);
                points[row*(Columns+1)+col]=new Point3D((p.X-screen.Left)/pixelScale-ActualWidth/2,ActualHeight/2-(p.Y-screen.Top)/pixelScale,i*.02);
            }

            mesh.Mesh.Positions=points;
        }
    }
}
