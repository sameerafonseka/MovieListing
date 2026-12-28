using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace MovieListing.Infrastructure.Persistence;

/// <summary>
/// EF Core caches one model per context type by default. The path converters depend on the host's path
/// mappings, so the mappings are part of the cache key to keep hosts (and tests) with different mappings apart.
/// </summary>
public sealed class PathMappingModelCacheKeyFactory : IModelCacheKeyFactory
{
    public object Create(DbContext context, bool designTime) =>
        context is MovieListingDbContext movieContext
            ? (context.GetType(), designTime, movieContext.PathMappingKey)
            : (context.GetType(), designTime);
}
