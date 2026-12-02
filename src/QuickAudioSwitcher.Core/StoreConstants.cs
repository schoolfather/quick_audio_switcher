namespace QuickAudioSwitcher.Core;

/// <summary>
/// Single source of truth for Microsoft Store identity and review links.
/// </summary>
public static class StoreConstants
{
    public const string ProductId = "9PC7TTDCCN2V";
    public const string ReviewUri = "ms-windows-store://review/?ProductId=" + ProductId;
    public const string StoreWebUrl = "https://apps.microsoft.com/detail/" + ProductId;
    public const string PartnerCenterPublisherPrefix = "CN=F6CFEAEE-";
}
