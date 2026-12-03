using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using WheresOurDrummer.Web.Data;
using WheresOurDrummer.Web.Data.Entities;
using WheresOurDrummer.Web.Data.Seed;
using WheresOurDrummer.Web.Services;

namespace WheresOurDrummer.Tests;

public class ListingServiceTests : IAsyncLifetime
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private DbContextOptions<ApplicationDbContext> _options = null!;

    private static readonly Instrument Drums = LookupSeedData.Instruments.Single(i => i.Name == "Drums");
    private static readonly Genre FirstGenre = LookupSeedData.Genres[0];

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        _options = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(_connection).Options;
        await using var db = new ApplicationDbContext(_options);
        await db.Database.EnsureCreatedAsync();
    }

    public async Task DisposeAsync() => await _connection.DisposeAsync();

    private async Task<int> SeedBandAsync(params Listing[] listings)
    {
        await using var db = new ApplicationDbContext(_options);
        var email = $"{Guid.NewGuid():N}@example.test";
        var user = new ApplicationUser { UserName = email, Email = email };
        var band = new BandProfile { User = user, Name = "Midnight Echo", Location = "Provo, UT" };
        band.Listings.AddRange(listings);
        db.BandProfiles.Add(band);
        await db.SaveChangesAsync();
        return band.Id;
    }

    private static Listing NewListing(string title, bool isOpen = true, DateTime? createdAt = null) => new()
    {
        Title = title,
        InstrumentId = Drums.Id,
        GenreId = FirstGenre.Id,
        ListingType = ListingType.Permanent,
        IsOpen = isOpen,
        CreatedAt = createdAt ?? DateTime.UtcNow,
    };

    [Fact]
    public async Task GetOpenListings_ExcludesClosed_AndOrdersNewestFirst()
    {
        await SeedBandAsync(
            NewListing("Older", createdAt: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)),
            NewListing("Closed", isOpen: false),
            NewListing("Newer", createdAt: new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc)));

        await using var db = new ApplicationDbContext(_options);
        var result = await new ListingService(db).GetOpenListingsAsync();

        Assert.Equal(["Newer", "Older"], result.Select(l => l.Title));
        Assert.All(result, l =>
        {
            Assert.Equal("Midnight Echo", l.BandName);
            Assert.Equal("Drums", l.Instrument);
            Assert.Equal(FirstGenre.Name, l.Genre);
        });
    }

    [Fact]
    public async Task GetOpenListings_ReturnsEmpty_WhenNoneExist()
    {
        await using var db = new ApplicationDbContext(_options);
        Assert.Empty(await new ListingService(db).GetOpenListingsAsync());
    }

    [Fact]
    public async Task GetListing_ReturnsDetail_IncludingClosedListings()
    {
        var listing = NewListing("Closed gig", isOpen: false);
        await SeedBandAsync(listing);

        await using var db = new ApplicationDbContext(_options);
        var detail = await new ListingService(db).GetListingAsync(listing.Id);

        Assert.NotNull(detail);
        Assert.Equal("Closed gig", detail.Title);
        Assert.False(detail.IsOpen);
        Assert.Equal("Provo, UT", detail.BandLocation);
    }

    [Fact]
    public async Task GetListing_ReturnsNull_WhenMissing()
    {
        await using var db = new ApplicationDbContext(_options);
        Assert.Null(await new ListingService(db).GetListingAsync(9999));
    }
}
