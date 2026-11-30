using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using Microsoft.JSInterop;
using Evolution;
using Evolution.Services;
using Evolution.Shared;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

builder.Services.AddScoped(sp => new HttpClient { BaseAddress = new Uri(builder.HostEnvironment.BaseAddress) });

var serverAddress = builder.Configuration["GameServerUrl"] ?? builder.HostEnvironment.BaseAddress;
var hubAddress = new Uri(new Uri(serverAddress), GameHubRoutes.Game);
builder.Services.AddScoped(sp => new GameClient(hubAddress, sp.GetRequiredService<IJSRuntime>()));

await builder.Build().RunAsync();
