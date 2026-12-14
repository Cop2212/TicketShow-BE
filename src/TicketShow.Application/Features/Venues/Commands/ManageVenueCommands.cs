using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using TicketShow.Application.Common.Exceptions;
using TicketShow.Application.Common.Helpers;
using TicketShow.Application.Common.Interfaces;
using TicketShow.Application.Common.Models;
using TicketShow.Application.Features.Venues.DTOs;
using TicketShow.Application.Features.Venues.Queries;
using TicketShow.Domain.Enums;

namespace TicketShow.Application.Features.Venues.Commands;

public record UpdateVenueCommand : IRequest<ApiResponse<VenueDetailDto>>
{
    public Guid Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public string? Description { get; init; }
    public string Address { get; init; } = string.Empty;
    public string City { get; init; } = string.Empty;
    public string? ImageUrl { get; init; }
    public VenueType VenueType { get; init; } = VenueType.SeatedOnly;
    public int SeatedCapacity { get; init; }
    public int StandingCapacity { get; init; }
    public int TotalCapacity { get; init; }
    public string MasterLayoutJson { get; init; } = "{}";
}

public class UpdateVenueCommandValidator : AbstractValidator<UpdateVenueCommand>
{
    public UpdateVenueCommandValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.Name).NotEmpty().MaximumLength(255);
        RuleFor(x => x.Address).NotEmpty().MaximumLength(500);
        RuleFor(x => x.City).NotEmpty().MaximumLength(100);
        RuleFor(x => x.SeatedCapacity).GreaterThanOrEqualTo(0);
        RuleFor(x => x.StandingCapacity).GreaterThanOrEqualTo(0);
        RuleFor(x => x.TotalCapacity).GreaterThan(0).WithMessage("Tổng sức chứa địa điểm phải lớn hơn 0.");
        RuleFor(x => x.StandingCapacity)
            .GreaterThan(0)
            .When(x => x.VenueType == VenueType.StandingOnly || x.VenueType == VenueType.Hybrid)
            .WithMessage("Địa điểm sân đứng / hỗn hợp phải có sức chứa đứng (StandingCapacity) lớn hơn 0.");
        RuleFor(x => x.SeatedCapacity)
            .GreaterThan(0)
            .When(x => x.VenueType == VenueType.SeatedOnly || x.VenueType == VenueType.Hybrid)
            .WithMessage("Địa điểm có khán đài ghế ngồi phải có sức chứa ghế (SeatedCapacity) lớn hơn 0.");
    }
}

public record ApproveVenueCommand(Guid VenueId, bool IsApproved, string? Reason = null) : IRequest<ApiResponse<bool>>;

public class UpdateVenueCommandHandler : IRequestHandler<UpdateVenueCommand, ApiResponse<VenueDetailDto>>
{
    private readonly IAppDbContext _context;
    private readonly ICurrentUserService _currentUser;
    private readonly ISender _mediator;
    private readonly IUserAccessCacheService? _accessCache;

    public UpdateVenueCommandHandler(
        IAppDbContext context,
        ICurrentUserService currentUser,
        ISender mediator,
        IUserAccessCacheService? accessCache = null)
    {
        _context = context;
        _currentUser = currentUser;
        _mediator = mediator;
        _accessCache = accessCache;
    }

    public async Task<ApiResponse<VenueDetailDto>> Handle(UpdateVenueCommand request, CancellationToken cancellationToken)
    {
        var venue = await _context.Venues.FirstOrDefaultAsync(v => v.Id == request.Id, cancellationToken);
        if (venue == null)
            throw new NotFoundException("Địa điểm", request.Id);

        var access = await UserAccessResolver.ResolveAsync(_currentUser, _accessCache, cancellationToken);
        if (!access.UserId.HasValue)
            throw new AppException("Vui lòng đăng nhập để chỉnh sửa địa điểm.", 401);
        if (!access.IsActive)
            throw new AppException("Tài khoản đã bị khóa hoặc không có quyền chỉnh sửa địa điểm.", 403);

        var isAdmin = access.IsAdmin;
        if (!isAdmin && venue.OwnerId != access.UserId.Value)
            throw new AppException("Bạn không có quyền chỉnh sửa địa điểm thuộc quyền sở hữu của người khác.", 403);

        int seated = request.VenueType == VenueType.StandingOnly ? 0 : request.SeatedCapacity;
        int standing = request.VenueType == VenueType.SeatedOnly ? 0 : request.StandingCapacity;
        int newTotal = seated + standing > 0 ? seated + standing : request.TotalCapacity;
        string trimmedName = request.Name.Trim();
        string nextLayout = !string.IsNullOrWhiteSpace(request.MasterLayoutJson)
            ? request.MasterLayoutJson
            : venue.MasterLayoutJson;

        bool structuralChanged =
            !string.Equals(venue.Name, trimmedName, StringComparison.Ordinal) ||
            venue.VenueType != request.VenueType ||
            venue.SeatedCapacity != seated ||
            venue.StandingCapacity != standing ||
            venue.TotalCapacity != newTotal ||
            !string.Equals(venue.MasterLayoutJson, nextLayout, StringComparison.Ordinal);

        venue.Name = trimmedName;
        venue.Description = request.Description?.Trim();
        venue.Address = request.Address.Trim();
        venue.City = request.City.Trim();
        venue.ImageUrl = request.ImageUrl?.Trim();
        venue.VenueType = request.VenueType;
        venue.SeatedCapacity = seated;
        venue.StandingCapacity = standing;
        venue.TotalCapacity = newTotal;
        venue.MasterLayoutJson = nextLayout;

        if (!isAdmin && venue.Status == VenueStatus.Approved && structuralChanged)
        {
            venue.Status = VenueStatus.PendingApproval;
        }

        await _context.SaveChangesAsync(cancellationToken);
        return await _mediator.Send(new GetVenueDetailQuery(venue.Id.ToString()), cancellationToken);
    }
}

public class ApproveVenueCommandHandler : IRequestHandler<ApproveVenueCommand, ApiResponse<bool>>
{
    private readonly IAppDbContext _context;

    public ApproveVenueCommandHandler(IAppDbContext context) => _context = context;

    public async Task<ApiResponse<bool>> Handle(ApproveVenueCommand request, CancellationToken cancellationToken)
    {
        var venue = await _context.Venues.FirstOrDefaultAsync(v => v.Id == request.VenueId, cancellationToken);
        if (venue == null)
            throw new NotFoundException("Địa điểm", request.VenueId);

        venue.Status = request.IsApproved ? VenueStatus.Approved : VenueStatus.Suspended;
        await _context.SaveChangesAsync(cancellationToken);

        var msg = request.IsApproved ? "Phê duyệt địa điểm lên sàn thành công." : "Đã tạm dừng / từ chối địa điểm.";
        return ApiResponse<bool>.Ok(true, msg);
    }
}
