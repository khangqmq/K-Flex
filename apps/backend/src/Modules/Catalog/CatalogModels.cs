namespace Netflix.Modules.Catalog;

public sealed record Genre(string Slug, string Name);
public sealed record Country(string Code, string Name);
public sealed record CatalogFilters(IReadOnlyList<Genre> Genres, IReadOnlyList<Country> Countries, IReadOnlyList<short> Years);
public sealed record MovieFilter(string? Genre, string? Type, string? Country, short? Year);

public sealed record MovieSummary(
    Guid Id, string Title, string Overview, short? ReleaseYear,
    decimal? Rating, string? PosterPath, string? BackdropPath);

public sealed record MovieDetails(
    MovieSummary Movie, string Attribution, string? TrailerUrl, bool IsPlayable,
    IReadOnlyList<Genre> Genres, string ContentType, IReadOnlyList<Country> Countries, string? SourceUrl);

public sealed record MovieRow(string Slug, string Title, IReadOnlyList<MovieSummary> Movies);

public sealed record CatalogHome(IReadOnlyList<Genre> Genres, IReadOnlyList<MovieRow> Rows);

public sealed record MoviePage(IReadOnlyList<MovieSummary> Items, Guid? NextCursor);
