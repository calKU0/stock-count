using System.Globalization;

namespace StockCount.Web.Infrastructure;

public static class Quantity
{
    private static readonly CultureInfo Polish = CultureInfo.GetCultureInfo("pl-PL");

    /// <summary>Parses a quantity typed by the operator (comma or dot). Returns an error message or null.</summary>
    public static string? TryParse(string? text, out decimal quantity)
    {
        quantity = 0;
        text = new string((text ?? "").Where(c => !char.IsWhiteSpace(c)).ToArray()).Replace('.', ',');
        if (text.Length == 0) return "Podaj ilość.";

        // A barcode scanned into the quantity field
        if (text.Length >= 12 && text.All(char.IsDigit)) return "To wygląda na kod EAN, a nie na ilość.";

        if (!decimal.TryParse(text, NumberStyles.AllowDecimalPoint, Polish, out quantity)) return "Błędna ilość.";
        if (quantity == 0) return "Ilość musi być większa od zera.";
        if (quantity > 9_999_999) return "Ilość jest za duża.";
        if (decimal.Round(quantity, 4) != quantity) return "Maksymalnie 4 miejsca po przecinku.";
        return null;
    }

    public static string ToXl(decimal quantity) => quantity.ToString("0.####", Polish);
}
