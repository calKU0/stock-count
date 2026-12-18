using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using StockCount.Web.Infrastructure;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;

namespace StockCount.Web.Pages;

public class LoginModel(InventoryRepository repo, IOptions<InventoryOptions> options,
    ILogger<LoginModel> logger) : PageModel
{
    [BindProperty]
    public string? Operator { get; set; }

    [BindProperty]
    public string? Password { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? ReturnUrl { get; set; }

    public string? ErrorMessage { get; private set; }

    public IActionResult OnGet() =>
        User.Identity?.IsAuthenticated == true ? RedirectAfterLogin() : Page();

    public async Task<IActionResult> OnPostAsync()
    {
        // A badge scanned as "ACRONYM PASSWORD", as in the old app
        var parts = (Operator ?? "").Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var acronym = parts.FirstOrDefault();
        var password = parts.Length > 1 ? string.Join(' ', parts.Skip(1)) : Password ?? "";
        if (string.IsNullOrEmpty(acronym))
            return Fail("Podaj akronim operatora.", null);

        var service = options.Value.ServiceLogin;
        if (!string.IsNullOrEmpty(service.Operator) && !string.IsNullOrEmpty(service.Password)
            && acronym == service.Operator && password == service.Password)
        {
            logger.LogWarning("Service login {Acronym} from {Ip}", acronym, HttpContext.Connection.RemoteIpAddress);
            return await SignInAsync(acronym, administrator: true);
        }

        OperatorCredentials? found;
        try
        {
            found = await repo.FindOperatorAsync(acronym);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Database error while logging in operator {Acronym}", acronym);
            return Fail("Brak połączenia z bazą danych. Spróbuj ponownie.", acronym);
        }

        if (found is null)
            return Fail("Nie znaleziono operatora.", acronym);
        if (string.IsNullOrEmpty(password))
            return Fail("Podaj hasło.", acronym);
        if (string.IsNullOrEmpty(found.Password) || !PasswordEquals(found.Password, password))
        {
            logger.LogWarning("Failed login of operator {Acronym} from {Ip}", acronym, HttpContext.Connection.RemoteIpAddress);
            return Fail("Błędne hasło.", acronym);
        }

        var name = found.Acronym.Trim();
        logger.LogInformation("Operator {Acronym} logged in", name);
        return await SignInAsync(name, options.Value.IsAdministrator(name));
    }

    // Case-sensitive, unlike the database collation, and in constant time
    private static bool PasswordEquals(string expected, string actual) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(actual));

    // Echo only the acronym, never the password part of a scanned badge
    private PageResult Fail(string message, string? acronym)
    {
        ErrorMessage = message;
        Operator = acronym;
        return Page();
    }

    private async Task<IActionResult> SignInAsync(string acronym, bool administrator)
    {
        var claims = new List<Claim> { new(ClaimTypes.Name, acronym) };
        if (administrator)
            claims.Add(new Claim(UserExtensions.AdministratorClaim, "1"));

        // Session cookie: the operator is logged out when the browser is closed
        await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme,
            new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme)),
            new AuthenticationProperties { IsPersistent = false });

        return RedirectAfterLogin();
    }

    private IActionResult RedirectAfterLogin() =>
        !string.IsNullOrEmpty(ReturnUrl) && Url.IsLocalUrl(ReturnUrl) ? LocalRedirect(ReturnUrl) : RedirectToPage("/Index");
}
