namespace Reelay.Tests;

public class ReelayOptionsTests
{
    static Dictionary<string, string?> Env(params (string k, string? v)[] kv) =>
        kv.ToDictionary(x => x.k, x => x.v);
    static readonly (string, string?)[] Required =
        [("REELAY_PASSWORD", "pw"), ("REELAY_TG_API_ID", "123"), ("REELAY_TG_API_HASH", "abc")];

    [Fact] public void Defaults()
    {
        var o = ReelayOptions.FromEnvironment(Env(Required));
        Assert.Equal("/library", o.Library);
        Assert.Equal("/data", o.Data);
        Assert.Null(o.JellyfinUrl);
    }

    [Fact] public void MissingPassword_Throws()
    {
        var env = Env(Required); env["REELAY_PASSWORD"] = "  ";
        Assert.Contains("REELAY_PASSWORD", Assert.Throws<ReelayConfigException>(() => ReelayOptions.FromEnvironment(env)).Message);
    }

    [Fact] public void TelegramApi_Optional() // can be entered on the Einstellungen page instead
    {
        var o = ReelayOptions.FromEnvironment(Env(("REELAY_PASSWORD", "pw")));
        Assert.Null(o.TgApiId);
        Assert.Null(o.TgApiHash);
    }

    [Fact] public void Settings_SavedOverridesWinOverEnv_AndApplyLive()
    {
        var data = Path.Combine(Path.GetTempPath(), "reelay-opt-" + Guid.NewGuid().ToString("N"));
        try
        {
            var env = Env([.. Required, ("REELAY_DATA", data), ("REELAY_JELLYFIN_URL", "http://jf")]);
            var o = ReelayOptions.FromEnvironment(ReelayOptions.WithOverrides(env));
            o.Save(env, new Dictionary<string, string?>
            {
                ["REELAY_PASSWORD"] = "pw", ["REELAY_TG_API_ID"] = "123", ["REELAY_TG_API_HASH"] = "abc",
                ["REELAY_JELLYFIN_URL"] = "http://jf", ["REELAY_PUBLIC_URL"] = "http://reelay:8080/",
            });
            Assert.Equal("http://reelay:8080", o.PublicUrl); // live
            Assert.Equal("{\"REELAY_PUBLIC_URL\":\"http://reelay:8080/\"}", File.ReadAllText(ReelayOptions.OverridesPath(data))); // only what differs
            Assert.Equal("http://reelay:8080", ReelayOptions.FromEnvironment(ReelayOptions.WithOverrides(env)).PublicUrl); // after restart

            Assert.Throws<ReelayConfigException>(() => o.Save(env, new Dictionary<string, string?> { ["REELAY_PASSWORD"] = "" }));
            Assert.Equal("pw", o.Password); // invalid input changes nothing
        }
        finally { if (Directory.Exists(data)) Directory.Delete(data, true); }
    }

    [Fact] public void NonNumericApiId_Throws()
    {
        var env = Env(Required); env["REELAY_TG_API_ID"] = "x1";
        Assert.Throws<ReelayConfigException>(() => ReelayOptions.FromEnvironment(env));
    }
}
