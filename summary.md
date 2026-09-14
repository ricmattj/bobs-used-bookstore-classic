# Migration Summary: .NET Framework 4.8 → .NET 10

## Result

`dotnet build BobsBookstoreClassic.sln` exits with **0 errors, 0 warnings**.

---

## What Was Migrated

### Project Files (all projects → net10.0)

| Project | Before | After |
|---------|--------|-------|
| Bookstore.Common | netstandard2.0 | net10.0 |
| Bookstore.Domain | netstandard2.0 | net10.0 |
| Bookstore.Data | netstandard2.0 (old-style via packages.config) | net10.0 SDK-style |
| Bookstore.Web | .NET Framework 4.8 (old-style .csproj) | net10.0 SDK-style (Microsoft.NET.Sdk.Web) |
| Bookstore.Cdk | net10.0 (already) | net10.0 (kept, package updates) |

### Entity Framework 6 → EF Core 10

- `System.Data.Entity` → `Microsoft.EntityFrameworkCore`
- `DbContext` constructor updated to use `DbContextOptions<ApplicationDbContext>`
- `OnModelCreating(DbModelBuilder)` → `OnModelCreating(ModelBuilder)`
- EF6 fluent API translated: `HasRequired/WillCascadeOnDelete` → `HasOne/OnDelete(DeleteBehavior.NoAction)`
- `HasIndex` → `HasIndex().IsUnique()` (EF Core syntax)
- `HasDatabaseGeneratedOption` → `ValueGeneratedOnAdd()`
- `Conventions.Remove<PluralizingTableNameConvention>()` → removed (EF Core has no pluralization by default)
- All repositories updated: `System.Data.Entity` → `Microsoft.EntityFrameworkCore`
- EF6 collection includes `Include(x => x.Items.Select(y => y.Book))` → `.Include(x => x.Items).ThenInclude(y => y.Book)`
- `Database.SetInitializer(new BookstoreDbInitializer())` → replaced with `BookstoreDbInitializer.SeedAsync()` called at startup
- `DropCreateDatabaseIfModelChanges<T>` → EF Core `EnsureCreatedAsync()` + seed guard

### ASP.NET MVC 5 → ASP.NET Core MVC

- Old `.csproj` with `<TargetFrameworkVersion>v4.8>` completely replaced with SDK-style `Microsoft.NET.Sdk.Web`
- `System.Web.Mvc` → `Microsoft.AspNetCore.Mvc` in all controllers
- All `ActionResult` return types → `IActionResult`
- `HttpPostedFileBase` → `IFormFile` in models and validation attributes
- `HttpContextBase` → `HttpContext` (ASP.NET Core)
- `HttpCookie` → `IResponseCookies.Append()`/`Request.Cookies[]`
- `SelectListItem` → `Microsoft.AspNetCore.Mvc.Rendering.SelectListItem`
- `Html.EnumDropDownListFor()` (removed in .NET 10) → `Html.DropDownListFor() + Html.GetEnumSelectList<T>()`
- `@Html.Partial(...)` → `<partial name="..." />` tag helper (MVC1000 warning fix)
- `@{ Html.RenderPartial(...); }` → `<partial name="..." />`

### OWIN/Katana → ASP.NET Core Pipeline

- `Startup.cs` (OWIN) and `Global.asax.cs` removed from compilation
- New `Program.cs` created with ASP.NET Core minimal hosting model
- `IAppBuilder` → `WebApplication` / `WebApplicationBuilder`
- `AutofacDependencyResolver` → built-in ASP.NET Core DI (`IServiceCollection`)
- All service registrations moved to `Program.cs`

### Authentication

- `Microsoft.Owin.Security.Cookies` / `Microsoft.Owin.Security.OpenIdConnect` → `Microsoft.AspNetCore.Authentication.Cookies` / `Microsoft.AspNetCore.Authentication.OpenIdConnect`
- `OwinMiddleware` → ASP.NET Core middleware pattern (`RequestDelegate` + `InvokeAsync(HttpContext, ICustomerService)`)
- `LocalAuthenticationMiddleware` rewritten for ASP.NET Core

