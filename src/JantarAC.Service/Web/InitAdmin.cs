using JantarAC.Service.Data;

namespace JantarAC.Service.Web;

/// <summary>`JantarAC.Service.exe init-admin &lt;username&gt;` (spec section 14).</summary>
public static class InitAdmin
{
    /// <param name="readPassword">Asks for a password with the given prompt; null at end of input.</param>
    /// <returns>0 created, 1 username exists, 2 no input or invalid username.</returns>
    public static int Run(string username, AppConfig cfg, Func<string, string?> readPassword, TextWriter output)
    {
        username = username.Trim();
        if (username.Length is 0 or > 60)
        {
            output.WriteLine("Invalid username (1-60 characters).");
            return 2;
        }
        var db = new Db(cfg.Database);
        db.Migrate();
        var rooms = db.LoadRooms(Path.Combine(cfg.ProgramDir, "rooms.txt"));
        if (rooms < 0) output.WriteLine("Warning: rooms.txt is missing or empty; the room list is empty.");

        using (var c = db.Open())
        {
            if (UserRepo.ByUsername(c, null, username) != null)
            {
                output.WriteLine($"User '{username}' already exists.");
                return 1;
            }
        }

        string password;
        while (true)
        {
            var p1 = readPassword("Password: ");
            if (p1 == null) return 2;
            var p2 = readPassword("Repeat password: ");
            if (p2 == null) return 2;
            if (p1.Length < 8) { output.WriteLine("The password must have at least 8 characters."); continue; }
            if (p1 != p2) { output.WriteLine("The passwords are not equal."); continue; }
            password = p1;
            break;
        }

        using (var c = db.Open())
        {
            var hash = Auth.Hasher.HashPassword(new UserRow(), password);
            UserRepo.Insert(c, null, username, username, Auth.Admin, hash, "en");
        }
        output.WriteLine($"Administrator '{username}' created.");
        return 0;
    }

    /// <summary>Console input with masked echo (plain line when input is redirected).</summary>
    public static string? ReadConsolePassword(string prompt)
    {
        Console.Write(prompt);
        if (Console.IsInputRedirected) return Console.ReadLine();
        var sb = new System.Text.StringBuilder();
        while (true)
        {
            var k = Console.ReadKey(intercept: true);
            if (k.Key == ConsoleKey.Enter) { Console.WriteLine(); return sb.ToString(); }
            if (k.Key == ConsoleKey.Backspace) { if (sb.Length > 0) sb.Length--; }
            else if (!char.IsControl(k.KeyChar)) sb.Append(k.KeyChar);
        }
    }
}
