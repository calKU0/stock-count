namespace StockCount.Web.Infrastructure;

public sealed record ReadingSummary(int Id, string Name, string Sheet);

/// <param name="CodeUnit">Unit of the scanned code (e.g. a package) when it differs from the base unit.</param>
/// <param name="ConversionFactor">Base units in one <paramref name="CodeUnit"/>.</param>
public sealed record Product(int ProductId, string Code, string Name, string Unit, string? CodeUnit, decimal? ConversionFactor);

public sealed record ReadingItem(int Id, int LineNo, int ProductId, string Code, string Name, string Unit, decimal Quantity);

public sealed record SheetProduct(int ProductId, string Code, string Name, string Ean);

public sealed record OperatorCredentials(string Acronym, string? Password);

public sealed class XlException(string message) : Exception(message);
