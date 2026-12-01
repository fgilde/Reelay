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

    [Theory]
    [InlineData("REELAY_PASSWORD")] [InlineData("REELAY_TG_API_ID")] [InlineData("REELAY_TG_API_HASH")]
    public void MissingRequired_Throws(string missing)
    {
        var env = Env(Required); env[missing] = "  ";
        var ex = Assert.Throws<ReelayConfigException>(() => ReelayOptions.FromEnvironment(env));
        Assert.Contains(missing, ex.Message);
    }

    [Fact] public void NonNumericApiId_Throws()
    {
        var env = Env(Required); env["REELAY_TG_API_ID"] = "x1";
        Assert.Throws<ReelayConfigException>(() => ReelayOptions.FromEnvironment(env));
    }
}
