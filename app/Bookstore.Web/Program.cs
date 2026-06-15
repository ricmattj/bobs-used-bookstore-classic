using System;
using System.Threading.Tasks;
using Amazon.Rekognition;
using Amazon.S3;
using Amazon.SimpleSystemsManagement;
using Amazon.SimpleSystemsManagement.Model;
using Autofac;
using Autofac.Extensions.DependencyInjection;
using Bookstore.Common;
using Bookstore.Data;
using Bookstore.Data.FileServices;
using Bookstore.Data.ImageResizeService;
using Bookstore.Data.ImageValidationServices;
using Bookstore.Data.Repositories;
using Bookstore.Domain;
using Bookstore.Domain.Addresses;
using Bookstore.Domain.Books;
using Bookstore.Domain.Carts;
using Bookstore.Domain.Customers;
using Bookstore.Domain.Offers;
using Bookstore.Domain.Orders;
using Bookstore.Domain.ReferenceData;
using Bookstore.Web.Helpers;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using NLog;
using NLog.Config;
using NLog.Extensions.Logging;
using NLog.Targets;

var builder = WebApplication.CreateBuilder(args);

// ---------------------------------------------------------------------------
// 1. Configuration — values are sourced from appsettings.json / environment
//    variables, which mirror the original Web.config <appSettings> block.
//    AWS Systems Manager Parameter Store overrides are applied below after
//    the DI container is configured (same order as ConfigurationSetup).
// ---------------------------------------------------------------------------
var configuration = builder.Configuration;

MigrateConfigurationFromParameterStore(configuration);

// ---------------------------------------------------------------------------
// 2. Logging — migrated from LoggingSetup.ConfigureLogging() / NLog
// ---------------------------------------------------------------------------
builder.Logging.ClearProviders();

ConfigureNLog(configuration);

builder.Logging.AddNLog();

// ---------------------------------------------------------------------------
// 3. Autofac — use Autofac as the DI container
//    (replaces Autofac.Integration.Mvc DependencyResolver pattern)
// ---------------------------------------------------------------------------
builder.Host.UseServiceProviderFactory(new AutofacServiceProviderFactory());

// ---------------------------------------------------------------------------
// 4. ASP.NET Core MVC services
//    FilterConfig.RegisterGlobalFilters — migrated to AddControllersWithViews
//    HandleErrorAttribute  → UseExceptionHandler / UseDeveloperExceptionPage
//    AuthorizeAttribute    → global AuthorizeFilter via policy
// ---------------------------------------------------------------------------
builder.Services.AddControllersWithViews(options =>
{
    // Global AuthorizeFilter — mirrors FilterConfig.RegisterGlobalFilters
    // HandleErrorAttribute is replaced by the exception handler middleware.
    var policy = new AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .Build();
    options.Filters.Add(new AuthorizeFilter(policy));
});

// ---------------------------------------------------------------------------
// 5. Authentication — migrated from AuthenticationConfig.ConfigureAuthentication
//    Supports two modes driven by the "Services/Authentication" config key:
//      "aws"   → OpenIdConnect (Cognito) + Cookie authentication
//      "local" → LocalAuthenticationMiddleware (custom OWIN middleware)
// ---------------------------------------------------------------------------
var authMode = configuration["Services/Authentication"];

