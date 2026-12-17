namespace StockCount.Web.Infrastructure;

public sealed class XlApiOptions
{
    public int Version { get; set; } = 20251;
    public string Database { get; set; } = "";
    public string Operator { get; set; } = "";
    public string Password { get; set; } = "";
    public string ProgramId { get; set; } = "Inwentaryzacja";

    /// <summary>Comarch ERP XL install directory (cdn_api.dll, ClaRUN.dll); prepended to PATH.</summary>
    public string? InstallDirectory { get; set; }
}

public sealed class InventoryOptions
{
    /// <summary>Warehouse attribute class; warehouses with value TAK take part in the inventory.</summary>
    public int WarehouseAttributeId { get; set; }

    /// <summary>Reading attribute class holding the acronym of the assigned operator.</summary>
    public int OperatorAttributeId { get; set; }

    /// <summary>XL operators that see all readings.</summary>
    public string[] Administrators { get; set; } = [];

    /// <summary>A quantity this many percent above stock must be confirmed by the operator.</summary>
    public decimal ConfirmationThresholdPercent { get; set; } = 1000;

    public ServiceLoginOptions ServiceLogin { get; set; } = new();

    public bool IsAdministrator(string acronym) =>
        Administrators.Any(a => string.Equals(a, acronym, StringComparison.OrdinalIgnoreCase));
}

/// <summary>Service account carried over from the old app. Empty values (the default) disable it.</summary>
public sealed class ServiceLoginOptions
{
    public string Operator { get; set; } = "";
    public string Password { get; set; } = "";
}

public sealed class BrandingOptions
{
    public string AppName { get; set; } = "Inwentaryzacja";
    public string CompanyName { get; set; } = "";

    /// <summary>Shown in the login page footer.</summary>
    public string LegalName { get; set; } = "";

    public string Title => string.IsNullOrEmpty(CompanyName) ? AppName : AppName + " " + CompanyName;
    public string LogoAlt => string.IsNullOrEmpty(CompanyName) ? AppName : CompanyName;
}
