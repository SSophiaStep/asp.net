using AutoMapper;
using Microsoft.Extensions.Logging;
using StayHub.Bookings.Bll.Abstractions;
using StayHub.Bookings.Bll.Dtos;
using StayHub.Bookings.Dal.Abstractions;
using StayHub.Bookings.Domain.Exceptions;
using StayHub.Bookings.Domain.Models;

namespace StayHub.Bookings.Bll.Services;

public sealed class GuestService(IUnitOfWork uow, IMapper mapper, ILogger<GuestService> logger) : IGuestService
{
    public async Task<GuestDto> GetByIdAsync(long id, CancellationToken ct = default)
    {
        var guest = await uow.Guests.GetByIdAsync(id, ct)
                    ?? throw new NotFoundException($"Guest {id} not found");
        return mapper.Map<GuestDto>(guest);
    }

    public async Task<PagedResultDto<GuestDto>> SearchAsync(string? search, int page, int pageSize,
        CancellationToken ct = default)
    {
        if (page < 1) throw new ValidationException("page", "Page must be >= 1");
        if (pageSize is < 1 or > 100) throw new ValidationException("pageSize", "PageSize must be between 1 and 100");

        var result = await uow.Guests.SearchAsync(search, page, pageSize, ct);
        return new PagedResultDto<GuestDto>
        {
            Items = mapper.Map<List<GuestDto>>(result.Items),
            Page = result.Page,
            PageSize = result.PageSize,
            TotalCount = result.TotalCount,
            TotalPages = (int)Math.Ceiling(result.TotalCount / (double)result.PageSize)
        };
    }

    public async Task<GuestDto> CreateAsync(CreateGuestDto input, CancellationToken ct = default)
    {
        if (await uow.Guests.GetByEmailAsync(input.Email, ct) is not null)
            throw new BusinessConflictException("Guest with this email already exists");

        var created = await uow.Guests.CreateAsync(mapper.Map<Guest>(input), ct);
        logger.LogInformation("Guest {GuestId} created", created.Id);
        return mapper.Map<GuestDto>(created);
    }

    public async Task<GuestDto> UpdateAsync(long id, UpdateGuestDto input, CancellationToken ct = default)
    {
        var expected = RowVersionToken.Parse(input.RowVersion);

        var other = await uow.Guests.GetByEmailAsync(input.Email, ct);
        if (other is not null && other.Id != id)
            throw new BusinessConflictException("Another guest already uses this email");

        var guest = mapper.Map<Guest>(input);
        guest.Id = id;

        var updated = await uow.Guests.UpdateAsync(guest, expected, ct);
        logger.LogInformation("Guest {GuestId} updated", id);
        return mapper.Map<GuestDto>(updated);
    }

    public async Task DeleteAsync(long id, CancellationToken ct = default)
    {
        if (!await uow.Guests.SoftDeleteAsync(id, ct))
            throw new NotFoundException($"Guest {id} not found");
        logger.LogInformation("Guest {GuestId} soft-deleted", id);
    }
}
