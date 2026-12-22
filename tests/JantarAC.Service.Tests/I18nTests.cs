using System.Text.Json;
using System.Text.RegularExpressions;
using JantarAC.Service.Tests.Web;

namespace JantarAC.Service.Tests;

public class I18nTests
{
    private static Dictionary<string, string> Load(string lang) =>
        JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(TestApp.WebRoot(), "i18n", lang + ".json")))!;

    [Fact]
    public void Hungarian_has_every_english_key_except_log_and_action()
    {
        var en = Load("en");
        var hu = Load("hu");
        var missing = en.Keys.Where(k => !k.StartsWith("log.") && !k.StartsWith("action.") && !hu.ContainsKey(k)).ToList();
        Assert.Empty(missing);
        Assert.All(hu.Values, v => Assert.False(string.IsNullOrWhiteSpace(v)));
    }

    [Fact]
    public void Log_page_keys_exist_in_english()
    {
        var en = Load("en");
        var js = File.ReadAllText(Path.Combine(TestApp.WebRoot(), "js", "adm-log.js"));
        var keys = Regex.Matches(js, @"tEn\('([a-z_.]+)'").Select(m => m.Groups[1].Value).Where(k => !k.EndsWith('.')).Distinct().ToList();
        Assert.NotEmpty(keys);
        var missingKeys = keys.Where(k => !en.ContainsKey(k)).ToList();
        Assert.Empty(missingKeys);
        var actions = Regex.Matches(Regex.Match(js, @"const ACTIONS = \[(.*?)\];", RegexOptions.Singleline).Groups[1].Value, @"'([A-Z_]+)'")
            .Select(m => m.Groups[1].Value).ToList();
        Assert.NotEmpty(actions);
        var missingActions = actions.Where(a => !en.ContainsKey("action." + a)).ToList();
        Assert.Empty(missingActions);
        Assert.All(new[] { "log.source.event", "log.source.audit", "log.source.all" }, k => Assert.True(en.ContainsKey(k)));
    }

    [Fact]
    public void Every_event_code_of_the_log_filter_and_the_red_list_has_a_text()
    {
        var en = Load("en");
        string Js(string file) => File.ReadAllText(Path.Combine(TestApp.WebRoot(), "js", file));
        static int[] Codes(string js, string pattern) =>
            Regex.Match(js, pattern).Groups[1].Value.Split(',').Select(s => int.Parse(s.Trim())).ToArray();

        int[] filter = Codes(Js("adm-log.js"), @"EVENT_CODES = \[([\d, ]+)\]");
        int[] red = Codes(Js("frontdesk.js"), @"\[([\d, ]+)\]\.includes\(e\.code\)");

        Assert.Equal([1, 2, 3, 13, 14, 16, 20, 22, 23, 24, 37, 41], filter);
        Assert.Equal([13, 14, 16, 37, 41], red);
        Assert.All(filter, c => Assert.True(en.ContainsKey("event." + c)));
    }

    [Fact]
    public void Placeholders_match_between_languages()
    {
        var en = Load("en");
        var hu = Load("hu");
        static string P(string s) => string.Join(",", Regex.Matches(s, @"\{(\w+)\}").Select(m => m.Groups[1].Value).OrderBy(x => x));
        Assert.Empty(en.Where(kv => hu.TryGetValue(kv.Key, out var h) && P(h) != P(kv.Value)).Select(kv => kv.Key));
    }
}
