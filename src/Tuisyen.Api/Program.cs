using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Tuisyen.Api;
using Tuisyen.Api.Catalog;
using Tuisyen.Api.Classes;
using Tuisyen.Api.Components;
using Tuisyen.Api.Data;
using Tuisyen.Api.Enrolments;
using Tuisyen.Api.Hosting;
using Tuisyen.Api.Localization;
using Tuisyen.Api.Parents;
using Tuisyen.Api.Sessions;
using Tuisyen.Api.Staff;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("Tuisyen")
    ?? throw new InvalidOperationException("Set ConnectionStrings:Tuisyen (for example with the ConnectionStrings__Tuisyen environment variable).");

builder.Services.AddDbContext<TuisyenDb>(o => o.UseNpgsql(connectionString).UseSnakeCaseNamingConvention());
builder.Services.AddScoped<ClassService>();
builder.Services.AddScoped<CatalogAdmin>();
builder.Services.AddScoped<StudentService>();
builder.Services.AddScoped<EnrolmentService>();
builder.Services.AddScoped<StudentAdmin>();
builder.Services.AddOptions<OfferOptions>()
    .Bind(builder.Configuration.GetSection("Offers"))
    .Validate(o => o.Hours is >= 1 and <= 336 && o.SweepSeconds >= 0, "Offers:Hours must be 1 to 336 and Offers:SweepSeconds 0 or more.")
    .ValidateOnStart();
builder.Services.AddHostedService<OfferSweeper>();
builder.Services.AddScoped<SessionService>();
builder.Services.AddOptions<MakeUpSettings>()
    .Bind(builder.Configuration.GetSection("MakeUp"))
    .Validate(o => o.CreditDays is >= 1 and <= 365, "MakeUp:CreditDays must be 1 to 365.")
    .ValidateOnStart();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddParentCodes(builder.Configuration);
builder.Services.AddStaffAuth(builder.Configuration);
builder.Services.AddReverseProxySupport(builder.Configuration);
builder.Services.AddLocalization();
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

app.UseReverseProxySupport(); // before anything reads the caller's address or scheme (sign-in limit, Secure cookie)
app.UseRequestLocalization(CentreCultures.Options()); // first, so error answers use the language too
app.UseExceptionHandler();
app.UseStatusCodePages();

if (app.Configuration.GetValue<bool>("Database:MigrateOnStartup"))
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<TuisyenDb>();
    await db.Database.MigrateAsync();
    var demo = app.Configuration.GetValue<bool>("Seed:Demo");
    if (demo)
    {
        await DemoSeed.RunAsync(db, CentreClock.Today(app.Services.GetRequiredService<TimeProvider>()));
    }

    await StaffSeed.RunAsync(scope.ServiceProvider, app.Configuration, demo, app.Logger);
}

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseAuthentication();
app.UseAuthorization();
app.UseApiAntiforgery();
app.UseAntiforgery();
app.MapStaticAssets().AllowAnonymous();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();

app.MapGet("/health", () => TypedResults.Ok(new { status = "ok" })).ExcludeFromDescription().AllowAnonymous();
app.MapAuthEndpoints();
app.MapCultureEndpoint();
app.MapStaffAdminEndpoints();
app.MapCatalogEndpoints();
app.MapClassEndpoints();
app.MapEnrolmentEndpoints();
app.MapSessionEndpoints();
app.MapParentEndpoints();

await app.RunAsync();

/// <summary>Entry point; public so integration tests can host the app.</summary>
public partial class Program;
