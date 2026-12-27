using Microsoft.Extensions.Logging;
using OnlineContract.Data;
using System.Security.Claims;

namespace OnlineContract.Services;

public class CartMergeService
{
    private readonly CartService _cartService;
    private readonly AnonCartCacheService _anonSvc;
    private readonly AppDbContext _db;
    private readonly ILogger<CartMergeService> _logger;

    public CartMergeService(CartService cartService, AnonCartCacheService anonSvc, AppDbContext db, ILogger<CartMergeService> logger)
    {
        _cartService = cartService;
        _anonSvc = anonSvc;
        _db = db;
        _logger = logger;
    }

    /// <summary>
    /// Merges anonymous cart into the authenticated user's draft contract.
    /// Uses a single transaction for atomicity - if any item fails, none are merged.
    /// </summary>
    public async Task MergeAnonIntoUserDraftAsync(int userId, Guid anonId, CancellationToken ct)
    {
        if (userId <= 0) throw new ArgumentException("Invalid userId");
        var items = await _anonSvc.GetAsync(anonId, ct);
        if (items == null || items.Count == 0)
        {
            _logger.LogInformation("No anon items to merge for {UserId}", userId);
            return;
        }

        _logger.LogInformation("Starting anon cart merge for {UserId} (AnonId={AnonId}) with {Count} items", userId, anonId, items.Count);

        // Use single transaction for atomicity
        await using var tx = await _db.Database.BeginTransactionAsync(ct);
        try
        {
            foreach (var item in items)
            {
                await _cartService.AddToCartAsync(userId, item.VariantId, item.Qty, ct);
            }

            await tx.CommitAsync(ct);

            // Only clear anon cart after successful commit
            await _anonSvc.ClearAsync(anonId, ct);
            _logger.LogInformation("Anon cart merge completed for {UserId} (AnonId={AnonId})", userId, anonId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Anon cart merge failed for {UserId} (AnonId={AnonId}). Rolling back.", userId, anonId);
            await tx.RollbackAsync(ct);
            throw;
        }
    }
}
