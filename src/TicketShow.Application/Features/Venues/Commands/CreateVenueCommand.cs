using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using TicketShow.Application.Common.Exceptions;
using TicketShow.Application.Common.Helpers;
using TicketShow.Application.Common.Interfaces;
using TicketShow.Application.Common.Models;
using TicketShow.Application.Features.Venues.DTOs;
using TicketShow.Application.Features.Venues.Queries;
using TicketShow.Domain.Entities;
using TicketShow.Domain.Enums;

namespace TicketShow.Application.Features.Venues.Commands;

public record CreateVenueCommand : IRequest<ApiResponse<VenueDetailDto>>
{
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

public class CreateVenueCommandValidator : AbstractValidator<CreateVenueCommand>
{
    public CreateVenueCommandValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(255).WithMessage("Tên địa điểm không được để trống.");
        RuleFor(x => x.Address).NotEmpty().MaximumLength(500).WithMessage("Địa chỉ không được để trống.");
        RuleFor(x => x.City).NotEmpty().MaximumLength(100).WithMessage("Tỉnh/Thành phố không được để trống.");
        RuleFor(x => x.SeatedCapacity).GreaterThanOrEqualTo(0);
        RuleFor(x => x.StandingCapacity).GreaterThanOrEqualTo(0);
        RuleFor(x => x.TotalCapacity).GreaterThan(0).WithMessage("Sức chứa phải lớn hơn 0.");
        RuleFor(x => x.StandingCapacity)
            .GreaterThan(0)
            .When(x => x.VenueType == VenueType.StandingOnly || x.VenueType == VenueType.Hybrid)
            .WithMessage("Địa điểm sân đứng / hỗn hợp phải có sức chứa đứng (StandingCapacity) lớn hơn 0.");
        RuleFor(x => x.SeatedCapacity)
            .GreaterThan(0)
            .When(x => x.VenueType == VenueType.SeatedOnly || x.VenueType == VenueType.Hybrid)
            .WithMessage("Địa điểm có khán đài ghế ngồi phải có sức chứa ghế (SeatedCapacity) lớn hơn 0.");
        RuleFor(x => x.MasterLayoutJson).NotEmpty().WithMessage("Cấu hình sơ đồ ghế Master không được để trống.");
    }
}

public class CreateVenueCommandHandler : IRequestHandler<CreateVenueCommand, ApiResponse<VenueDetailDto>>
{
    private readonly IAppDbContext _context;
    private readonly ICurrentUserService _currentUser;
    private readonly ISender _mediator;

    public CreateVenueCommandHandler(IAppDbContext context, ICurrentUserService currentUser, ISender mediator)
    {
        _context = context;
        _currentUser = currentUser;
        _mediator = mediator;
    }

    public async Task<ApiResponse<VenueDetailDto>> Handle(CreateVenueCommand request, CancellationToken cancellationToken)
    {
        var ownerId = _currentUser.UserId
            ?? throw new AppException("Vui lòng đăng nhập để đăng ký địa điểm mới.", 401);

        var slug = await SlugGenerator.GenerateUniqueAsync(
            request.Name,
            (candidate, ct) => _context.Venues.AnyAsync(v => v.Slug == candidate, ct),
            cancellationToken);

        int seated = request.VenueType == VenueType.StandingOnly ? 0 : request.SeatedCapacity;
        int standing = request.VenueType == VenueType.SeatedOnly ? 0 : request.StandingCapacity;
        int total = seated + standing > 0 ? seated + standing : request.TotalCapacity;

        var venue = new Venue
        {
            OwnerId = ownerId,
            Name = request.Name.Trim(),
            Slug = slug,
            Description = request.Description?.Trim(),
            Address = request.Address.Trim(),
            City = request.City.Trim(),
            ImageUrl = request.ImageUrl?.Trim(),
            VenueType = request.VenueType,
            SeatedCapacity = seated,
            StandingCapacity = standing,
            TotalCapacity = total,
            MasterLayoutJson = string.IsNullOrWhiteSpace(request.MasterLayoutJson) ? "{}" : request.MasterLayoutJson,
            Status = VenueStatus.PendingApproval
        };

        _context.Venues.Add(venue);
        await _context.SaveChangesAsync(cancellationToken);

        return await _mediator.Send(new GetVenueDetailQuery(venue.Id.ToString()), cancellationToken);
    }
}
