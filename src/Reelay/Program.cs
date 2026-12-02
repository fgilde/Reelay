using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Reelay.Core;
using Reelay.Data;
using Reelay.Telegram;
using Reelay.Components;

var builder = WebApplication.CreateBuilder(args);

ReelayOptions options;
try
{
    var env = Environment.GetEnvironmentVariables().Cast<System.Collections.DictionaryEntry>()
        .ToDictionary(e => (string)e.Key, e => (string?)e.Value);
    options = ReelayOptions.FromEnvironment(env);
    options = options with { StreamSecret = TelegramStream.LoadSecret(options.Data) };
}
catch (ReelayConfigException ex)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}
builder.Services.AddSingleton(options);
builder.Services.AddHttpClient<ILinkProbe, LinkProbe>(c => c.Timeout = TimeSpan.FromSeconds(20));
builder.Services.AddSingleton(new LibraryWriter(options.Library));
builder.Services.AddDbContext<AppDb>(o => o.UseSqlite($"Data Source={Path.Combine(options.Data, "reelay.db")}"));
builder.Services.AddHttpClient();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(sp => new JellyfinRefresher(sp.GetRequiredService<ReelayOptions>(), sp.GetRequiredService<IHttpClientFactory>().CreateClient(), sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILogger<JellyfinRefresher>>()));
builder.Services.AddHostedService(sp => sp.GetRequiredService<JellyfinRefresher>());
builder.Services.AddScoped<PostProcessor>();
builder.Services.AddScoped<LinkChecker>();
builder.Services.AddHostedService<LinkCheckService>();
builder.Services.AddSingleton<ITelegramGateway, WTelegramGateway>();
builder.Services.AddSingleton<Ingest>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<Ingest>());
builder.Services.AddScoped<ChatService>();

// keys in the data volume, so the 30-day login cookie survives container restarts
builder.Services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(options.Data, "keys")));
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(o =>
    {
        o.LoginPath = "/login";
        o.AccessDeniedPath = "/login";
        o.ExpireTimeSpan = TimeSpan.FromDays(30);
        o.SlidingExpiration = true;
        o.Cookie.Name = "Reelay.Auth";
    });
builder.Services.AddAuthorization();
builder.Services.AddCascadingAuthenticationState();

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

var app = builder.Build();
if (options.PublicUrl is null) app.Logger.LogWarning("REELAY_PUBLIC_URL is not set: video files posted in Telegram are skipped");

Directory.CreateDirectory(options.Data);
using (var scope = app.Services.CreateScope())
    scope.ServiceProvider.GetRequiredService<AppDb>().Database.EnsureCreated();

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();

app.MapStaticAssets();

// ponytail: one global gate serializes failed logins (~1 guess/s total); per-IP lockout if exposed beyond LAN
var failedLoginGate = new SemaphoreSlim(1, 1);
// form binding makes both endpoints require a valid antiforgery token (UseAntiforgery)
app.MapPost("/auth/login", async (HttpContext ctx, [FromForm] string? password) =>
{
    if (!Auth.PasswordMatches(options.Password, password))
    {
        await failedLoginGate.WaitAsync();
        try { await Task.Delay(1000); }
        finally { failedLoginGate.Release(); }
        return Results.Redirect("/login?error=1");
    }
    var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, "reelay")], CookieAuthenticationDefaults.AuthenticationScheme);
    await ctx.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));
    return Results.Redirect("/");
});
app.MapPost("/auth/logout", async (HttpContext ctx, IFormCollection form) => // form binding = antiforgery check
{
    await ctx.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    return Results.Redirect("/login");
});

// Jellyfin plays the .strm files of Telegram videos from here; the key in the URL stands in for the login
app.MapMethods("/stream/{chatId:long}/{msgId:int}", ["GET", "HEAD"], async (long chatId, int msgId, string? k, ITelegramGateway tg) =>
    TelegramStream.Valid(options, chatId, msgId, k) && tg is WTelegramGateway { IsConnected: true } w
        && await w.OpenVideoAsync(chatId, msgId) is { } v
        ? Results.Stream(v.Stream, v.Mime, enableRangeProcessing: true) : Results.NotFound());

app.MapGet("/debug/raw/{chatId:long}", async (long chatId, int from, int? count, ITelegramGateway tg) =>
    tg is WTelegramGateway w ? Results.Text(await w.RawAsync(chatId, from, count ?? 10)) : Results.NotFound())
    .RequireAuthorization();

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();
return 0;
