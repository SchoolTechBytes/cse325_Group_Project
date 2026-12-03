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

/// <summary>Read-only queries for browsing listings. Never exposes owner contact details.</summary>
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
}
