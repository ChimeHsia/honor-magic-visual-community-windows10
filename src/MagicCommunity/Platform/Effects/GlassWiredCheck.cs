using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace MagicCommunity.Platform.Effects;

// Explicit opt-in verification on shown production windows, with isolated preferences.
internal static class GlassWiredCheck
{
    internal static int Run(string root,string[] args)
    {
        string runId=DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N")[..6];
        string output=Path.Combine(root,"artifacts","glass-wired",runId);Directory.CreateDirectory(output);
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        var checks=new List<object>();var images=new List<string>();int exit=1;
        void Expect(bool pass,string name){checks.Add(new{name,pass});if(!pass)throw new InvalidOperationException(name);}
        app.Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(async()=>
        {
            CommunityWindow? window=null;
            try
            {
                Expect(!new CommunityPreferences().GlassPreview,"default-off");
                Expect(!GlassPreviewPreference.Allows("0.5.1",true)&&GlassPreviewPreference.Allows("0.5.1-preview",true),"release-gate");
                var controller=new AppController(Path.Combine(output,"fixture"));
                var preferences=new CommunityPreferences();preferences.Save(controller);
                void SetEnabled(bool enabled)
                {
                    // Exercise the real settings switch, including its persistence path.
                    var toggle=window is CommunitySettingsWindow&&GlassPreviewPreference.IsPreview?FindToggle(window):null;
                    if(toggle is not null){toggle.IsChecked=enabled;toggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));}
                    else {preferences.GlassPreview=enabled;preferences.Save(controller);}
                }
                foreach(string kind in new[]{"settings","weather-info"})
                {
                    window=kind=="settings"?new CommunitySettingsWindow(controller,true):new NativeWeatherInfoWindow("天气定位信息\n\n城市：台北\n定位方式：用户选择\n\n此窗口展示社区版窗口材质预览。",true);
                    if(window is CommunitySettingsWindow settings)settings.Navigate("外观");
                    window.Show();window.Activate();await Settle(window);
                    var hwnd=new WindowInteropHelper(window).Handle;
                    using var nativeBefore=new GlassWiredNative.WindowStateSnapshot(hwnd);
                    var before=GlassWiredNative.Snapshot(window);Save(before,Path.Combine(output,kind+"-off.png"));
                    images.Add(Path.Combine(output,kind+"-off.png"));
                    Expect(window.GlassPreview is null,kind+"-off-no-lease");
                    SetEnabled(true);await Settle(window);
                    Expect(CommunityPreferences.Load(controller.Root).GlassPreview,kind+"-persisted-on");
                    if(!GlassPreviewPreference.IsPreview)
                    {
                        Expect(window.GlassPreview is null&&Equal(before,GlassWiredNative.Snapshot(window)),kind+"-release-ignores-persisted-on");
                    }
                    else
                    {
                        Expect(window.GlassPreview?.Applied==true,kind+"-applied: "+window.GlassPreview?.Failure);
                        var after=GlassWiredNative.Snapshot(window);Save(after,Path.Combine(output,kind+"-on.png"));images.Add(Path.Combine(output,kind+"-on.png"));
                        Expect(!Equal(before,after),kind+"-material-visible");
                        int builds=GlassWallpaperCache.BlurBuildCount;
                        double left=window.Left,top=window.Top,width=window.Width,height=window.Height;
                        window.Left+=37;window.Top+=23;window.Width+=53;window.Height+=31;await Settle(window);
                        Expect(window.GlassPreview?.Applied==true&&GlassWallpaperCache.BlurBuildCount==builds,kind+"-move-resize-crops-only");
                        // Drag responsiveness: the cache is not rebuilt, but every pixel of movement
                        // still re-crops and re-composites the whole window. Measure both halves so a
                        // slow drag can be attributed to our CPU work or to the render pass.
                        var refresh=new List<double>();var frame=new List<double>();var lag=new List<double>();
                        for(int i=0;i<48;i++)
                        {
                            long started=System.Diagnostics.Stopwatch.GetTimestamp();
                            window.Left+=1;window.Top+=i%2==0?1:0;
                            await window.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.Render);
                            frame.Add(System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                            if(window.GlassPreview is {} lease){refresh.Add(lease.LastRefreshMs);lag.Add(lease.LastMessageToRefreshMs);}
                        }
                        Expect(window.GlassPreview?.Applied==true&&GlassWallpaperCache.BlurBuildCount==builds,kind+"-drag-crops-only");
                        checks.Add(new{name=kind+"-drag-latency",pass=true,refreshMedian=Median(refresh),refreshP95=P95(refresh),
                            messageToRefreshMedian=Median(lag),messageToRefreshP95=P95(lag),
                            frameMedian=Median(frame),frameP95=P95(frame),refreshes=window.GlassPreview?.RefreshCount,atlas=GlassWallpaperCache.Describe()});
                        var monitors=new List<object>();
                        foreach(var display in controller.Screens)
                        {
                            Displays.Place(window,display);await Settle(window);
                            Expect(window.GlassPreview?.Applied==true&&GlassWallpaperCache.BlurBuildCount==builds,kind+"-monitor-"+display.Id);
                            monitors.Add(new{display.Id,dpi=EffectNative.GetDpiForWindow(hwnd)});
                        }
                        checks.Add(new{name=kind+"-sampled-displays",pass=true,monitors});
                        window.WindowState=WindowState.Minimized;await Task.Delay(160);
                        Expect(window.GlassPreview?.Applied==false,kind+"-minimize-restores");
                        window.WindowState=WindowState.Normal;window.Left=left;window.Top=top;window.Width=width;window.Height=height;window.Activate();await Settle(window);
                        Expect(window.GlassPreview?.Applied==true&&GlassWallpaperCache.BlurBuildCount==builds,kind+"-restore-crops-only");
                    }
                    SetEnabled(false);await Settle(window);
                    var restored=GlassWiredNative.Snapshot(window);Save(restored,Path.Combine(output,kind+"-restored.png"));
                    Expect(window.GlassPreview is null&&Equal(before,restored),kind+"-off-pixel-identical");
                    Expect(nativeBefore.Matches(),kind+"-off-native-region-and-styles-identical");
                    Expect(!CommunityPreferences.Load(controller.Root).GlassPreview,kind+"-persisted-off");
                    if(GlassPreviewPreference.IsPreview)
                    {
                        if(window is CommunitySettingsWindow failureSettings){failureSettings.Navigate("桌面");await Settle(window);}
                        var failureBaseline=GlassWiredNative.Snapshot(window);
                        // The window region is no longer touched: clipping with SetWindowRgn makes
                        // Windows drop the themed DWM frame, so the contract is now "glass never
                        // applies a region". A region-injection failure no longer exists.
                        Expect(nativeBefore.Matches(),kind+"-no-window-region-applied");
                        foreach(string failure in new[]{"wallpaper","blur"})
                        {
                            WindowGlassPreview.InjectFailure=failure;SetEnabled(true);await Settle(window);
                            Expect(window.GlassPreview?.Applied==false&&window.GlassPreview.Failure is not null&&Equal(failureBaseline,GlassWiredNative.Snapshot(window)),kind+"-"+failure+"-atomic-rollback");
                            Expect(nativeBefore.Matches(),kind+"-"+failure+"-native-rollback");
                            SetEnabled(false);await Settle(window);WindowGlassPreview.InjectFailure=null;
                        }
                    }
                    window.Close();window=null;
                }
                exit=0;
            }
            catch(Exception error){checks.Add(new{name="exception",pass=false,error=error.ToString()});}
            finally
            {
                WindowGlassPreview.InjectFailure=null;window?.Close();
                var report=new{runId,version=AppController.Version,allPass=exit==0,checks,images,blurBuildCount=GlassWallpaperCache.BlurBuildCount,
                    export="ExportPage-style RenderTargetBitmap of shown production window visuals, at actual DPI; alpha outside actual GetWindowRgn readback. Native caption excluded. No synthetic backgrounds.",
                    limitations="Display/DPI coverage is limited to monitors listed in checks; no claim of unobserved hardware or OS coverage."};
                File.WriteAllText(Path.Combine(output,"report.json"),JsonSerializer.Serialize(report,StateStore.Json));
                int at=Array.IndexOf(args,"--report");if(at>=0&&at+1<args.Length)StateStore.AtomicWrite(Path.GetFullPath(args[at+1]),JsonSerializer.Serialize(report,StateStore.Json),null);
                app.Shutdown(exit);
            }
        }));
        app.Run();return exit;
    }

    private static double Median(List<double> values)
    {
        if(values.Count==0)return 0;
        var sorted=values.OrderBy(value=>value).ToArray();
        return sorted[sorted.Length/2];
    }
    private static double P95(List<double> values)
    {
        if(values.Count==0)return 0;
        var sorted=values.OrderBy(value=>value).ToArray();
        return sorted[Math.Min(sorted.Length-1,(int)(sorted.Length*0.95))];
    }
    private static async Task Settle(Window window)
    {
        await Task.Delay(280);window.UpdateLayout();
        await window.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
        await Task.Delay(100);
    }
    private static ToggleButton? FindToggle(DependencyObject node)
    {
        if(node is ToggleButton toggle&&System.Windows.Automation.AutomationProperties.GetAutomationId(toggle)=="glassPreview")return toggle;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)if(FindToggle(VisualTreeHelper.GetChild(node,i)) is {} found)return found;
        return null;
    }
    private static void Save(BitmapSource image,string path)
    {
        var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));using var stream=File.Create(path);encoder.Save(stream);
    }
    private static bool Equal(BitmapSource a,BitmapSource b)
    {
        if(a.PixelWidth!=b.PixelWidth||a.PixelHeight!=b.PixelHeight||a.Format!=b.Format)return false;
        int stride=(a.PixelWidth*a.Format.BitsPerPixel+7)/8;byte[] x=new byte[stride*a.PixelHeight],y=new byte[x.Length];a.CopyPixels(x,stride,0);b.CopyPixels(y,stride,0);return x.AsSpan().SequenceEqual(y);
    }
}

