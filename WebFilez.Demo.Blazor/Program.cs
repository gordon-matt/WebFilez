using System.Globalization;
using LogVue;
using LogVue.Data.Sqlite;
using Microsoft.AspNetCore.Localization;
using Microsoft.Extensions.FileProviders;
using Serilog;
using WebFilez;
using WebFilez.Demo;
using WebFilez.Demo.Blazor;
using WebFilez.Demo.Blazor.Components;
using WebFilez.Plugins.Video;
using WebFilez.Storage.AmazonS3;
using WebFilez.Storage.AzureBlob;
using WebFilez.Storage.AzureFiles;
using WebFilez.Storage.GoogleCloud;

const string EmbedCorsPolicy = "WebFilezEmbeds";

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddLogVue(options =>
    builder.Configuration.GetSection(LogVueOptions.SectionName).Bind(options));
builder.Services.AddLogVueSqlite();

builder.Services.AddSerilog((services, configuration) => configuration
    .MinimumLevel.Information()
    .ReadFrom.Configuration(builder.Configuration)
    .Enrich.FromLogContext()
    .WriteTo.Console()
    .WriteTo.LogVue(services));

DemoFiles.Seed(builder.Environment.ContentRootPath);

builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.Configure<RequestLocalizationOptions>(options =>
{
    var cultures = DemoCultures.All.Select(name => new CultureInfo(name)).ToList();
    options.DefaultRequestCulture = new RequestCulture("en");
    options.SupportedCultures = cultures;
    options.SupportedUICultures = cultures;
    options.RequestCultureProviders = [new CookieRequestCultureProvider()];
});

builder.Services
    .AddWebFilez(builder.Configuration)
    .AddVideo(video => video.DownloadIfMissing = true)
    .AddComponents()
    .AddAzureBlob()
    .AddAzureFiles()
    .AddAmazonS3()
    .AddGoogleCloud();

// Lets the React demo and the custom element, served from other origins, call the API.
// The upload endpoint requires the X-WebFilez header, so it has to be allowed here.
builder.Services.AddCors(options => options.AddPolicy(EmbedCorsPolicy, policy => policy
    .WithOrigins(builder.Configuration.GetSection("WebFilez:AllowedOrigins").Get<string[]>() ?? [])
    .AllowAnyHeader()
    .AllowAnyMethod()
    .WithExposedHeaders("Content-Disposition")));

var app = builder.Build();

app.UseSerilogRequestLogging();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseCors();

// The "media" root's public URL. Files are added at run time, so MapStaticAssets can't serve them.
app.UseStaticFiles(new StaticFileOptions
{
    FileProvider = new PhysicalFileProvider(Path.Combine(app.Environment.ContentRootPath, "App_Data", "media")),
    RequestPath = "/media",
});

// Emulator objects for the cloud roots. PublicBaseUrl is /azurite/{container} or /gcs/{bucket}.
app.MapEmulatorPublicFiles();

app.UseAntiforgery();

app.MapStaticAssets();

// The demo leaves the API open. In a real app, protect it:
// app.MapWebFilezApi().RequireAuthorization();
app.MapWebFilezApi().RequireCors(EmbedCorsPolicy);

// The demo leaves the log dashboard open. In a real app, protect it:
// app.MapLogVue().RequireAuthorization();
app.MapLogVue();

// After MapLogVue, so this choice wins over the dashboard's culture middleware.
app.UseRequestLocalization();

app.MapGet("/culture/{culture}", (string culture, string? returnUrl, HttpContext http) =>
{
    if (DemoCultures.All.Contains(culture, StringComparer.OrdinalIgnoreCase))
    {
        var cookieOptions = new CookieOptions
        {
            Path = "/",
            IsEssential = true,
            MaxAge = TimeSpan.FromDays(365),
            SameSite = SameSiteMode.Lax,
            Secure = http.Request.IsHttps,
        };
        http.Response.Cookies.Append(
            CookieRequestCultureProvider.DefaultCookieName,
            CookieRequestCultureProvider.MakeCookieValue(new RequestCulture(culture, culture)),
            cookieOptions);
    }

    return Results.LocalRedirect(LocalReturn(returnUrl));
});

app.MapRazorComponents<App>().AddInteractiveServerRenderMode();

app.Run();

static string LocalReturn(string? returnUrl)
{
    return string.IsNullOrEmpty(returnUrl) ||
    !returnUrl.StartsWith('/') ||
    returnUrl.StartsWith("//", StringComparison.Ordinal) ||
    returnUrl.Contains('\\', StringComparison.Ordinal)
        ? "/"
        : returnUrl;
}