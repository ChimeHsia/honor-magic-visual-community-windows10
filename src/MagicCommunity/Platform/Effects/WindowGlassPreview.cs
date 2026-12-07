using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace MagicCommunity.Platform.Effects;

// One lease owned by CommunityWindow. Nothing is installed on the disabled path.
internal sealed class WindowGlassPreview : IDisposable
{
    private readonly CommunityWindow window;
    private readonly HwndSource source;
    private readonly RoundedCornerRegion region;
    private FrameworkElement? root;
    private DependencyProperty? rootBackground;
    private Edge? edge;
    private AdornerLayer? layer;
    private bool disposed,refreshing,queued,failed;
    private (int X,int Y,int W,int H,uint Dpi,WindowState State,object Atlas,Brush Ink)? lastGeometry;
    internal bool Applied { get; private set; }
    internal string? Failure { get; private set; }
    // Set only by the explicit wired-window verification command.
    internal static string? InjectFailure;

    internal WindowGlassPreview(CommunityWindow window)
    {
        this.window=window;
        source=HwndSource.FromHwnd(new WindowInteropHelper(window).Handle)??throw new InvalidOperationException("Missing window source.");
        region=new(source.Handle);source.AddHook(Message);
        window.LocationChanged+=Changed;window.SizeChanged+=SizeChanged;window.StateChanged+=Changed;window.DpiChanged+=DpiChanged;
    }

    private void Changed(object? sender,EventArgs e)=>Queue();
    private void SizeChanged(object sender,SizeChangedEventArgs e)=>Queue();
    private void DpiChanged(object sender,DpiChangedEventArgs e)=>Queue();
    private void Queue()
    {
        if(disposed||queued||failed)return;queued=true;
        window.Dispatcher.BeginInvoke(DispatcherPriority.Render,new Action(()=>{queued=false;Refresh();}));
    }
    private nint Message(nint h,int m,nint w,nint l,ref bool handled)
    {
        if(m is 0x1a or 0x7e){GlassWallpaperCache.Invalidate();Queue();}
        else if(m is 0x47 or 0x5 or 0x2e0 or 0x31a)Queue(); // position, size, DPI, composition
        return 0;
    }

    internal void Refresh()
    {
        if(disposed||refreshing||failed)return;
        refreshing=true;
        try
        {
            if(window.WindowState==WindowState.Minimized){Restore();return;}
            if(window.Content is not FrameworkElement content||content.ActualWidth<=0||content.ActualHeight<=0){Queue();return;}
            if(InjectFailure=="wallpaper")throw new InvalidOperationException("Injected wallpaper read failure.");
            var atlas=GlassWallpaperCache.Get();
            if(InjectFailure=="blur")throw new InvalidOperationException("Injected blur failure.");
            uint dpi=EffectNative.GetDpiForWindow(source.Handle);
            if(dpi==0)throw new InvalidOperationException("Missing window DPI.");
            // Client coordinates are physical pixels under the app's per-monitor DPI awareness.
            var origin=new GlassWiredNative.Point();
            if(!GlassWiredNative.ClientToScreen(source.Handle,ref origin)||!GlassWiredNative.GetClientRect(source.Handle,out var client))throw new InvalidOperationException("Client geometry unavailable.");
            double width=client.Right-client.Left,height=client.Bottom-client.Top;
            if(width<=0||height<=0){Restore();return;}
            var geometry=(origin.X,origin.Y,(int)width,(int)height,dpi,window.WindowState,(object)atlas,window.Foreground);
            if(Applied&&root==content&&lastGeometry==geometry)return;
            var image=new ImageBrush(atlas.Image){ViewboxUnits=BrushMappingMode.Absolute,Viewbox=new Rect(origin.X-atlas.Bounds.Left,origin.Y-atlas.Bounds.Top,width,height),Stretch=Stretch.Fill,TileMode=TileMode.None};
            // Keep the original theme's text contrast. The existing blur supplies tint and grain;
            // this theme wash preserves light-window legibility without changing any controls.
            var group=new DrawingGroup();
            group.Children.Add(new GeometryDrawing(image,null,new RectangleGeometry(new Rect(0,0,1,1))));
            bool light=window.Foreground is SolidColorBrush ink&&ink.Color.R<128;
            if(light)group.Children.Add(new GeometryDrawing(new SolidColorBrush(Color.FromArgb(164,255,255,255)),null,new RectangleGeometry(new Rect(0,0,1,1))));
            var material=new DrawingBrush(group){Stretch=Stretch.Fill};material.Freeze();
            if(root!=content){Restore();root=content;rootBackground=content is Panel?Panel.BackgroundProperty:content is Border?Border.BackgroundProperty:content is Control?Control.BackgroundProperty:null;}
            if(rootBackground is null)throw new InvalidOperationException("Unsupported root surface.");
            layer??=AdornerLayer.GetAdornerLayer(content);
            if(layer is null)throw new InvalidOperationException("No edge adorner layer.");
            // Prepare all WPF resources before committing the native region.
            edge??=new Edge(content,window){IsHitTestVisible=false};
            var result=region.Apply(window.WindowState==WindowState.Maximized?0.01:12);
            if(result.Outcome!=EffectOutcome.Applied)throw new InvalidOperationException(result.Note);
            if(InjectFailure=="region")throw new InvalidOperationException("Injected failure after region commit.");
            Override(window,Control.BackgroundProperty,material);
            Override(content,rootBackground,Brushes.Transparent);
            if(!Applied)layer.Add(edge);
            edge.InvalidateVisual();Applied=true;lastGeometry=geometry;
        }
        catch(Exception error)
        {
            failed=true;Failure=error.ToString();Restore();
            System.Diagnostics.Trace.WriteLine("Window glass preview rolled back: "+Failure);
        }
        finally { refreshing=false; }
    }

