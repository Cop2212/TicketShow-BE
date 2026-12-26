namespace TicketShow.Application.Common.Interfaces;

public interface IAiCatalogCacheService
{
    Task<IReadOnlyList<AiCatalogEventInfo>> GetPublishedCatalogAsync(CancellationToken cancellationToken = default);
    void Invalidate();
}
