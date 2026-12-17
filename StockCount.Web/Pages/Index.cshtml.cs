using StockCount.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace StockCount.Web.Pages;

public class IndexModel(InventoryRepository repo, ILogger<IndexModel> logger) : PageModel
{
    [BindProperty(SupportsGet = true)]
    public string? Warehouse { get; set; }

    public IReadOnlyList<string> Warehouses { get; private set; } = [];
    public IReadOnlyList<ReadingSummary> Readings { get; private set; } = [];
    public string? ErrorMessage { get; private set; }

    [TempData]
    public string? Message { get; set; }

    public async Task OnGetAsync()
    {
        try
        {
            Warehouses = await repo.GetWarehousesAsync(User.Acronym(), User.IsAdministrator());
            if (Warehouses.Count == 0) return;

            var selected = Warehouse ?? Request.Cookies[UserExtensions.WarehouseCookie];
            Warehouse = Warehouses.FirstOrDefault(w => string.Equals(w, selected, StringComparison.OrdinalIgnoreCase)) ?? Warehouses[0];

            Response.Cookies.Append(UserExtensions.WarehouseCookie, Warehouse, new CookieOptions
            {
                Expires = DateTimeOffset.UtcNow.AddDays(180),
                HttpOnly = true,
                IsEssential = true,
                SameSite = SameSiteMode.Lax
            });

            Readings = await repo.GetReadingsAsync(Warehouse, User.Acronym(), User.IsAdministrator());
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to load readings");
            ErrorMessage = "Brak połączenia z bazą Comarch XL. Odśwież stronę za chwilę.";
        }
    }
}
