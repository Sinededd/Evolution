using Evolution.Server;
using Evolution.Shared;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSignalR();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<LobbyService>();

const string developmentClient = "DevelopmentClient";
if (builder.Environment.IsDevelopment())
{
    builder.Services.AddCors(options => options.AddPolicy(developmentClient, policy => policy
        .WithOrigins("http://localhost:5088", "https://localhost:7055")
        .AllowAnyHeader()
        .WithMethods("GET", "POST", "DELETE")
        .AllowCredentials()));
}

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.UseCors(developmentClient);
}

app.MapStaticAssets();
app.MapHub<GameHub>(GameHubRoutes.Game);

app.MapFallbackToFile("index.html");

app.Run();
