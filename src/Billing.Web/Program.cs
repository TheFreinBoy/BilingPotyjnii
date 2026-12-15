using Microsoft.AspNetCore.HttpOverrides;
using System.Globalization;
using System.Reflection;
using Billing.Core.Notifications;
using Billing.Infrastructure;
using Billing.Infrastructure.Adapters;
using Billing.Infrastructure.Data;
using Billing.Web.Infrastructure;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Localization;
using Microsoft.OpenApi;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;

// ---------- Рівні бізнес-логіки та зберігання даних ----------
builder.Services.AddBilling(config.GetConnectionString("Billing") ?? "Data Source=billing.db");
// Web Push (PWA): ключі VAPID з Push__VapidPublicKey/Push__VapidPrivateKey/Push__Subject або згенеровані в БД.
builder.Services.AddWebPush(config.GetSection("Push").Get<Billing.Infrastructure.Adapters.WebPushOptions>() ?? new());
builder.Services.AddSingleton<WebPushQueue>();
builder.Services.AddSingleton<Billing.Core.Notifications.IWebPushQueue>(sp => sp.GetRequiredService<WebPushQueue>());
builder.Services.AddHostedService<WebPushDispatcher>();
builder.Services.Configure<GatewayOptions>(config.GetSection("Gateway"));
builder.Services.Configure<PaymentsOptions>(config.GetSection("Payments"));
builder.Services.Configure<LiqPayOptions>(config.GetSection("LiqPay"));
builder.Services.AddSingleton(sp =>
{
    // Шаблони сповіщень зберігаються в конфігурації (Spec #18); значення з appsettings перекривають типові.
    var templates = new NotificationTemplates();
    foreach (var section in config.GetSection("NotificationTemplates").GetChildren())
        templates.Items[section.Key] = new NotificationTemplate(
            section["Title"] ?? section.Key, section["Body"] ?? "", bool.TryParse(section["Sms"], out var sms) && sms);
    return templates;
});

// ---------- Рівень представлення ----------
// Кирилиця в HTML без перетворення на &#x...; (менший розмір сторінок).
builder.Services.Configure<Microsoft.Extensions.WebEncoders.WebEncoderOptions>(o =>
    o.TextEncoderSettings = new System.Text.Encodings.Web.TextEncoderSettings(System.Text.Unicode.UnicodeRanges.All));
builder.Services.AddSingleton<Text>();
builder.Services.AddSingleton<Billing.Core.Notifications.ITextLocalizer, TextLocalizer>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<SignInHelper>();
builder.Services.AddScoped<SecurityStampValidator>();

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(o =>
    {
        o.Cookie.Name = "billing.auth";
        o.Cookie.HttpOnly = true;
        o.Cookie.SameSite = SameSiteMode.Strict;
        o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        o.LoginPath = "/Account/Login";
        o.AccessDeniedPath = "/Account/Denied";
        o.ExpireTimeSpan = TimeSpan.FromHours(8);
        o.SlidingExpiration = true;
        o.EventsType = typeof(SecurityStampValidator);
    });
builder.Services.AddAuthorizationBuilder()
    .AddPolicy(Policies.Subscriber, p => p.RequireRole("Subscriber"))
    .AddPolicy(Policies.Staff, p => p.RequireRole("Support", "Admin"))
    .AddPolicy(Policies.Admin, p => p.RequireRole("Admin"));

// NFR-P-1: стиснення текстових відповідей (HTML, CSS, JS, SVG, JSON) — Brotli або Gzip.
builder.Services.AddResponseCompression(o =>
{
    o.EnableForHttps = true;
    o.Providers.Add<Microsoft.AspNetCore.ResponseCompression.BrotliCompressionProvider>();
    o.Providers.Add<Microsoft.AspNetCore.ResponseCompression.GzipCompressionProvider>();
    o.MimeTypes = Microsoft.AspNetCore.ResponseCompression.ResponseCompressionDefaults.MimeTypes.Concat(["image/svg+xml"]);
});
builder.Services.Configure<Microsoft.AspNetCore.ResponseCompression.BrotliCompressionProviderOptions>(o => o.Level = System.IO.Compression.CompressionLevel.Fastest);
builder.Services.Configure<Microsoft.AspNetCore.ResponseCompression.GzipCompressionProviderOptions>(o => o.Level = System.IO.Compression.CompressionLevel.Fastest);

