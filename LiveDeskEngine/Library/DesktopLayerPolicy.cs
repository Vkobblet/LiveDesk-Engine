namespace LiveDeskEngine.Library;

internal static class DesktopLayerPolicy
{
    internal static bool NeedsInitialization(bool raised, bool hasAnyHost, bool hasRaisedHost) =>
        !hasAnyHost || raised && !hasRaisedHost;

    internal static bool CanUseRaisedHost(bool raised, bool ownsIconView, bool ownsBackground,
        bool backgroundVisibleAndBelowIcons) =>
        raised && ownsIconView && ownsBackground && backgroundVisibleAndBelowIcons;
}