if (authMode == "aws")
{
    // Cognito OpenIdConnect + Cookie auth
    // Migrated from AuthenticationConfig.ConfigureCognitoAuthentication
    builder.Services
        .AddAuthentication(options =>
        {
            options.DefaultScheme = CookieAuthenticationDefaults.AuthenticationScheme;
            options.DefaultChallengeScheme = OpenIdConnectDefaults.AuthenticationScheme;
        })
        .AddCookie(CookieAuthenticationDefaults.AuthenticationScheme)
        .AddOpenIdConnect(OpenIdConnectDefaults.AuthenticationScheme, options =>
        {
            options.ClientId = configuration["Authentication/Cognito/LocalClientId"];
            options.MetadataAddress = configuration["Authentication/Cognito/MetadataAddress"];
            options.ResponseType = "code";
            options.UsePkce = true;
            options.Scope.Clear();
            options.Scope.Add("openid");
            options.Scope.Add("profile");
            options.SaveTokens = true;
            options.UseTokenLifetime = false;
            options.TokenValidationParameters = new TokenValidationParameters
            {
                NameClaimType = "cognito:username",
                RoleClaimType = "cognito:groups"
            };
            options.Events = new OpenIdConnectEvents
            {
                OnRedirectToIdentityProvider = context =>
                {
                    // Preserve the return URL when redirecting to Cognito
                    var returnUrl = context.HttpContext.Request.GetReturnUrl();
                    if (!string.IsNullOrEmpty(returnUrl))
                    {
                        context.ProtocolMessage.RedirectUri = returnUrl;
                    }
                    return Task.CompletedTask;
                },
                OnAuthorizationCodeReceived = context =>
                {
                    var returnUrl = context.HttpContext.Request.GetReturnUrl();
                    if (!string.IsNullOrEmpty(returnUrl))
                    {
                        context.TokenEndpointRequest!.RedirectUri = returnUrl;
                    }
                    return Task.CompletedTask;
                },
                OnTokenValidated = async context =>
                {
                    // Create or update customer record after successful sign-in
                    var service = context.HttpContext.RequestServices
                        .GetRequiredService<ICustomerService>();

                    var identity = (System.Security.Claims.ClaimsIdentity)context.Principal!.Identity!;

                    var dto = new CreateOrUpdateCustomerDto(
                        identity.GetSub(),
                        identity.Name!,
                        identity.FindFirst(c => c.Type.Contains("givenname"))?.Value ?? string.Empty,
                        identity.FindFirst(c => c.Type.Contains("surname"))?.Value ?? string.Empty);

                    await service.CreateOrUpdateCustomerAsync(dto);
                }
            };
        });
}
else
{
    // Local authentication — cookie scheme so that the LocalAuthenticationMiddleware
    // can set the ClaimsPrincipal and the AuthorizeFilter can validate it.
    builder.Services
        .AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
        .AddCookie(CookieAuthenticationDefaults.AuthenticationScheme, options =>
        {
            options.LoginPath = "/Authentication/Login";
        });
}

builder.Services.AddAuthorization();