builder.Services.AddRazorPages(o =>
{
    o.Conventions.AuthorizeFolder("/Cabinet", Policies.Subscriber);
    o.Conventions.AuthorizeFolder("/Support", Policies.Staff);
    o.Conventions.AuthorizeFolder("/Admin", Policies.Admin);
});
builder.Services.AddControllers(o => o.Filters.Add<ApiExceptionFilter>())
    .AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter()));

builder.Services.Configure<RequestLocalizationOptions>(o =>
{
    var cultures = Text.Cultures.Select(c => new CultureInfo(c)).ToList();
    o.DefaultRequestCulture = new RequestCulture(Text.DefaultCulture);
    o.SupportedCultures = cultures;
    o.SupportedUICultures = cultures;
    o.RequestCultureProviders = [new CookieRequestCultureProvider(), new QueryStringRequestCultureProvider()];
});

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(o =>
{
    o.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "Білінг Потужний API",
        Version = "v1",
        Description = "REST/JSON API білінгової системи мобільного оператора: залишки, інвойси, тарифікація трафіку, платежі, повернення коштів.",
    });
    o.AddSecurityDefinition("ApiKey", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = ApiKeyAttribute.Header,
        Description = "Ключ зовнішньої системи (мережевий елемент, термінальний сервіс).",
    });
    var xml = Path.Combine(AppContext.BaseDirectory, $"{Assembly.GetExecutingAssembly().GetName().Name}.xml");
    if (File.Exists(xml)) o.IncludeXmlComments(xml);
    o.DocInclusionPredicate((_, api) => api.RelativePath?.StartsWith("api/") == true);
});

var app = builder.Build();

// За реверс-проксі (nginx на тому ж сервері): справжня схема (https) та IP клієнта з X-Forwarded-*.
app.UseForwardedHeaders(new ForwardedHeadersOptions
{
    ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
});

using (var scope = app.Services.CreateScope())
    await DbSeeder.SeedAsync(scope.ServiceProvider.GetRequiredService<BillingDbContext>(), TimeProvider.System);

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
    // Поза розробкою — лише HTTPS: HSTS + перенаправлення з HTTP.
    app.UseHsts();
    app.UseHttpsRedirection();
}
else
{
    app.UseExceptionHandler("/Error");
}

app.Use(async (ctx, next) =>
{
    var h = ctx.Response.Headers;
    h["X-Content-Type-Options"] = "nosniff";
    h["X-Frame-Options"] = "DENY";
    h["Referrer-Policy"] = "same-origin";
    if (!ctx.Request.Path.StartsWithSegments("/swagger"))
        h["Content-Security-Policy"] = "default-src 'self'; img-src 'self' data:; style-src 'self' 'unsafe-inline'; script-src 'self'; frame-ancestors 'none'; form-action 'self'";
    await next();
});
app.UseMiddleware<MonitoringMiddleware>();
app.UseResponseCompression();
app.UseStaticFiles();
app.UseRequestLocalization();
app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();

app.UseSwagger(o => o.RouteTemplate = "swagger/{documentName}/swagger.json");
app.UseSwaggerUI(o =>
{
    o.SwaggerEndpoint("/swagger/v1/swagger.json", "Billing API v1");
    o.DocumentTitle = "Білінг Потужний API";
});

app.MapRazorPages();
app.MapControllers();
app.MapGet("/health", async (BillingDbContext db) =>
    await db.Database.CanConnectAsync() ? Results.Ok(new { status = "ok", db = "ok" }) : Results.Problem("Database unavailable", statusCode: 503));

app.Run();

/// <summary>Точка входу (для інтеграційних тестів WebApplicationFactory).</summary>
public partial class Program;
