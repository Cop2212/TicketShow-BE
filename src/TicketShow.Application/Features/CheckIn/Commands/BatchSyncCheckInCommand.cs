using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using TicketShow.Application.Common.Exceptions;
using TicketShow.Application.Common.Helpers;
using TicketShow.Application.Common.Interfaces;
using TicketShow.Application.Common.Models;
using TicketShow.Application.Features.CheckIn.DTOs;
using TicketShow.Domain.Entities;
using TicketShow.Domain.Enums;

namespace TicketShow.Application.Features.CheckIn.Commands;

public record BatchSyncCheckInCommand(
    Guid EventId,
    List<OfflineCheckInItem> Items
) : IRequest<ApiResponse<BatchSyncResultDto>>;

public class BatchSyncCheckInCommandValidator : AbstractValidator<BatchSyncCheckInCommand>
{
    public BatchSyncCheckInCommandValidator()
    {
        RuleFor(x => x.EventId).NotEmpty().WithMessage("Thiếu mã sự kiện cần đồng bộ.");
        RuleFor(x => x.Items)
            .NotNull().WithMessage("Danh sách vé đồng bộ không được để trống.")
            .Must(items => items == null || items.Count <= 500)
            .WithMessage("Mỗi lần đồng bộ ngoại tuyến tối đa 500 lượt quét.");
        RuleForEach(x => x.Items).ChildRules(item =>
        {
            item.RuleFor(i => i.TicketCode).NotEmpty().MaximumLength(100);
        });
    }
}

public class BatchSyncCheckInCommandHandler : IRequestHandler<BatchSyncCheckInCommand, ApiResponse<BatchSyncResultDto>>
{
    private readonly IAppDbContext _context;
    private readonly ICurrentUserService _currentUser;
    private readonly IUserAccessCacheService? _accessCache;

    public BatchSyncCheckInCommandHandler(
        IAppDbContext context,
        ICurrentUserService currentUser,
        IUserAccessCacheService? accessCache = null)
    {
        _context = context;
        _currentUser = currentUser;
        _accessCache = accessCache;
    }

    public async Task<ApiResponse<BatchSyncResultDto>> Handle(BatchSyncCheckInCommand request, CancellationToken cancellationToken)
    {
        var ev = await _context.Events
            .AsNoTracking()
            .Where(e => e.Id == request.EventId)
            .Select(e => new { e.Id, e.OrganizerId })
            .FirstOrDefaultAsync(cancellationToken);

        if (ev == null)
            throw new NotFoundException("Sự kiện", request.EventId);

        var access = await UserAccessResolver.ResolveAsync(_currentUser, _accessCache, cancellationToken);
        var staffUserId = access.UserId;
        if (staffUserId.HasValue && !access.IsActive)
            throw new AppException("Tài khoản của bạn đã bị khóa hoặc không có quyền đồng bộ soát vé.", 403);

        var isAdminOrStaff = access.IsAdmin || access.IsStaff || access.HasGlobalScopeFor("checkin.sync");
        if (!isAdminOrStaff)
        {
            if (!staffUserId.HasValue)
                throw new AppException("Vui lòng đăng nhập để đồng bộ soát vé.", 401);
            if (ev.OrganizerId != staffUserId.Value)
                throw new AppException("Bạn không có quyền đồng bộ vé soát cổng cho sự kiện của đơn vị khác.", 403);
        }

        var normalizedCodes = request.Items
            .Select(i => i.TicketCode.Trim().ToUpperInvariant())
            .Where(c => !string.IsNullOrEmpty(c))
            .Distinct()
            .ToList();

        var tickets = await _context.Tickets
            .AsNoTracking()
            .Where(t => t.EventId == request.EventId && normalizedCodes.Contains(t.TicketCode.ToUpper()))
            .Select(t => new { t.Id, t.TicketCode, t.Status })
            .ToListAsync(cancellationToken);

        int success = 0;
        int already = 0;
        int notFound = 0;

        using (var transaction = await _context.BeginTransactionAsync(cancellationToken: cancellationToken))
        {
            try
            {
                foreach (var item in request.Items)
                {
                    var codeKey = item.TicketCode.Trim();
                    var ticket = tickets.FirstOrDefault(t => string.Equals(t.TicketCode, codeKey, StringComparison.OrdinalIgnoreCase));
                    if (ticket == null || ticket.Status == TicketStatus.Cancelled)
                    {
                        notFound++;
                        continue;
                    }

                    var scannedAtUtc = DateTimeHelper.ToUtc(item.ScannedAt);
                    var scannedAtVn = DateTimeHelper.ToVietnamTime(scannedAtUtc);

                    var marked = await _context.TryMarkTicketCheckedInAsync(ticket.Id, staffUserId, scannedAtUtc, cancellationToken);
                    if (!marked)
                    {
                        already++;
                        _context.CheckInLogs.Add(new CheckInLog
                        {
                            TicketId = ticket.Id,
                            ScannedByUserId = staffUserId,
                            Status = CheckInStatus.AlreadyUsed,
                            Message = $"Offline Batch Sync: vé đã được check-in trước đó. Quét offline lúc {scannedAtVn:HH:mm:ss dd/MM/yyyy}",
                            ScannedAt = scannedAtUtc
                        });
                        continue;
                    }

                    _context.CheckInLogs.Add(new CheckInLog
                    {
                        TicketId = ticket.Id,
                        ScannedByUserId = staffUserId,
                        Status = CheckInStatus.Success,
                        Message = $"Offline Batch Sync thành công. Quét offline lúc {scannedAtVn:HH:mm:ss dd/MM/yyyy}",
                        ScannedAt = scannedAtUtc
                    });

                    success++;
                }

                await _context.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            catch
            {
                await transaction.RollbackAsync(CancellationToken.None);
                throw;
            }
        }

        var result = new BatchSyncResultDto(
            TotalSubmitted: request.Items.Count,
            SuccessfullySynced: success,
            AlreadyCheckedInCount: already,
            NotFoundCount: notFound
        );

        return ApiResponse<BatchSyncResultDto>.Ok(result, $"Đồng bộ thành công {success}/{request.Items.Count} vé quét ngoại tuyến.");
    }
}
