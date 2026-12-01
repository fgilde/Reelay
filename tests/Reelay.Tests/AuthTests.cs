public class AuthTests
{
    [Theory]
    [InlineData("geheim", "geheim", true)]
    [InlineData("geheim", "Geheim", false)]
    [InlineData("geheim", "", false)]
    [InlineData("geheim", null, false)]
    public void PasswordMatches_Cases(string e, string? p, bool ok) => Assert.Equal(ok, Auth.PasswordMatches(e, p));
}
