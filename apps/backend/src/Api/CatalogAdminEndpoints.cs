using Microsoft.AspNetCore.Mvc;
using Netflix.Modules.Catalog;

namespace Netflix.Api;

internal static class CatalogAdminEndpoints
{
    internal const string Path = "/api/admin/catalog";
    private sealed record EditMovie(string? Title, string? Overview);

    public static void MapCatalogAdmin(this WebApplication app)
    {
        var admin = app.MapGroup(Path)
            .RequireAuthorization(policy => policy.RequireRole("admin"));
        admin.MapPatch("/movies/{id:guid}", async (
            Guid id, EditMovie changes, CatalogWriter writer, CatalogCache cache, CancellationToken cancellation) =>
        {
            var title = changes.Title?.Trim();
            var overview = changes.Overview?.Trim();
            if (title is not { Length: > 0 and <= 200 } || overview is null || overview.Length > 8000 ||
                title.Any(char.IsControl) || overview.Contains('\0'))
                return Results.Problem(statusCode: 400, title: "Enter a title up to 200 characters and a description up to 8,000 characters.");

            if (!await writer.EditAsync(id, title, overview, cancellation))
                return Results.NotFound();

            await cache.InvalidateAsync();
            return Results.NoContent();
        }).WithMetadata(new RequestSizeLimitAttribute(65536));
    }
}
