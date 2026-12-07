using System.Runtime.InteropServices;
using System.ComponentModel;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows;

namespace MagicCommunity.Platform.Effects;

internal static class GlassWiredNative
{
    [StructLayout(LayoutKind.Sequential)] internal struct Point { internal int X,Y; }
    [DllImport("user32.dll",ExactSpelling=true)]
    [return:MarshalAs(UnmanagedType.Bool)] internal static extern bool ClientToScreen(nint hwnd,ref Point point);
    [DllImport("user32.dll",ExactSpelling=true)]
    [return:MarshalAs(UnmanagedType.Bool)] internal static extern bool GetClientRect(nint hwnd,out EffectNative.Rect rect);

    internal sealed class WindowStateSnapshot : IDisposable
    {
        private readonly nint hwnd,region;
        private readonly int kind;
        private readonly nint style,extendedStyle;
        internal WindowStateSnapshot(nint hwnd)
        {
            this.hwnd=hwnd;region=EffectNative.CreateRectRgn(0,0,0,0);
            if(region==0)throw new Win32Exception();
            kind=EffectNative.GetWindowRgn(hwnd,region);
            style=GetWindowLongPtrW(hwnd,-16);extendedStyle=GetWindowLongPtrW(hwnd,-20);
        }
        internal bool Matches()
        {
            nint actual=EffectNative.CreateRectRgn(0,0,0,0);if(actual==0)throw new Win32Exception();
            try {int current=EffectNative.GetWindowRgn(hwnd,actual);return kind==current&&(kind==0||EffectNative.EqualRgn(region,actual))&&style==GetWindowLongPtrW(hwnd,-16)&&extendedStyle==GetWindowLongPtrW(hwnd,-20);}
            finally {EffectNative.DeleteObject(actual);}
        }
        public void Dispose()=>EffectNative.DeleteObject(region);
    }

    [DllImport("user32.dll",ExactSpelling=true)] private static extern nint GetWindowLongPtrW(nint hwnd,int index);

    internal static BitmapSource Snapshot(Window window)
    {
        nint hwnd=new System.Windows.Interop.WindowInteropHelper(window).Handle;
        if(!EffectNative.GetWindowRect(hwnd,out var rect))throw new Win32Exception();
        if(!GetClientRect(hwnd,out var client))throw new Win32Exception();
        var dpi=VisualTreeHelper.GetDpi(window);
        int width=client.Right-client.Left,height=client.Bottom-client.Top;
        var size=new Size(width/dpi.DpiScaleX,height/dpi.DpiScaleY);
        var visual=new DrawingVisual();
        var viewport=new Rect(0,0,size.Width,size.Height);
        using(var dc=visual.RenderOpen())dc.DrawRectangle(new VisualBrush(window){ViewboxUnits=BrushMappingMode.Absolute,Viewbox=viewport,Stretch=Stretch.Fill},null,viewport);
        var rendered=new RenderTargetBitmap(width,height,96*dpi.DpiScaleX,96*dpi.DpiScaleY,PixelFormats.Pbgra32);rendered.Render(visual);
        byte[] pixels=new byte[checked(width*height*4)];rendered.CopyPixels(pixels,width*4,0);
        var origin=new Point();if(!ClientToScreen(hwnd,ref origin))throw new Win32Exception();
        nint region=0;
        try
        {
            region=EffectNative.CreateRectRgn(0,0,0,0);if(region==0)throw new Win32Exception();
            bool clipped=EffectNative.GetWindowRgn(hwnd,region)!=0;
            // The shown window's WPF visual, as in ExportPage, plus its real native region.
            for(int y=0;y<height;y++)for(int x=0;x<width;x++)
            {
                int at=(y*width+x)*4;
                if(clipped&&!EffectNative.PtInRegion(region,x+origin.X-rect.Left,y+origin.Y-rect.Top))Array.Clear(pixels,at,4);
            }
            var image=BitmapSource.Create(width,height,96*dpi.DpiScaleX,96*dpi.DpiScaleY,PixelFormats.Pbgra32,null,pixels,width*4);image.Freeze();return image;
        }
        finally
        {
            if(region!=0)EffectNative.DeleteObject(region);
        }
    }
}
