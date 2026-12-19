using Microsoft.EntityFrameworkCore;

namespace CookTime.Mcp;

// OAuth protocol state is separate from recipe models and uses OpenIddict's stores.
public sealed class OAuthDbContext(DbContextOptions<OAuthDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.HasDefaultSchema("cooktime");
        modelBuilder.UseOpenIddict();
    }
}