    private static void Override(UIElement target,DependencyProperty property,Brush brush)
    {
        var animation=new ObjectAnimationUsingKeyFrames{Duration=Duration.Forever};
        animation.KeyFrames.Add(new DiscreteObjectKeyFrame(brush,KeyTime.FromTimeSpan(TimeSpan.Zero)));
        target.BeginAnimation(property,animation,HandoffBehavior.SnapshotAndReplace);
    }

    private void Restore()
    {
        if(edge is not null)layer?.Remove(edge);
        // Removing animation reveals the CURRENT base value/binding, including theme changes.
        if(rootBackground is not null)root?.BeginAnimation(rootBackground,null);
        if(Applied||root is not null)window.BeginAnimation(Control.BackgroundProperty,null);
        var result=region.Restore();
        if(result.Outcome!=EffectOutcome.Applied)Failure="Region rollback failed: "+result.Note;
        Applied=false;root=null;rootBackground=null;edge=null;layer=null;lastGeometry=null;
    }

    public void Dispose()
    {
        if(disposed)return;disposed=true;
        source.RemoveHook(Message);window.LocationChanged-=Changed;window.SizeChanged-=SizeChanged;window.StateChanged-=Changed;window.DpiChanged-=DpiChanged;
        Restore();region.Dispose();
    }

    private sealed class Edge(FrameworkElement content,Window owner):Adorner(content)
    {
        protected override void OnRender(DrawingContext dc)
        {
            var dpi=VisualTreeHelper.GetDpi(owner);double px=1/dpi.DpiScaleX,py=1/dpi.DpiScaleY;
            var origin=content.TranslatePoint(new Point(),owner);
            // Inset the client outline. Native caption/borders are retained by the window.
            if(!GlassWiredNative.GetClientRect(new WindowInteropHelper(owner).Handle,out var client))return;
            var size=new Size((client.Right-client.Left)/dpi.DpiScaleX,(client.Bottom-client.Top)/dpi.DpiScaleY);
            double radius=owner.WindowState==WindowState.Maximized?0:11.5;
            dc.DrawRoundedRectangle(null,new Pen(new SolidColorBrush(Color.FromArgb(190,237,245,255)),px),
                new Rect(-origin.X+px/2,-origin.Y+py/2,Math.Max(0,size.Width-px),Math.Max(0,size.Height-py)),radius,radius);
        }
    }
}
