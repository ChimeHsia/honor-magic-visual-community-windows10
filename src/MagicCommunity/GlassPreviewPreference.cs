namespace MagicCommunity;

// Shared by the window base and preference writer, including controller-less weather windows.
internal static class GlassPreviewPreference
{
    internal static bool IsPreview => AppController.Version.Contains("-preview",StringComparison.Ordinal);
    internal static bool Allows(string version,bool requested) => requested && version.Contains("-preview",StringComparison.Ordinal);
    internal static bool Enabled { get; private set; }
    internal static event Action? Changed;
    internal static void Configure(string root)
    {
        bool enabled=Allows(AppController.Version,CommunityPreferences.Load(root).GlassPreview);
        if(enabled==Enabled)return;
        if(enabled)Platform.Effects.GlassWallpaperCache.Invalidate();
        Enabled=enabled;Changed?.Invoke();
    }
}
