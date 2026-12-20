using System.Security.Claims;
using JantarAC.Service.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;

namespace JantarAC.Service.Web;

/// <summary>Cookie login: sessions, role checks, per-request user re-read (spec sections 8 and 13).</summary>
public static class Auth
{
    public const string Scheme = "JantarCookie";
    public const string Admin = "ADMIN";
    public const string Porta = "PORTA";
    public static readonly TimeSpan AdminIdle = TimeSpan.FromHours(12);
    public static readonly TimeSpan PortaLife = TimeSpan.FromDays(400);

    public static readonly PasswordHasher<UserRow> Hasher = new();

    public static void Add(IServiceCollection services, Db db)
    {
        services.AddAuthentication(Scheme).AddCookie(Scheme, o =>
        {
            o.Cookie.Name = "jantar_auth";
            o.Cookie.HttpOnly = true;
            o.Cookie.SameSite = SameSiteMode.Strict;
            o.Cookie.SecurePolicy = CookieSecurePolicy.None; // plain http on 127.0.0.1
            o.SlidingExpiration = true;
            o.ExpireTimeSpan = AdminIdle;
            o.Events = new CookieAuthenticationEvents
            {
                OnValidatePrincipal = async ctx =>
                {
                    var id = ctx.Principal?.FindFirstValue(ClaimTypes.NameIdentifier);
                    var role = ctx.Principal?.FindFirstValue(ClaimTypes.Role);
                    UserRow? u = null;
                    if (long.TryParse(id, out var uid))
                    {
                        using var c = db.Open();
                        u = UserRepo.Get(c, null, uid);
                    }
                    if (u == null || !u.Active || u.Role != role)
                    {
                        ctx.RejectPrincipal();
                        await ctx.HttpContext.SignOutAsync(Scheme);
                        return;
                    }
                    ctx.ShouldRenew = true; // every request renews the cookie (same span as issued)
                },
                OnRedirectToLogin = ctx => Json(ctx.Response, 401, "error.unauthorized"),
                OnRedirectToAccessDenied = ctx => Json(ctx.Response, 403, "error.forbidden"),
            };
        });
        services.AddAuthorizationBuilder()
            .AddPolicy(Admin, p => p.AddAuthenticationSchemes(Scheme).RequireRole(Admin))
            .AddPolicy(Porta, p => p.AddAuthenticationSchemes(Scheme).RequireRole(Porta, Admin));
    }

    private static Task Json(HttpResponse r, int status, string key)
    {
        r.StatusCode = status;
        return r.WriteAsJsonAsync(new { error = key, detail = (string?)null }, Http.Json);
    }

    public static async Task SignIn(HttpContext ctx, UserRow u)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, u.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new(ClaimTypes.Name, u.Username),
            new(ClaimTypes.Role, u.Role),
        };
        var porta = u.Role == Porta;
        var props = new AuthenticationProperties
        {
            IsPersistent = porta,
            AllowRefresh = true,
            ExpiresUtc = DateTimeOffset.UtcNow + (porta ? PortaLife : AdminIdle),
        };
        await ctx.SignInAsync(Scheme, new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme)), props);
    }

    /// <summary>Redirects of the page URLs (contract.md); runs before the static files.</summary>
    public static async Task Pages(HttpContext ctx, Func<Task> next)
    {
        var path = ctx.Request.Path.Value ?? "";
        var page = path.ToLowerInvariant();
        if ((ctx.Request.Method != "GET" && ctx.Request.Method != "HEAD") ||
            page is not ("/" or "/index.html" or "/admin.html" or "/login.html"))
        {
            await next();
            return;
        }
        var res = await ctx.AuthenticateAsync(Scheme);
        var role = res.Succeeded ? res.Principal!.FindFirstValue(ClaimTypes.Role) : null;
        var own = role == Admin ? "/admin.html" : role == Porta ? "/index.html" : "/login.html";
        // "/" always goes to the own page; a page of the right role (or the login page without a cookie) is served
        if (page == "/" || (page != own && !(page == "/login.html" && role == null)))
        {
            ctx.Response.Redirect(own);
            return;
        }
        await next();
    }
}
