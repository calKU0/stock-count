using StockCount.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace StockCount.Web.Pages;

public class ReadingModel(InventoryRepository repo, ILogger<ReadingModel> logger) : PageModel
{
    [BindProperty(SupportsGet = true)]
    public string? Warehouse { get; set; }

    public ReadingSummary Reading { get; private set; } = null!;

    [TempData]
    public string? Message { get; set; }

    public async Task<IActionResult> OnGetAsync(int id)
    {
        Warehouse ??= Request.Cookies[UserExtensions.WarehouseCookie];
        if (string.IsNullOrEmpty(Warehouse)) return RedirectToPage("/Index");

        ReadingSummary? reading;
        try
        {
            reading = await repo.GetReadingAsync(id, User.Acronym(), User.IsAdministrator());
            if (reading is not null && !await repo.IsReadingWarehouseAsync(id, Warehouse))
                return RedirectToPage("/Index", new { warehouse = Warehouse });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to load reading {Reading}", id);
            Message = "Brak połączenia z bazą Comarch XL. Spróbuj za chwilę.";
            return RedirectToPage("/Index", new { warehouse = Warehouse });
        }

        if (reading is null)
        {
            Message = "Odczyt jest zamknięty albo nie masz do niego dostępu.";
            return RedirectToPage("/Index", new { warehouse = Warehouse });
        }

        Reading = reading;
        return Page();
    }
}
