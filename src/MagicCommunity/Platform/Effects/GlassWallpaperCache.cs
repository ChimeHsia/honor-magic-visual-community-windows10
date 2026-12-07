using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MagicCommunity.Platform.Effects;

// Read-only wallpaper API. Never captures the desktop or our own visible HWNDs.
// One physical-pixel atlas per wallpaper/display configuration; movement only changes Viewbox.
internal static class GlassWallpaperCache
{
    internal sealed record Atlas(BitmapSource Image,Rect Bounds,double Scale);
    private static Atlas? cached;
    internal static int BlurBuildCount { get; private set; }
    internal static string Describe() => cached is null?"none":
        $"{cached.Image.PixelWidth}x{cached.Image.PixelHeight} {cached.Image.Format} "
        +$"{(long)cached.Image.PixelWidth*cached.Image.PixelHeight*cached.Image.Format.BitsPerPixel/8/1024}KB";
    internal static void Invalidate() => cached=null;
    internal static Atlas Get()
    {
        if(cached is not null)return cached;
        var api=(IDesktopWallpaper)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("C2CF3110-460E-4FC1-B9D0-8A1C0C9CC4BD"),true)!)!;
        try
        {
            api.GetPosition(out int position);api.GetBackgroundColor(out uint rgb);api.GetMonitorDevicePathCount(out uint count);
            var monitors=new List<(string Path,Rect Bounds)>();Rect bounds=Rect.Empty;
            for(uint i=0;i<count;i++)
            {
                api.GetMonitorDevicePathAt(i,out string id);api.GetMonitorRECT(id,out var r);
                if(r.Right<=r.Left||r.Bottom<=r.Top)continue; // Disconnected monitor.
                api.GetWallpaper(id,out string path);
                if(!File.Exists(path))throw new IOException("Wallpaper is unavailable: "+path);
                var rect=new Rect(r.Left,r.Top,r.Right-r.Left,r.Bottom-r.Top);bounds.Union(rect);monitors.Add((path,rect));
            }
            if(bounds.IsEmpty||bounds.Width*bounds.Height>64_000_000)throw new InvalidOperationException("Unsupported wallpaper atlas dimensions.");
            var decoded=new Dictionary<string,BitmapSource>(StringComparer.OrdinalIgnoreCase);
            var visual=new DrawingVisual();
            using(var dc=visual.RenderOpen())
            {
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb((byte)rgb,(byte)(rgb>>8),(byte)(rgb>>16))),null,new Rect(0,0,bounds.Width,bounds.Height));
                foreach(var monitor in monitors)
                {
                    if(!decoded.TryGetValue(monitor.Path,out var image))
                    {
                        using var file=File.OpenRead(monitor.Path);
                        image=BitmapDecoder.Create(file,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];image.Freeze();decoded.Add(monitor.Path,image);
                    }
                    Rect clip=monitor.Bounds;clip.Offset(-bounds.Left,-bounds.Top);
                    Rect area=position is 1 or 5?new Rect(0,0,bounds.Width,bounds.Height):clip;
                    dc.PushClip(new RectangleGeometry(clip));
                    double iw=image.PixelWidth,ih=image.PixelHeight;
                    if(position==1)
                    {
                        // Tile is anchored to the virtual desktop, including negative monitor origins.
                        double x0=area.Left+Math.Floor((clip.Left-area.Left)/iw)*iw;
                        double y0=area.Top+Math.Floor((clip.Top-area.Top)/ih)*ih;
                        for(double y=y0;y<clip.Bottom;y+=ih)for(double x=x0;x<clip.Right;x+=iw)dc.DrawImage(image,new Rect(x,y,iw,ih));
                    }
                    else
                    {
                        double sx=area.Width/iw,sy=area.Height/ih;
                        if(position is 4 or 5)sx=sy=Math.Max(sx,sy);
                        else if(position==3)sx=sy=Math.Min(sx,sy);
                        else if(position!=2)sx=sy=1;
                        double w=iw*sx,h=ih*sy;dc.DrawImage(image,new Rect(area.Left+(area.Width-w)/2,area.Top+(area.Height-h)/2,w,h));
                    }
                    dc.Pop();
                }
            }
            var background=new RenderTargetBitmap((int)bounds.Width,(int)bounds.Height,96,96,PixelFormats.Pbgra32);background.Render(visual);background.Freeze();
            // 1/4 keeps 16x less texture than native while leaving the stretch below the point
            // where bilinear interpolation starts to read as soft blocks at 125% scaling.
            var (blurred,scale)=SelfDrawnGlass.RenderLowRes(background,4);BlurBuildCount++;
            return cached=new(blurred,bounds,scale);
        }
        finally { Marshal.FinalReleaseComObject(api); }
    }

    // Vtable order follows shobjidl_core.h. Only getters are called.
    [ComImport,Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDesktopWallpaper
    {
        void SetWallpaper([MarshalAs(UnmanagedType.LPWStr)]string id,[MarshalAs(UnmanagedType.LPWStr)]string path);
        void GetWallpaper([MarshalAs(UnmanagedType.LPWStr)]string id,[MarshalAs(UnmanagedType.LPWStr)]out string path);
        void GetMonitorDevicePathAt(uint index,[MarshalAs(UnmanagedType.LPWStr)]out string id);
        void GetMonitorDevicePathCount(out uint count);
        void GetMonitorRECT([MarshalAs(UnmanagedType.LPWStr)]string id,out EffectNative.Rect rect);
        void SetBackgroundColor(uint color);
        void GetBackgroundColor(out uint color);
        void SetPosition(int position);
        void GetPosition(out int position);
    }
}
