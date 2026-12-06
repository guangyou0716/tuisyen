using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using Microsoft.JSInterop;
using Tuisyen.Demo;
using Tuisyen.Demo.Centre;
using Tuisyen.Demo.Localization;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");
builder.Services.AddSingleton<DemoCentre>();

var host = builder.Build();

// The language wwwroot/js/lang.js picked (stored choice, else the browser's), checked again here; set before RunAsync
// so the matching satellite resources (ms / zh-Hans) are loaded with the app.
var js = (IJSInProcessRuntime)host.Services.GetRequiredService<IJSRuntime>();
DemoCultures.Apply(js.Invoke<string?>("tuisyenDemo.lang"));

host.Services.GetRequiredService<DemoCentre>().RestoreUser();
await host.RunAsync();
