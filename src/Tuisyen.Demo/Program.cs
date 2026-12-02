using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using Tuisyen.Demo;
using Tuisyen.Demo.Centre;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");
builder.Services.AddSingleton<DemoCentre>();

var host = builder.Build();
host.Services.GetRequiredService<DemoCentre>().RestoreUser();
await host.RunAsync();
