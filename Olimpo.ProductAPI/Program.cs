using AutoMapper;
using FluentValidation;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Olimpo.ProductAPI.Model.Context;
using Olimpo.ProductAPI.Model.DTOs;
using Olimpo.ProductAPI.Repository;
using Olimpo.ProductAPI.Services;
using Olimpo.ProductAPI.Validators;

var builder = WebApplication.CreateBuilder(args);

// ============================================
// CONFIGURAÇÃO DE SERVIÇOS
// ============================================

builder.Services.AddControllers();

builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.KnownNetworks.Clear();
    options.KnownProxies.Clear();
});

builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowReactApp", policy =>
    {
        // Origens extras podem vir de configuração: Cors:AllowedOrigins = "https://a.com,https://b.com"
        var extraOrigins = (builder.Configuration["Cors:AllowedOrigins"] ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        policy.WithOrigins(new[]
                {
                    "http://localhost:3000",
                    "http://localhost:5173",
                    "https://olimpo081.vercel.app"
                }.Concat(extraOrigins).ToArray())
              .AllowAnyHeader()
              .AllowAnyMethod()
              .AllowCredentials();
    });
});

// Database
var connectionString = builder.Configuration.GetConnectionString("MySQLConnectionString");
// Database:ServerVersion (ex.: "8.0.11-mysql") evita o AutoDetect, que abre uma conexão
// no startup e pode identificar errado bancos "compatíveis com MySQL" como o TiDB.
var serverVersionSetting = builder.Configuration["Database:ServerVersion"];
var serverVersion = string.IsNullOrWhiteSpace(serverVersionSetting)
    ? ServerVersion.AutoDetect(connectionString)
    : ServerVersion.Parse(serverVersionSetting);

builder.Services.AddDbContext<MySQLContext>(options =>
    options.UseMySql(connectionString, serverVersion)
);

// AutoMapper
builder.Services.AddSingleton<IMapper>(_ =>
{
    var config = new MapperConfiguration(cfg =>
    {
        cfg.AddMaps(AppDomain.CurrentDomain.GetAssemblies());
    });

    return config.CreateMapper();
});

builder.Services.AddScoped<IProductRepository, ProductRepository>();
builder.Services.AddScoped<IStockReservationRepository, StockReservationRepository>();
builder.Services.AddScoped<ICategoryRepository, CategoryRepository>();
builder.Services.AddScoped<IOrderRepository, OrderRepository>();
builder.Services.AddScoped<IEmailService, SmtpEmailService>();
builder.Services.AddHttpClient<IMercadoPagoService, MercadoPagoService>();
builder.Services.AddHttpClient();

// Validadores (FluentValidation) — antes existiam mas nunca eram usados
builder.Services.AddScoped<IValidator<CreateOrderDTO>, CreateOrderValidator>();
builder.Services.AddScoped<IValidator<UpdateOrderStatusDTO>, UpdateOrderStatusValidator>();

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddHostedService<StockReservationCleanupService>();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new Microsoft.OpenApi.Models.OpenApiInfo
    {
        Title = "Olimpo Product API",
        Version = "v1",
        Description = "API de Produtos da Loja Olimpo"
    });
    c.AddSecurityDefinition("AdminApiKey", new Microsoft.OpenApi.Models.OpenApiSecurityScheme
    {
        Name = "X-Admin-Key",
        In = Microsoft.OpenApi.Models.ParameterLocation.Header,
        Type = Microsoft.OpenApi.Models.SecuritySchemeType.ApiKey,
        Description = "Chave de administrador (Admin:ApiKey)"
    });
    c.AddSecurityRequirement(new Microsoft.OpenApi.Models.OpenApiSecurityRequirement
    {
        {
            new Microsoft.OpenApi.Models.OpenApiSecurityScheme
            {
                Reference = new Microsoft.OpenApi.Models.OpenApiReference
                {
                    Type = Microsoft.OpenApi.Models.ReferenceType.SecurityScheme,
                    Id = "AdminApiKey"
                }
            },
            Array.Empty<string>()
        }
    });
});

var app = builder.Build();

app.UseForwardedHeaders();

// ============================================
// MIDDLEWARE PIPELINE
// ============================================

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI(c =>
    {
        c.SwaggerEndpoint("/swagger/v1/swagger.json", "Olimpo Product API v1");
    });
}

app.UseHttpsRedirection();
app.UseRouting();
app.UseCors("AllowReactApp");
app.UseAuthorization();
app.MapControllers();

// Endpoint leve para monitoramento / manter o serviço acordado (GET e HEAD)
app.MapMethods("/health", new[] { "GET", "HEAD" }, () => Results.Ok(new { status = "ok" }));

app.Run();

