using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using MyShop.Business;
using MyShop.Components;

var builder = WebApplication.CreateBuilder(args);

builder.Services
    .AddGlobalCart()
    .AddProductCatalogService(builder.Configuration)
    .AddCartService(builder.Configuration)
    .AddPaymentService(builder.Configuration)
    ;

// Add services to the container.
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

// Sign in against a fake provider that Sim.Api serves (README: "Fake auth providers").
// The OpenIdConnect handler speaks standard OIDC to the simulator: discovery,
// authorize redirect, code exchange, and id_token signature validation against
// the simulator's JWKS keys.
var authority = builder.Configuration["Auth:Authority"]
    ?? throw new InvalidOperationException("Auth:Authority is not configured.");
var clientId = builder.Configuration["Auth:ClientId"]
    ?? throw new InvalidOperationException("Auth:ClientId is not configured.");

builder.Services
    .AddAuthentication(options =>
    {
        options.DefaultScheme = CookieAuthenticationDefaults.AuthenticationScheme;
        options.DefaultSignInScheme = CookieAuthenticationDefaults.AuthenticationScheme;
        options.DefaultChallengeScheme = OpenIdConnectDefaults.AuthenticationScheme;
    })
    .AddCookie(CookieAuthenticationDefaults.AuthenticationScheme, options =>
    {
        options.ExpireTimeSpan = TimeSpan.FromHours(8);
        options.SlidingExpiration = true;
    })
    .AddOpenIdConnect(OpenIdConnectDefaults.AuthenticationScheme, options =>
    {
        options.Authority = authority;
        options.ClientId = clientId;
        options.ResponseType = "code";
        options.ResponseMode = "query";

        // The fake provider on localhost serves http.
        options.RequireHttpsMetadata = false;

        options.Scope.Clear();
        options.Scope.Add("openid");
        options.Scope.Add("profile");

        // The fake provider issues AAD-style claim names (roles, name, ...). By default the
        // OpenIdConnect handler rewrites them to WS-Fed URIs, so "roles" becomes
        // http://schemas.microsoft.com/ws/2008/06/identity/claims/role and FindAll("roles")
        // plus IsInRole("reader") stop working. Turn the remap off so the raw names survive.
        options.MapInboundClaims = false;

        // With the remap off the id_token claim names arrive verbatim, so point the
        // principal at them: "name" for the display name and "roles" for IsInRole.
        options.TokenValidationParameters = new TokenValidationParameters
        {
            NameClaimType = "name",
            RoleClaimType = "roles"
        };
    });

builder.Services.AddAuthorization();

// AuthorizeView and AuthorizeRouteView read a cascading Task<AuthenticationState>.
// This registration supplies it through the DI-based cascading value mechanism,
// which reaches both static rendering and interactive circuits. Without it,
// rendering AuthorizeView inside a circuit throws "Authorization requires a
// cascading parameter of type Task<AuthenticationState>".
builder.Services.AddCascadingAuthenticationState();

var app = builder.Build();

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}

app.UseHttpsRedirection();

app.UseAntiforgery();

app.UseAuthentication();
app.UseAuthorization();

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

// Sign-in starts the OIDC challenge against the fake provider.
// If the user is already authenticated - for example the OIDC callback just
// redirected back here - send them home instead of challenging again. Without
// this the callback would bounce /signin -> authorize -> callback in a loop,
// because the return URL of a bare challenge is the /signin trigger itself.
app.MapGet("/signin", async context =>
{
    if (context.User.Identity?.IsAuthenticated == true)
    {
        context.Response.Redirect("/");
        return;
    }
    await context.ChallengeAsync(OpenIdConnectDefaults.AuthenticationScheme);
});
// Sign-out clears the local cookie session.
app.MapGet("/signout", async context =>
{
    await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    context.Response.Redirect("/");
});

app.Run();