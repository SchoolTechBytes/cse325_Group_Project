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
    bool IsOpen,
    DateTime CreatedAt);

/// <summary>Everything the listing detail page shows.</summary>
/// <remarks><see cref="OwnerUserId"/> is only used to decide whether to show owner controls.</remarks>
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
    DateTime CreatedAt,
    string OwnerUserId);

/// <summary>What a band fills in to post or edit a listing.</summary>
public sealed record NewListingInput(
    string Title,
    string? Description,
    string? Location,
    ListingType ListingType,
    int InstrumentId,
    int GenreId);

/// <summary>
/// Queries for browsing listings, plus owner-only writes (create, edit, open/close, delete).
/// Never exposes owner contact details. Every write takes the signed-in user's id and checks ownership.
/// </summary>
public sealed class ListingService(ApplicationDbContext db)
{
    /// <summary>Open listings, newest first.</summary>
    public async Task<List<ListingSummary>> GetOpenListingsAsync(CancellationToken ct = default) =>
        await ToSummaries(db.Listings.Where(l => l.IsOpen), ct);

    /// <summary>Every listing (open and closed) owned by this user's band, newest first.</summary>
    public async Task<List<ListingSummary>> GetListingsForOwnerAsync(string userId, CancellationToken ct = default) =>
        await ToSummaries(db.Listings.Where(l => l.BandProfile!.UserId == userId), ct);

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
                l.CreatedAt,
                l.BandProfile.UserId))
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

        var listing = new Listing { BandProfileId = bandProfileId, IsOpen = true, CreatedAt = DateTime.UtcNow };
        await ApplyInputAsync(listing, input, ct);
        db.Listings.Add(listing);
        await db.SaveChangesAsync(ct);
        return listing.Id;
    }

    /// <summary>The listing's current values for the edit form, or null when it is missing or not owned by this user.</summary>
    public async Task<NewListingInput?> GetListingForEditAsync(int id, string userId, CancellationToken ct = default) =>
        await db.Listings
            .AsNoTracking()
            .Where(l => l.Id == id && l.BandProfile!.UserId == userId)
            .Select(l => new NewListingInput(l.Title, l.Description, l.Location, l.ListingType, l.InstrumentId, l.GenreId))
            .FirstOrDefaultAsync(ct);

    /// <summary>Replaces the editable fields of a listing this user owns.</summary>
    public async Task UpdateListingAsync(int id, string userId, NewListingInput input, CancellationToken ct = default)
    {
        var listing = await FindOwnedAsync(id, userId, ct);
        await ApplyInputAsync(listing, input, ct);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Opens or closes a listing this user owns. Closed listings drop off the public board.</summary>
    public async Task SetListingOpenAsync(int id, string userId, bool isOpen, CancellationToken ct = default)
    {
        var listing = await FindOwnedAsync(id, userId, ct);
        listing.IsOpen = isOpen;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Permanently deletes a listing this user owns. Inquiries about it are kept (their ListingId is cleared).</summary>
    public async Task DeleteListingAsync(int id, string userId, CancellationToken ct = default)
    {
        var listing = await FindOwnedAsync(id, userId, ct);
        db.Listings.Remove(listing);
        await db.SaveChangesAsync(ct);
    }

    private static async Task<List<ListingSummary>> ToSummaries(IQueryable<Listing> query, CancellationToken ct) =>
        await query
            .AsNoTracking()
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
                l.IsOpen,
                l.CreatedAt))
            .ToListAsync(ct);

    private async Task<Listing> FindOwnedAsync(int id, string userId, CancellationToken ct)
    {
        var listing = await db.Listings.Include(l => l.BandProfile).FirstOrDefaultAsync(l => l.Id == id, ct)
            ?? throw new InvalidOperationException("That listing no longer exists.");
        if (listing.BandProfile?.UserId != userId)
            throw new UnauthorizedAccessException("You can only change your own band's listings.");
        return listing;
    }

    private async Task ApplyInputAsync(Listing listing, NewListingInput input, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(input.Title))
            throw new InvalidOperationException("A listing needs a title.");
        if (!Enum.IsDefined(input.ListingType))
            throw new InvalidOperationException("Choose a valid listing type.");
        if (!await db.Instruments.AnyAsync(i => i.Id == input.InstrumentId, ct))
            throw new InvalidOperationException("Choose a valid instrument.");
        if (!await db.Genres.AnyAsync(g => g.Id == input.GenreId, ct))
            throw new InvalidOperationException("Choose a valid genre.");

        listing.Title = input.Title.Trim();
        listing.Description = NullIfEmpty(input.Description);
        listing.Location = NullIfEmpty(input.Location);
        listing.ListingType = input.ListingType;
        listing.InstrumentId = input.InstrumentId;
        listing.GenreId = input.GenreId;
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
