using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;

var builder = WebApplication.CreateBuilder(args);

var jwtKey = builder.Configuration["Jwt:Key"] ?? "NovaTech-Super-Secret-Signing-Key-2026-Min32Chars!";
var signingKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey));

builder.Services.AddCors(options =>
{
    options.AddPolicy("StorefrontCors", policy =>
    {
        policy.AllowAnyOrigin()
              .AllowAnyHeader()
              .AllowAnyMethod()
              .WithExposedHeaders("X-Correlation-Id", "X-Idempotent-Replay");
    });
});

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = "NovaTech.ApiGateway",
            ValidateAudience = true,
            ValidAudience = "NovaTech.Microservices",
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = signingKey
        };
    });

builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("AuthenticatedUser", policy => policy.RequireAuthenticatedUser());
});

builder.Services.AddReverseProxy()
    .LoadFromConfig(builder.Configuration.GetSection("ReverseProxy"));

var app = builder.Build();

app.UseCors("StorefrontCors");

// Stamp X-Correlation-Id on every incoming request and response
app.Use(async (context, next) =>
{
    var correlationId = context.Request.Headers["X-Correlation-Id"].FirstOrDefault();
    if (string.IsNullOrWhiteSpace(correlationId))
    {
        correlationId = Guid.NewGuid().ToString("N")[..8];
        context.Request.Headers["X-Correlation-Id"] = correlationId;
    }

    context.Response.OnStarting(() =>
    {
        context.Response.Headers["X-Correlation-Id"] = correlationId;
        return Task.CompletedTask;
    });

    Console.WriteLine($"[{DateTime.UtcNow:HH:mm:ss.fff}] [{correlationId}] [GATEWAY] {context.Request.Method} {context.Request.Path}");
    await next();
});

app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/health", () => Results.Ok(new { status = "Healthy", service = "ApiGateway" }));

// Issues a signed JWT for the selected demo customer (replaces Entra ID / Auth0 in local dev)
app.MapPost("/auth/token", (TokenRequest req) =>
{
    var claims = new[]
    {
        new Claim(JwtRegisteredClaimNames.Sub, req.UserId.ToString()),
        new Claim(JwtRegisteredClaimNames.Name, req.Name),
        new Claim(JwtRegisteredClaimNames.Email, req.Email),
        new Claim("tier", req.Tier ?? "Standard")
    };

    var creds = new SigningCredentials(signingKey, SecurityAlgorithms.HmacSha256);
    var token = new JwtSecurityToken(
        issuer: "NovaTech.ApiGateway",
        audience: "NovaTech.Microservices",
        claims: claims,
        expires: DateTime.UtcNow.AddHours(2),
        signingCredentials: creds);

    return Results.Ok(new { token = new JwtSecurityTokenHandler().WriteToken(token) });
});

app.MapReverseProxy();

app.Run();

public record TokenRequest(int UserId, string Name, string Email, string? Tier);
