using Microsoft.AspNetCore.Http;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddProblemDetails();
var app = builder.Build();
app.UseExceptionHandler();
app.MapGet("/health", () => Results.Ok(new { status = "healthy", service = "csp-commerce-api" }));
app.MapGet("/api/v1/catalog", () => Results.Ok(new
{
    mode = "sample",
    products = new[] {
        new { id = "sample-m365", name = "Microsoft 365 (sample)", purchasable = false },
        new { id = "sample-azure", name = "Azure (sample)", purchasable = false }
    }
}));
app.Run();
public partial class Program { }
