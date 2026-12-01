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

// Add services to the container.
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

var app = builder.Build();

Directory.CreateDirectory(options.Data);
using (var scope = app.Services.CreateScope())
    scope.ServiceProvider.GetRequiredService<AppDb>().Database.EnsureCreated();

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseAntiforgery();

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();
return 0;
