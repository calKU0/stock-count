using System.Security.Claims;
using Microsoft.Extensions.Options;

namespace StockCount.Web.Infrastructure;

/// <param name="Confirmed">The operator confirmed a quantity above the threshold (after a 409 response).</param>
public sealed record AddItemRequest(int ProductId, string? Quantity, string? Warehouse, bool Confirmed);

public static class InventoryApi
{
    public static void MapInventoryApi(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/readings/{readingId:int}").RequireAuthorization();

        api.MapGet("/product", async (int readingId, string? ean, int? productId, string warehouse, ClaimsPrincipal user,
            InventoryRepository repo) =>
        {
            if (await repo.GetReadingAsync(readingId, user.Acronym(), user.IsAdministrator()) is null)
                return ReadingNotFound();
            if (!await repo.IsReadingWarehouseAsync(readingId, warehouse))
                return InvalidWarehouse();

            var product = productId is > 0
                ? await repo.GetProductAsync(productId.Value)
                : string.IsNullOrWhiteSpace(ean) ? null : await repo.FindProductByEanAsync(ean.Trim());

            return product is null
                ? Results.NotFound(new { message = "Nie znaleziono towaru." })
                : Results.Ok(product);
        });

        api.MapPost("/items", async (int readingId, AddItemRequest request, ClaimsPrincipal user,
            InventoryRepository repo, XlService xl, IOptions<InventoryOptions> options, ILoggerFactory loggers) =>
        {
            if (await repo.GetReadingAsync(readingId, user.Acronym(), user.IsAdministrator()) is null)
                return ReadingNotFound();

            var error = Quantity.TryParse(request.Quantity, out var quantity);
            if (error is not null) return Results.BadRequest(new { message = error });

            if (string.IsNullOrEmpty(request.Warehouse) || !await repo.IsReadingWarehouseAsync(readingId, request.Warehouse))
                return InvalidWarehouse();

            if (!request.Confirmed)
            {
                var stock = await repo.GetStockAsync(request.ProductId, request.Warehouse);
                if (stock > 0 && quantity >= stock * (1 + options.Value.ConfirmationThresholdPercent / 100m))
                    return Results.Conflict(new { message = "Sprawdź ilość.", requiresConfirmation = true });
            }

            try
            {
                await Task.Run(() => xl.AddItem(readingId, request.ProductId, Quantity.ToXl(quantity)));
            }
            catch (Exception ex)
            {
                return XlError(ex, loggers, $"adding an item to reading {readingId}");
            }

            loggers.CreateLogger("Inventory").LogInformation("{Operator} added product {Product} x {Quantity} to reading {Reading}",
                user.Acronym(), request.ProductId, quantity, readingId);
            return Results.Ok(new { item = await repo.GetItemByProductAsync(readingId, request.ProductId) });
        });

        api.MapGet("/items", async (int readingId, ClaimsPrincipal user, InventoryRepository repo) =>
            await repo.GetReadingAsync(readingId, user.Acronym(), user.IsAdministrator()) is null
                ? ReadingNotFound()
                : Results.Ok(await repo.GetItemsAsync(readingId)));

        api.MapDelete("/items/{itemId:int}", async (int readingId, int itemId, ClaimsPrincipal user,
            InventoryRepository repo, XlService xl, ILoggerFactory loggers) =>
        {
            if (await repo.GetReadingAsync(readingId, user.Acronym(), user.IsAdministrator()) is null)
                return ReadingNotFound();

            var item = await repo.GetItemAsync(readingId, itemId);
            if (item is null) return Results.NotFound(new { message = "Pozycja już nie istnieje." });

            try
            {
                await Task.Run(() => xl.DeleteItem(readingId, item.Id, item.ProductId));
            }
            catch (Exception ex)
            {
                return XlError(ex, loggers, $"deleting item {itemId} from reading {readingId}");
            }

            loggers.CreateLogger("Inventory").LogInformation("{Operator} deleted item {Item} ({Code} x {Quantity}) from reading {Reading}",
                user.Acronym(), itemId, item.Code, item.Quantity, readingId);
            return Results.Ok();
        });

        api.MapGet("/products", async (int readingId, ClaimsPrincipal user, InventoryRepository repo) =>
            await repo.GetReadingAsync(readingId, user.Acronym(), user.IsAdministrator()) is null
                ? ReadingNotFound()
                : Results.Ok(await repo.GetSheetProductsAsync(readingId)));
    }

    private static IResult InvalidWarehouse() =>
        Results.BadRequest(new { message = "Magazyn nie należy do tej inwentaryzacji. Wróć do listy odczytów." });

    private static IResult ReadingNotFound() =>
        Results.NotFound(new { message = "Odczyt jest zamknięty albo nie masz do niego dostępu." });

    private static IResult XlError(Exception ex, ILoggerFactory loggers, string operation)
    {
        var logger = loggers.CreateLogger("Inventory");
        if (ex is XlException)
        {
            logger.LogWarning("XL rejected {Operation}: {Message}", operation, ex.Message);
            return Results.UnprocessableEntity(new { message = ex.Message });
        }
        logger.LogError(ex, "Failed {Operation}", operation);
        return Results.Json(new { message = "Błąd połączenia z Comarch XL. Spróbuj ponownie." }, statusCode: 503);
    }
}