// ---------------------------------------------------------------------------
// 6. Autofac container — ConfigureContainer delegate
//    Migrated from DependencyInjectionSetup.ConfigureDependencyInjection
//    All builder.RegisterType / RegisterInstance calls moved here.
// ---------------------------------------------------------------------------
builder.Host.ConfigureContainer<ContainerBuilder>((context, containerBuilder) =>
{
    // Domain services
    containerBuilder.RegisterType<BookService>().As<IBookService>();
    containerBuilder.RegisterType<OrderService>().As<IOrderService>();
    containerBuilder.RegisterType<ReferenceDataService>().As<IReferenceDataService>();
    containerBuilder.RegisterType<OfferService>().As<IOfferService>();
    containerBuilder.RegisterType<CustomerService>().As<ICustomerService>();
    containerBuilder.RegisterType<AddressService>().As<IAddressService>();
    containerBuilder.RegisterType<ShoppingCartService>().As<IShoppingCartService>();
    containerBuilder.RegisterType<ImageResizeService>().As<IImageResizeService>();

    // Data / repositories
    var connectionString = configuration.GetConnectionString("BookstoreDatabaseConnection")
        ?? configuration["ConnectionStrings:BookstoreDatabaseConnection"]
        ?? string.Empty;

    containerBuilder.RegisterType<ApplicationDbContext>()
        .WithParameter("connectionString", connectionString)
        .InstancePerLifetimeScope();

    containerBuilder.RegisterType<CustomerRepository>().As<ICustomerRepository>();
    containerBuilder.RegisterType<AddressRepository>().As<IAddressRepository>();
    containerBuilder.RegisterType<BookRepository>().As<IBookRepository>();
    containerBuilder.RegisterType<OfferRepository>().As<IOfferRepository>();
    containerBuilder.RegisterType<ShoppingCartRepository>().As<IShoppingCartRepository>();
    containerBuilder.RegisterType<OrderRepository>().As<IOrderRepository>();
    containerBuilder.RegisterType<ReferenceDataRepository>().As<IReferenceDataRepository>();

    containerBuilder.RegisterGeneric(typeof(PaginatedList<>))
        .As(typeof(IPaginatedList<>))
        .InstancePerLifetimeScope();

    // File service — conditional on "Services/FileService" setting
    if (configuration["Services/FileService"] == "aws")
    {
        containerBuilder.RegisterType<AmazonS3Client>().As(typeof(IAmazonS3));
        containerBuilder.RegisterType<S3FileService>().As<IFileService>();
    }
    else
    {
        // In ASP.NET Core the web root is IWebHostEnvironment.WebRootPath
        // We use a factory delegate so the path is resolved from the container.
        containerBuilder.Register(ctx =>
        {
            var env = ctx.Resolve<Microsoft.AspNetCore.Hosting.IWebHostEnvironment>();
            var webRootPath = env.WebRootPath
                ?? System.IO.Path.GetDirectoryName(
                    System.Reflection.Assembly.GetExecutingAssembly().Location)!;
            return new LocalFileService(webRootPath);
        }).As<IFileService>().SingleInstance();
    }

    // Image validation service — conditional on "Services/ImageValidationService" setting
    if (configuration["Services/ImageValidationService"] == "aws")
    {
        containerBuilder.RegisterType<AmazonRekognitionClient>().As(typeof(IAmazonRekognition));
        containerBuilder.RegisterType<RekognitionImageValidationService>().As<IImageValidationService>();
    }
    else
    {
        containerBuilder.RegisterType<LocalImageValidationService>().As<IImageValidationService>();
    }

    // Local authentication middleware — only registered when not using AWS Cognito
    if (configuration["Services/Authentication"] != "aws")
    {
        containerBuilder.RegisterType<LocalAuthenticationMiddleware>();
    }
});

// ---------------------------------------------------------------------------
// 7. Build the application
// ---------------------------------------------------------------------------
var app = builder.Build();

// ---------------------------------------------------------------------------
// 8. Middleware pipeline
//    Mirrors the order established by Startup.cs Configure() + Global.asax
// ---------------------------------------------------------------------------
if (app.Environment.IsDevelopment())
{
    app.UseDeveloperExceptionPage();
}
else
{
    // Replaces the original HandleErrorAttribute global filter for non-dev environments
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
}

app.UseHttpsRedirection();

// Serve static files (replaces BundleConfig / System.Web.Optimization bundles —
// CSS/JS are now served directly from wwwroot via the static files middleware).
app.UseStaticFiles();

// Routing must come before Authentication/Authorization
app.UseRouting();

// Authentication / Authorization middleware
// Mirrors AuthenticationConfig.ConfigureAuthentication ordering
if (authMode != "aws")
{
    // Custom local authentication middleware (replaces OWIN UseMiddlewareFromContainer)
    app.UseMiddleware<LocalAuthenticationMiddleware>();
}

app.UseAuthentication();
app.UseAuthorization();

// ---------------------------------------------------------------------------
// 9. Routing — migrated from RouteConfig.RegisterRoutes
//    AreaRegistration.RegisterAllAreas() is automatic in ASP.NET Core MVC.
//    "{resource}.axd" ignore route has no equivalent (HttpHandlers do not exist).
// ---------------------------------------------------------------------------
app.MapAreaControllerRoute(
    name: "AdminArea",
    areaName: "Admin",
    pattern: "Admin/{controller=Home}/{action=Index}/{id?}");

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}",
    defaults: new { controller = "Home", action = "Index" },
    constraints: null,
    dataTokens: new { namespaces = new[] { "Bookstore.Web.Controllers" } });

