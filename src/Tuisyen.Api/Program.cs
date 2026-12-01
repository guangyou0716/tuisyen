using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Tuisyen.Api;
using Tuisyen.Api.Catalog;
using Tuisyen.Api.Classes;
using Tuisyen.Api.Components;
using Tuisyen.Api.Data;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("Tuisyen")
    ?? throw new InvalidOperationException("Set ConnectionStrings:Tuisyen (for example with the ConnectionStrings__Tuisyen environment variable).");

builder.Services.AddDbContext<TuisyenDb>(o => o.UseNpgsql(connectionString).UseSnakeCaseNamingConvention());
builder.Services.AddScoped<ClassService>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<BadRequestHandler>();
// Throw on unreadable bodies in every environment, so BadRequestHandler can say what was wrong.
builder.Services.Configure<RouteHandlerOptions>(o => o.ThrowOnBadRequest = true);
builder.Services.AddOpenApi();
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
    o.SerializerOptions.Converters.Add(new TimeOnlyHhMmConverter());
});

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();

if (app.Configuration.GetValue<bool>("Database:MigrateOnStartup"))
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<TuisyenDb>();
    await db.Database.MigrateAsync();
    if (app.Configuration.GetValue<bool>("Seed:Demo"))
    {
        await DemoSeed.RunAsync(db, CentreClock.Today(app.Services.GetRequiredService<TimeProvider>()));
    }
}

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseAntiforgery();
app.MapStaticAssets();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();

app.MapGet("/health", () => TypedResults.Ok(new { status = "ok" })).ExcludeFromDescription();
app.MapCatalogEndpoints();
app.MapClassEndpoints();

await app.RunAsync();

/// <summary>Entry point; public so integration tests can host the app.</summary>
public partial class Program;
