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

    private async Task<int> SeedBandAsync(params Listing[] listings) => (await SeedBandWithUserAsync(listings)).BandId;

    private async Task<(int BandId, string UserId)> SeedBandWithUserAsync(params Listing[] listings)
    {
        await using var db = new ApplicationDbContext(_options);
        var email = $"{Guid.NewGuid():N}@example.test";
        var user = new ApplicationUser { UserName = email, Email = email };
        var band = new BandProfile { User = user, Name = "Midnight Echo", Location = "Provo, UT" };
        band.Listings.AddRange(listings);
        db.BandProfiles.Add(band);
        await db.SaveChangesAsync();
        return (band.Id, user.Id);
    }

    private async Task<string> SeedUserWithoutBandAsync()
    {
        await using var db = new ApplicationDbContext(_options);
        var email = $"{Guid.NewGuid():N}@example.test";
        var user = new ApplicationUser { UserName = email, Email = email };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user.Id;
    }

    private static NewListingInput ValidInput(string title = "Drummer wanted") => new(
        title, "  Weekly rehearsals.  ", "  ", ListingType.Temporary, Drums.Id, FirstGenre.Id);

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

    [Fact]
    public async Task CreateListing_SavesOpenListing_ForUsersBand()
    {
        var (bandId, userId) = await SeedBandWithUserAsync();

        int id;
        await using (var db = new ApplicationDbContext(_options))
        {
            id = await new ListingService(db).CreateListingAsync(userId, ValidInput("  Drummer wanted  "));
        }

        await using var verify = new ApplicationDbContext(_options);
        var saved = await verify.Listings.SingleAsync(l => l.Id == id);
        Assert.Equal(bandId, saved.BandProfileId);
        Assert.Equal("Drummer wanted", saved.Title);
        Assert.Equal("Weekly rehearsals.", saved.Description);
        Assert.Null(saved.Location);
        Assert.Equal(ListingType.Temporary, saved.ListingType);
        Assert.True(saved.IsOpen);

        var open = await new ListingService(verify).GetOpenListingsAsync();
        var summary = Assert.Single(open);
        Assert.Equal("Midnight Echo", summary.BandName);
    }

    [Fact]
    public async Task CreateListing_Throws_WhenUserHasNoBandProfile()
    {
        var userId = await SeedUserWithoutBandAsync();

        await using var db = new ApplicationDbContext(_options);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new ListingService(db).CreateListingAsync(userId, ValidInput()));
        Assert.Empty(db.Listings);
    }

    [Fact]
    public async Task CreateListing_Throws_WhenInstrumentOrGenreInvalid()
    {
        var (_, userId) = await SeedBandWithUserAsync();

        await using var db = new ApplicationDbContext(_options);
        var service = new ListingService(db);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreateListingAsync(userId, ValidInput() with { InstrumentId = 9999 }));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreateListingAsync(userId, ValidInput() with { GenreId = 9999 }));
        Assert.Empty(db.Listings);
    }

    [Fact]
    public async Task GetBandProfileId_ReturnsNull_ForUserWithoutBand()
    {
        var userId = await SeedUserWithoutBandAsync();

        await using var db = new ApplicationDbContext(_options);
        Assert.Null(await new ListingService(db).GetBandProfileIdAsync(userId));
    }

    [Fact]
    public async Task UpdateListing_SavesChanges_ForOwner()
    {
        var listing = NewListing("Old title");
        var (_, userId) = await SeedBandWithUserAsync(listing);
        var otherGenre = LookupSeedData.Genres[1];

        await using (var db = new ApplicationDbContext(_options))
        {
            await new ListingService(db).UpdateListingAsync(listing.Id, userId,
                ValidInput("  New title  ") with { GenreId = otherGenre.Id, Location = "Orem, UT" });
        }

        await using var verify = new ApplicationDbContext(_options);
        var saved = await verify.Listings.SingleAsync(l => l.Id == listing.Id);
        Assert.Equal("New title", saved.Title);
        Assert.Equal(otherGenre.Id, saved.GenreId);
        Assert.Equal("Orem, UT", saved.Location);
        Assert.Equal(ListingType.Temporary, saved.ListingType);
    }

    [Fact]
    public async Task UpdateListing_Throws_ForNonOwner()
    {
        var listing = NewListing("Not yours");
        await SeedBandAsync(listing);
        var (_, otherUserId) = await SeedBandWithUserAsync();

        await using var db = new ApplicationDbContext(_options);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            new ListingService(db).UpdateListingAsync(listing.Id, otherUserId, ValidInput("Hijacked")));

        await using var verify = new ApplicationDbContext(_options);
        Assert.Equal("Not yours", (await verify.Listings.SingleAsync(l => l.Id == listing.Id)).Title);
    }

    [Fact]
    public async Task SetListingOpen_ClosesAndReopens_ForOwner()
    {
        var listing = NewListing("Toggle me");
        var (_, userId) = await SeedBandWithUserAsync(listing);

        await using (var db = new ApplicationDbContext(_options))
        {
            await new ListingService(db).SetListingOpenAsync(listing.Id, userId, false);
        }
        await using (var db = new ApplicationDbContext(_options))
        {
            Assert.Empty(await new ListingService(db).GetOpenListingsAsync());
            await new ListingService(db).SetListingOpenAsync(listing.Id, userId, true);
        }

        await using var verify = new ApplicationDbContext(_options);
        Assert.Single(await new ListingService(verify).GetOpenListingsAsync());
    }

    [Fact]
    public async Task SetListingOpen_Throws_ForNonOwner()
    {
        var listing = NewListing("Not yours");
        await SeedBandAsync(listing);
        var otherUserId = await SeedUserWithoutBandAsync();

        await using var db = new ApplicationDbContext(_options);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            new ListingService(db).SetListingOpenAsync(listing.Id, otherUserId, false));
    }

    [Fact]
    public async Task DeleteListing_RemovesListing_ForOwner()
    {
        var listing = NewListing("Delete me");
        var (_, userId) = await SeedBandWithUserAsync(listing);

        await using (var db = new ApplicationDbContext(_options))
        {
            await new ListingService(db).DeleteListingAsync(listing.Id, userId);
        }

        await using var verify = new ApplicationDbContext(_options);
        Assert.Null(await new ListingService(verify).GetListingAsync(listing.Id));
    }

    [Fact]
    public async Task DeleteListing_Throws_ForNonOwner_AndForMissingListing()
    {
        var listing = NewListing("Not yours");
        await SeedBandAsync(listing);
        var (_, otherUserId) = await SeedBandWithUserAsync();

        await using var db = new ApplicationDbContext(_options);
        var service = new ListingService(db);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.DeleteListingAsync(listing.Id, otherUserId));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.DeleteListingAsync(9999, otherUserId));
        Assert.NotNull(await service.GetListingAsync(listing.Id));
    }

    [Fact]
    public async Task GetListingsForOwner_IncludesClosed_AndExcludesOtherBands()
    {
        var (_, userId) = await SeedBandWithUserAsync(NewListing("Mine open"), NewListing("Mine closed", isOpen: false));
        await SeedBandAsync(NewListing("Someone else's"));

        await using var db = new ApplicationDbContext(_options);
        var mine = await new ListingService(db).GetListingsForOwnerAsync(userId);

        Assert.Equal(["Mine closed", "Mine open"], mine.Select(l => l.Title).Order());
        Assert.Contains(mine, l => !l.IsOpen);
    }

    [Fact]
    public async Task GetListingForEdit_ReturnsValues_OnlyForOwner()
    {
        var listing = NewListing("Editable");
        var (_, userId) = await SeedBandWithUserAsync(listing);
        var (_, otherUserId) = await SeedBandWithUserAsync();

        await using var db = new ApplicationDbContext(_options);
        var service = new ListingService(db);
        var values = await service.GetListingForEditAsync(listing.Id, userId);
        Assert.NotNull(values);
        Assert.Equal("Editable", values.Title);
        Assert.Null(await service.GetListingForEditAsync(listing.Id, otherUserId));
    }

    [Fact]
    public async Task GetListing_ExposesOwnerUserId()
    {
        var listing = NewListing("Owned");
        var (_, userId) = await SeedBandWithUserAsync(listing);

        await using var db = new ApplicationDbContext(_options);
        var detail = await new ListingService(db).GetListingAsync(listing.Id);
        Assert.Equal(userId, detail!.OwnerUserId);
    }
}
