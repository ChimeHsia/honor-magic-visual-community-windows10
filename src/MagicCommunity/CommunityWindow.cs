using System.Windows;
using System.ComponentModel;
using MagicCommunity.Platform.Effects;

namespace MagicCommunity;

// Default base for community-owned user windows. No thread/global window hook.
public class CommunityWindow : Window
{
    private WindowGlassPreview? glass;
    internal WindowGlassPreview? GlassPreview => glass;
    public CommunityWindow()
    {
        SourceInitialized += (_, _) => {
            if (WindowStyle != WindowStyle.None) NativeWindowCaption.HideIcon(this);
            GlassPreviewPreference.Changed += RefreshGlassPreview;
        };
        Loaded += (_, _) => RefreshGlassPreview();
        Closed += (_, _) => { GlassPreviewPreference.Changed -= RefreshGlassPreview; glass?.Dispose(); glass=null; };
    }

    private void RefreshGlassPreview()
    {
        if(!Dispatcher.CheckAccess()){Dispatcher.BeginInvoke(new Action(RefreshGlassPreview));return;}
        if(!IsLoaded)return;
        if(!GlassPreviewPreference.Enabled){glass?.Dispose();glass=null;return;}
        glass??=new WindowGlassPreview(this);
        glass.Refresh();
    }

    protected override void OnContentChanged(object oldContent,object newContent)
    {
        base.OnContentChanged(oldContent,newContent);
        if(glass is not null)Dispatcher.BeginInvoke(new Action(glass.Refresh));
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if(!e.Cancel){glass?.Dispose();glass=null;}
    }
}
