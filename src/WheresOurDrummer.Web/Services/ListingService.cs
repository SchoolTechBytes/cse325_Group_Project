using Microsoft.EntityFrameworkCore;
using WheresOurDrummer.Web.Data;
using WheresOurDrummer.Web.Data.Entities;

namespace WheresOurDrummer.Web.Services;

/// <summary>One card on the browse listings page.</summary>
public sealed record ListingSummary(
    int Id,
    string Title,
    string BandName,
    string Instrument,
    string Genre,
    ListingType ListingType,
    string? Location,
    string? Description,
    DateTime CreatedAt);

/// <summary>Everything the listing detail page shows.</summary>
public sealed record ListingDetail(
    int Id,
    string Title,
    string BandName,
    string? BandLocation,
    string Instrument,
    string Genre,
    ListingType ListingType,
    string? Location,
    string? Description,
    bool IsOpen,
    DateTime CreatedAt);

/// <summary>What a band fills in to post a new listing.</summary>
public sealed record NewListingInput(
    string Title,
    string? Description,
    string? Location,
    ListingType ListingType,
    int InstrumentId,
    int GenreId);

/// <summary>Queries for browsing listings and posting new ones. Never exposes owner contact details.</summary>
public sealed class ListingService(ApplicationDbContext db)
{
    /// <summary>Open listings, newest first.</summary>
    public async Task<List<ListingSummary>> GetOpenListingsAsync(CancellationToken ct = default) =>
        await db.Listings
            .AsNoTracking()
            .Where(l => l.IsOpen)
            .OrderByDescending(l => l.CreatedAt)
            .ThenByDescending(l => l.Id)
            .Select(l => new ListingSummary(
                l.Id,
                l.Title,
                l.BandProfile!.Name,
                l.Instrument!.Name,
                l.Genre!.Name,
                l.ListingType,
                l.Location,
                l.Description,
                l.CreatedAt))
            .ToListAsync(ct);

    /// <summary>A single listing (open or closed), or null when it does not exist.</summary>
    public async Task<ListingDetail?> GetListingAsync(int id, CancellationToken ct = default) =>
        await db.Listings
            .AsNoTracking()
            .Where(l => l.Id == id)
            .Select(l => new ListingDetail(
                l.Id,
                l.Title,
                l.BandProfile!.Name,
                l.BandProfile.Location,
                l.Instrument!.Name,
                l.Genre!.Name,
                l.ListingType,
                l.Location,
                l.Description,
                l.IsOpen,
                l.CreatedAt))
            .FirstOrDefaultAsync(ct);

    /// <summary>The band profile id owned by this user, or null when they have not created one.</summary>
    public async Task<int?> GetBandProfileIdAsync(string userId, CancellationToken ct = default) =>
        await db.BandProfiles
            .AsNoTracking()
            .Where(b => b.UserId == userId)
            .Select(b => (int?)b.Id)
            .FirstOrDefaultAsync(ct);

    /// <summary>All instruments, alphabetically, for the listing form.</summary>
    public async Task<List<Instrument>> GetInstrumentsAsync(CancellationToken ct = default) =>
        await db.Instruments.AsNoTracking().OrderBy(i => i.Name).ToListAsync(ct);

    /// <summary>All genres, alphabetically, for the listing form.</summary>
    public async Task<List<Genre>> GetGenresAsync(CancellationToken ct = default) =>
        await db.Genres.AsNoTracking().OrderBy(g => g.Name).ToListAsync(ct);

    /// <summary>
    /// Creates an open listing for the band owned by <paramref name="userId"/> and returns its id.
    /// Ownership always comes from the signed-in user, never from form input.
    /// </summary>
    public async Task<int> CreateListingAsync(string userId, NewListingInput input, CancellationToken ct = default)
    {
        var bandProfileId = await GetBandProfileIdAsync(userId, ct)
            ?? throw new InvalidOperationException("Create your band profile before posting a listing.");

        if (string.IsNullOrWhiteSpace(input.Title))
            throw new InvalidOperationException("A listing needs a title.");
        if (!Enum.IsDefined(input.ListingType))
            throw new InvalidOperationException("Choose a valid listing type.");
        if (!await db.Instruments.AnyAsync(i => i.Id == input.InstrumentId, ct))
            throw new InvalidOperationException("Choose a valid instrument.");
        if (!await db.Genres.AnyAsync(g => g.Id == input.GenreId, ct))
            throw new InvalidOperationException("Choose a valid genre.");

        var listing = new Listing
        {
            BandProfileId = bandProfileId,
            Title = input.Title.Trim(),
            Description = NullIfEmpty(input.Description),
            Location = NullIfEmpty(input.Location),
            ListingType = input.ListingType,
            InstrumentId = input.InstrumentId,
            GenreId = input.GenreId,
            IsOpen = true,
            CreatedAt = DateTime.UtcNow,
        };
        db.Listings.Add(listing);
        await db.SaveChangesAsync(ct);
        return listing.Id;
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
