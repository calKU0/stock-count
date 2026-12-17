using System.Security.Claims;

namespace StockCount.Web.Infrastructure;

public static class UserExtensions
{
    public const string AdministratorClaim = "inw:admin";
    public const string WarehouseCookie = "inw.mag";

    public static string Acronym(this ClaimsPrincipal user) => user.Identity?.Name ?? "";

    public static bool IsAdministrator(this ClaimsPrincipal user) => user.HasClaim(AdministratorClaim, "1");
}