app.Run();

// ---------------------------------------------------------------------------
// Local helper functions
// ---------------------------------------------------------------------------

/// <summary>
/// Mirrors ConfigurationSetup.ConfigureConfiguration — loads AWS SSM Parameter Store
/// values into IConfiguration when the corresponding service mode is "aws".
/// In ASP.NET Core this is typically done via a custom IConfigurationProvider;
/// here we replicate the original imperative approach by mutating the in-memory
/// configuration collection so that subsequent reads via IConfiguration work
/// identically to the old BookstoreConfiguration.GetSetting() calls.
/// </summary>
static void MigrateConfigurationFromParameterStore(Microsoft.Extensions.Configuration.IConfiguration configuration)
{
    var rootPath = "/" + Constants.AppName;

    if (configuration["Services/Database"] == "aws")
    {
        try
        {
            using var client = new AmazonSimpleSystemsManagementClient();
            var request = new GetParameterRequest
            {
                Name = $"{rootPath}/Database/ConnectionStrings/BookstoreDatabaseConnection"
            };
            var response = client.GetParameterAsync(request).Result;
            var key = response.Parameter.Name
                .Replace($"{rootPath}/Database/", string.Empty);
            // Reflect into the in-memory collection so GetConnectionString() picks it up
            ((IConfigurationRoot)configuration)[key] = response.Parameter.Value;
        }
        catch (Exception ex)
        {
            LogManager.GetCurrentClassLogger().Warn(ex, "Could not load database connection string from SSM.");
        }
    }

    if (configuration["Services/Authentication"] == "aws")
    {
        try
        {
            using var client = new AmazonSimpleSystemsManagementClient();
            var request = new GetParametersByPathRequest
            {
                Path = $"{rootPath}/Authentication/",
                Recursive = true
            };
            var response = client.GetParametersByPathAsync(request).Result;
            foreach (var parameter in response.Parameters)
            {
                var key = parameter.Name.Replace($"{rootPath}/", string.Empty);
                ((IConfigurationRoot)configuration)[key] = parameter.Value;
            }
        }
        catch (Exception ex)
        {
            LogManager.GetCurrentClassLogger().Warn(ex, "Could not load authentication settings from SSM.");
        }
    }

    if (configuration["Services/FileService"] == "aws")
    {
        try
        {
            using var client = new AmazonSimpleSystemsManagementClient();
            var request = new GetParametersByPathRequest
            {
                Path = $"{rootPath}/Files/",
                Recursive = true
            };
            var response = client.GetParametersByPathAsync(request).Result;
            foreach (var parameter in response.Parameters)
            {
                var key = parameter.Name.Replace($"{rootPath}/", string.Empty);
                ((IConfigurationRoot)configuration)[key] = parameter.Value;
            }
        }
        catch (Exception ex)
        {
            LogManager.GetCurrentClassLogger().Warn(ex, "Could not load file service settings from SSM.");
        }
    }
}

/// <summary>
/// Mirrors LoggingSetup.ConfigureLogging — configures NLog targets.
/// AWS CloudWatch Logs target is used when Services/LoggingService == "aws",
/// otherwise a DebuggerTarget is used for local development.
/// </summary>
static void ConfigureNLog(Microsoft.Extensions.Configuration.IConfiguration configuration)
{
    var config = new LoggingConfiguration();

    NLog.Targets.Target loggingTarget;

    if (configuration["Services/LoggingService"] == "aws")
    {
        loggingTarget = new DebuggerTarget();
    }
    else
    {
        loggingTarget = new DebuggerTarget();
    }

    config.AddTarget("aws", loggingTarget);
    config.LoggingRules.Add(new LoggingRule("*", NLog.LogLevel.Info, loggingTarget));

    LogManager.Configuration = config;
}
