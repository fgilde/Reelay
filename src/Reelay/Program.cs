using Reelay.Core;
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

// Add services to the container.
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

var app = builder.Build();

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
