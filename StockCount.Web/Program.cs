using StockCount.Web.Infrastructure;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.FileProviders;

if (args is [XlPasswordVerifier.ChildProcessArgument])
    return XlPasswordVerifier.RunChildProcess();

var builder = WebApplication.CreateBuilder(args);

builder.Configuration
    .AddJsonFile("Company/appsettings.Company.json", optional: true, reloadOnChange: true)
    .AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: true);
builder.Host.UseWindowsService(o => o.ServiceName = "Inventory");

// cdn_api.dll and ClaRUN.dll are loaded from the XL install directory
var xlDirectory = builder.Configuration["XlApi:InstallDirectory"];
if (!string.IsNullOrWhiteSpace(xlDirectory) && Directory.Exists(xlDirectory))
    Environment.SetEnvironmentVariable("PATH", xlDirectory + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH"));

builder.Services.Configure<XlApiOptions>(builder.Configuration.GetSection("XlApi"));
builder.Services.Configure<InventoryOptions>(builder.Configuration.GetSection("Inventory"));
builder.Services.Configure<BrandingOptions>(builder.Configuration.GetSection("Branding"));
builder.Services.AddSingleton<InventoryRepository>();
builder.Services.AddSingleton<XlService>();
builder.Services.AddSingleton<XlPasswordVerifier>();
builder.Services.AddHostedService<XlLoginHostedService>();

builder.Services
    .AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(o =>
    {
        o.Cookie.Name = "inw.auth";
        o.LoginPath = "/Login";
        o.LogoutPath = "/Logout";
        o.ExpireTimeSpan = TimeSpan.FromHours(12);
        o.SlidingExpiration = true;
        o.Events.OnRedirectToLogin = ctx =>
        {
            if (ctx.Request.Path.StartsWithSegments("/api"))
                ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
            else
                ctx.Response.Redirect(ctx.RedirectUri);
            return Task.CompletedTask;
        };
    });

builder.Services.AddAuthorization(o =>
    o.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());

builder.Services.AddRazorPages(o =>
{
    o.Conventions.AllowAnonymousToPage("/Login");
    o.Conventions.AllowAnonymousToPage("/Error");
});

var app = builder.Build();

// Files in Company/wwwroot (logo, icons, manifest) take precedence over the neutral ones in wwwroot
var companyWebRoot = Path.Combine(app.Environment.ContentRootPath, "Company", "wwwroot");
if (Directory.Exists(companyWebRoot))
    app.Environment.WebRootFileProvider = new CompositeFileProvider(new PhysicalFileProvider(companyWebRoot), app.Environment.WebRootFileProvider);

app.UseWhen(ctx => ctx.Request.Path.StartsWithSegments("/api"), api => api.UseExceptionHandler(e => e.Run(async ctx =>
{
    ctx.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
    await ctx.Response.WriteAsJsonAsync(new { message = "Brak połączenia z bazą Comarch XL. Spróbuj ponownie." });
})));

if (!app.Environment.IsDevelopment())
{
    app.UseWhen(ctx => !ctx.Request.Path.StartsWithSegments("/api"), web => web.UseExceptionHandler("/Error"));
}

var contentTypes = new FileExtensionContentTypeProvider();
contentTypes.Mappings[".webmanifest"] = "application/manifest+json";
app.UseStaticFiles(new StaticFileOptions
{
    ContentTypeProvider = contentTypes,
    OnPrepareResponse = ctx =>
    {
        // Updates must reach terminals immediately
        if (ctx.File.Name is "sw.js" or "manifest.webmanifest")
            ctx.Context.Response.Headers.CacheControl = "no-cache";
    }
});

app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();

app.MapRazorPages();
app.MapInventoryApi();

app.Run();

return 0;
