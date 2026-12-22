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
    // Diagnostics only: wall time of the last Refresh, and how many real refreshes ran.
    internal double LastRefreshMs { get; private set; }
    internal int RefreshCount { get; private set; }
    // Time from the native move message to the crop actually running. Synchronous handling keeps
    // this near zero even inside Windows' modal move loop; a queued refresh would show the whole
    // drag duration here.
    internal double LastMessageToRefreshMs { get; private set; }
    private long messageAt;
    private bool dragging;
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
        // EnterSizeMove/ExitSizeMove bracket Windows' modal move loop. The backdrop cannot follow
        // the frame inside it: WPF commits on its own render clock while DWM moves the window on a
        // separate one, and no amount of pumping makes the two agree - the crop always trails the
        // frame, which reads as jelly. So the gesture runs on the solid material and the crop is
        // rebuilt once, on release.
        else if(m==0x231){dragging=true;Suspend();}
        else if(m==0x232){dragging=false;Resume();}
        else if(m is 0x47 or 0x5 or 0x2e0 or 0x31a){messageAt=System.Diagnostics.Stopwatch.GetTimestamp();if(!dragging)Refresh();}
        return 0;
    }

    private void Suspend()
    {
        if(disposed||!Applied)return;
        try
        {
            // Drop only the material. A full Restore would also roll back the window region, which
            // is never applied any more, and record that no-op as a rollback failure.
            if(rootBackground is not null)root?.BeginAnimation(rootBackground,null);
            window.BeginAnimation(Control.BackgroundProperty,null);
            Applied=false;root=null;rootBackground=null;lastGeometry=null;
        }
        catch(Exception error){failed=true;Failure=error.ToString();}
    }

    private void Resume()
    {
        if(disposed||failed)return;
        lastGeometry=null;
        Refresh();
    }

    internal void Refresh()
    {
        if(disposed||refreshing||failed)return;
        refreshing=true;
        long started=System.Diagnostics.Stopwatch.GetTimestamp();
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
            // The cache holds a blurred image at 1/Scale of native size. Cropping it in its own
            // pixels is the whole point: a drag moves a small texel window instead of resampling
            // a full-resolution texture every frame, and the stretch is invisible because the
            // source has no detail left at that frequency.
            double scale=atlas.Scale;
            var material=new ImageBrush(atlas.Image){ViewboxUnits=BrushMappingMode.Absolute,
                Viewbox=new Rect((origin.X-atlas.Bounds.Left)*scale,(origin.Y-atlas.Bounds.Top)*scale,width*scale,height*scale),
                Stretch=Stretch.Fill,TileMode=TileMode.None};
            // One frozen ImageBrush is enough: Fill maps the cropped viewbox onto the whole client
            // area, so the DrawingGroup wrapper that used to sit here only added allocations per
            // frame. The blur already supplies tint and grain.
            material.Freeze();
            if(root!=content){Restore();root=content;rootBackground=content is Panel?Panel.BackgroundProperty:content is Border?Border.BackgroundProperty:content is Control?Control.BackgroundProperty:null;}
            if(rootBackground is null)throw new InvalidOperationException("Unsupported root surface.");
            // Rounded corners are deliberately not applied. Clipping the window with SetWindowRgn
            // makes Windows drop the themed DWM frame and fall back to the classic border, which
            // reads as an XP-era window; the 1px highlight existed only to hide the aliasing that
            // clipping caused. Real rounding needs a fully self-drawn window frame, not a region.
            Override(window,Control.BackgroundProperty,material);
            Override(content,rootBackground,Brushes.Transparent);
            Applied=true;lastGeometry=geometry;RefreshCount++;
        }
        catch(Exception error)
        {
            failed=true;Failure=error.ToString();Restore();
            System.Diagnostics.Trace.WriteLine("Window glass preview rolled back: "+Failure);
        }
        finally
        {
            LastRefreshMs=System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            if(messageAt!=0){LastMessageToRefreshMs=System.Diagnostics.Stopwatch.GetElapsedTime(messageAt).TotalMilliseconds;messageAt=0;}
            refreshing=false;
        }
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
