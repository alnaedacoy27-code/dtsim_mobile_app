namespace DarwinTradingMobileAPI.Services;

/// <summary>
/// The longest text each kind of box takes. The same numbers as the desktop (Modules/TextLimits.vb) and the
/// phone (lib/services/text_limits.dart): change all three together.
/// </summary>
public static class TextLimits
{
    public const int ProductName = 60;
    public const int Measurement = 30;
    public const int Barcode = 20;
    public const int CategoryName = 40;
    public const int CategoryDescription = 150;
    public const int PersonName = 60;
    public const int CompanyName = 80;
    public const int Address = 150;

    /// <summary>"" when it fits, otherwise a message for the person ("The product name is too long (60 characters at most).").</summary>
    public static string Problem(string what, string text, int max) =>
        text.Length > max ? "The " + what + " is too long (" + max + " characters at most)." : "";
}
