using JantarAC.Service.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;

namespace JantarAC.Service.Web;

/// <summary>Login, logout, me, language, users.</summary>
public static class AccountEndpoints
{
    private sealed class LoginBody { public string? Username { get; set; } public string? Password { get; set; } }
    private sealed class LangBody { public string? Lang { get; set; } }
    private sealed class UserBody
    {
        public string? Username { get; set; }
        public string? Name { get; set; }
        public string? Role { get; set; }
        public bool? Active { get; set; }
        public string? Password { get; set; }
    }

    private static object MeDto(UserRow u) => new { id = u.Id, name = u.Name, role = u.Role, lang = u.Lang };

    public static void Map(RouteGroupBuilder api, Env e)
    {
        api.MapPost("/login", async (HttpContext ctx) =>
        {
            var b = await ctx.Body<LoginBody>();
            if (string.IsNullOrEmpty(b.Username)) throw ApiException.Invalid("username");
            if (b.Password == null) throw ApiException.Invalid("password");
            var username = b.Username.Trim();
            var u = e.Read(c => UserRepo.ByUsername(c, null, username));
            var ok = false;
            if (u != null && u.Active)
            {
                var r = Auth.Hasher.VerifyHashedPassword(u, u.PasswordHash, b.Password);
                ok = r != PasswordVerificationResult.Failed;
            }
            if (!ok || u == null)
            {
                e.Audit.Write(Actor.Service, "LOGIN_FAILED", details: username.Length > 100 ? username[..100] : username, ok: false);
                throw new ApiException(401, "error.login_failed");
            }
            await Auth.SignIn(ctx, u);
            e.Audit.Write(new Actor(u.Id, u.Username), "LOGIN", details: u.Username);
            return Http.Ok(MeDto(u));
        }).AllowAnonymous();

        api.MapPost("/logout", async (HttpContext ctx) =>
        {
            await ctx.SignOutAsync(Auth.Scheme);
            return Http.NoContent();
        }).RequireAuthorization(Auth.Porta);

        api.MapGet("/me", (HttpContext ctx) =>
            Http.Ok(MeDto(e.Read(c => UserRepo.Get(c, null, ctx.UserId())) ?? throw ApiException.NotFound())))
            .RequireAuthorization(Auth.Porta);

        api.MapPut("/me/lang", async (HttpContext ctx) =>
        {
            var b = await ctx.Body<LangBody>();
            var lang = Http.OneOf(b.Lang, ["en", "hu"], "lang");
            e.Read(c => UserRepo.SetLang(c, null, ctx.UserId(), lang));
            return Http.NoContent();
        }).RequireAuthorization(Auth.Porta);

        // ---- users (ADMIN) ----
        var users = api.MapGroup("/users").RequireAuthorization(Auth.Admin);

        users.MapGet("", () => Http.Ok(e.Read(c => UserRepo.All(c))));

        users.MapPost("", async (HttpContext ctx) =>
        {
            var b = await ctx.Body<UserBody>();
            var username = Http.Required(b.Username, "username", 60);
            var name = Http.Required(b.Name, "name", 60);
            var role = b.Role == null ? Auth.Porta : Http.OneOf(b.Role, [Auth.Admin, Auth.Porta], "role");
            if (string.IsNullOrEmpty(b.Password)) throw ApiException.Invalid("password");
            if (b.Password.Length < 8) throw new ApiException(400, "error.password_short");
            var hash = Auth.Hasher.HashPassword(new UserRow(), b.Password);
            var id = e.Tx((c, tx) =>
            {
                if (UserRepo.ByUsername(c, tx, username) != null) throw ApiException.Conflict("error.username_exists");
                return UserRepo.Insert(c, tx, username, name, role, hash);
            });
            e.Audit.Write(ctx.Who(), "USER_ADD", person: name, details: $"{username}, role {role}");
            return Http.Created(id);
        }).RequireAuthorization(Auth.Admin);

        users.MapPut("/{id:long}", async (long id, HttpContext ctx) =>
        {
            var b = await ctx.Body<UserBody>();
            var name = Http.Required(b.Name, "name", 60);
            var role = Http.OneOf(b.Role, [Auth.Admin, Auth.Porta], "role");
            var active = b.Active ?? throw ApiException.Invalid("active");
            var details = e.Tx((c, tx) =>
            {
                var u = UserRepo.Get(c, tx, id) ?? throw ApiException.NotFound();
                if (u.Role == Auth.Admin && u.Active && (role != Auth.Admin || !active) && UserRepo.CountActiveAdmins(c, tx) <= 1)
                    throw ApiException.Conflict("error.last_admin");
                UserRepo.Update(c, tx, id, name, role, active);
                var ch = new List<string>();
                if (u.Name != name) ch.Add(Http.Change("name", u.Name, name));
                if (u.Role != role) ch.Add(Http.Change("role", u.Role, role));
                if (u.Active != active) ch.Add(Http.Change("active", u.Active ? 1 : 0, active ? 1 : 0));
                return u.Username + (ch.Count > 0 ? ": " + string.Join("; ", ch) : "");
            });
            e.Audit.Write(ctx.Who(), "USER_EDIT", person: name, details: details);
            return Http.NoContent();
        });

        users.MapPut("/{id:long}/password", async (long id, HttpContext ctx) =>
        {
            var b = await ctx.Body<UserBody>();
            if (string.IsNullOrEmpty(b.Password)) throw ApiException.Invalid("password");
            if (b.Password.Length < 8) throw new ApiException(400, "error.password_short");
            var u = e.Read(c => UserRepo.Get(c, null, id)) ?? throw ApiException.NotFound();
            var hash = Auth.Hasher.HashPassword(u, b.Password);
            e.Read(c => UserRepo.SetPassword(c, null, id, hash));
            e.Audit.Write(ctx.Who(), "PASSWORD_SET", person: u.Name, details: u.Username);
            return Http.NoContent();
        });
    }
}