### Configuration

- `Web.config` + `System.Configuration.ConfigurationManager` → `appsettings.json` + `IConfiguration`
- `BookstoreConfiguration` class updated: `ConfigurationManager` → `IConfiguration`; `Initialize(IConfiguration)` method added; called at startup
- `appsettings.json` created with all app settings and connection strings
- `App_Start/ConfigurationSetup.cs` replaced by async AWS SSM initialization in `Program.cs`

### Logging

- `App_Start/LoggingSetup.cs` → NLog setup inline in `Program.cs`
- `NLog` upgraded to 6.2.0 (required by `NLog.Web.AspNetCore 6.2.0`)

### MVC Areas

- `AdminAreaRegistration.cs` removed from compilation (areas are auto-discovered in ASP.NET Core)
- `AdminAreaControllerBase` updated: `[RouteArea]` → `[Area("Admin")]`

### Razor Views

- `Views/Web.config` (MVC 5 Razor configuration) → superseded by `_ViewImports.cshtml`
- `_ViewImports.cshtml` updated with ASP.NET Core namespaces: `Microsoft.AspNetCore.Mvc.Rendering`, `Microsoft.AspNetCore.Routing`
- Admin area `_ViewImports.cshtml` created

### Package Changes

| Package | Before | After |
|---------|--------|-------|
| EntityFramework | 6.5.1 | Removed → Microsoft.EntityFrameworkCore.SqlServer 10.0.12 |
| Microsoft.AspNet.Mvc | 5.3.0 | Removed (part of ASP.NET Core framework) |
| Autofac.Mvc5 / Autofac.Owin | Various | Removed (replaced by built-in DI) |
| Microsoft.Owin.* | 4.2.2 | Removed |
| Microsoft.AspNet.Web.Optimization | 1.1.3 | Removed (bundling not needed) |
| NLog | 5.4.0 | 6.2.0 |
| NLog.Web.AspNetCore | New | 6.2.0 |
| Magick.NET-Q8-AnyCPU | 14.6.0 | 14.17.1 (vulnerability fix) |
| Microsoft.AspNetCore.Authentication.OpenIdConnect | New | 10.0.12 |
| Amazon.CDK.Lib | 2.188.0 | 2.269.0 (vulnerability fix) |

### CDK Infrastructure (Bookstore.Cdk)

- `CloudFrontWebDistribution` (deprecated) → `Distribution` with `S3BucketOrigin.WithOriginAccessControl()`
- Added `Amazon.CDK.AWS.CloudFront.Origins` using
- `Constructs` bumped from 10.4.2 → 10.5.0 to match Amazon.CDK.Lib 2.269.0

---

## Next Steps

1. **Database migration**: The switch from EF6 to EF Core changes the migrations system. Run `dotnet ef migrations add InitialMigration` and reconcile with the existing SQL Server schema if migrating an existing database.
2. **`null` reference safety**: The Web project uses `Nullable=annotations` instead of `Nullable=enable`. After stabilizing the application, work through CS8618 nullable warnings in view models to improve null safety.
3. **CDK deployment validation**: The CloudFront distribution was migrated from `CloudFrontWebDistribution` (OAI) to `Distribution` (OAC). Validate the CDK diff before deploying: `cdk diff BobsUsedBooksClassicCore`.
4. **Bundling/minification**: `BundleConfig.cs` (MVC 5 bundling) was removed. Static assets are served directly. Consider adding `WebOptimizer` or bundling via build tools if CSS/JS minification is required.
5. **Dockerfile**: The existing `Dockerfile` references Windows containers. Update to use `mcr.microsoft.com/dotnet/aspnet:10.0` and `mcr.microsoft.com/dotnet/sdk:10.0` Linux images.
6. **App.config**: `Bookstore.Data/App.config` (EF6 config) is now obsolete and can be deleted.
7. **AssemblyInfo.cs** files were emptied (SDK generates assembly attributes automatically); they can be deleted entirely if desired.
