using AutoMapper;
using Microsoft.Extensions.Logging;
using StayHub.Catalog.Bll.Abstractions;
using StayHub.Catalog.Bll.Dtos;
using StayHub.Catalog.Bll.Specifications;
using StayHub.Catalog.Dal.Abstractions;
using StayHub.Catalog.Domain.Entities;
using StayHub.Catalog.Domain.Exceptions;

namespace StayHub.Catalog.Bll.Services;

/// <summary>
/// Бізнес-логіка готелів. Сервіс не працює з EF напряму — лише через репозиторії та Unit of Work.
/// Правила самої сутності (зірковість 1..5, формат slug) перевіряє сутність; сервіс — правила,
/// для яких потрібні інші дані з БД (унікальність slug, наявність типів номерів).
/// </summary>
public sealed class HotelService(IUnitOfWork uow, IMapper mapper, ILogger<HotelService> logger) : IHotelService
{
    public const int MaxPageSize = 100;

    public async Task<PagedResult<HotelDto>> GetListAsync(HotelQuery query, CancellationToken ct = default)
    {
        var page = Math.Max(query.Page, 1);
        var pageSize = Math.Clamp(query.PageSize, 1, MaxPageSize);
        query.Page = page;

        // фільтрація, сортування і Skip/Take виконуються в SQL (OFFSET … FETCH), а не в пам'яті
        var spec = new HotelsFilterSpec(query, pageSize);
        var items = await uow.Hotels.ListAsync(spec, ct);
        var total = await uow.Hotels.CountAsync(spec, ct);              // COUNT(*) з тими самими WHERE

        return new PagedResult<HotelDto>(mapper.Map<List<HotelDto>>(items), total, page, pageSize);
    }

    public async Task<HotelDetailsDto> GetByIdAsync(int id, CancellationToken ct = default)
    {
        var hotel = await uow.Hotels.GetWithDetailsAsync(id, ct: ct)    // eager loading: один запит
                    ?? throw EntityNotFoundException.For<Hotel>(id);
        return mapper.Map<HotelDetailsDto>(hotel);
    }

    public async Task<HotelDetailsDto> CreateAsync(CreateHotelDto input, CancellationToken ct = default)
    {
        using var activity = Telemetry.Source.StartActivity("Hotel.Create");
        activity?.SetTag("hotel.slug", input.Slug);

        if (await uow.Hotels.ExistsBySlugAsync(input.Slug, ct: ct))
            throw new ConflictException($"Hotel with slug '{input.Slug}' already exists");

        var hotel = new Hotel(input.Name, input.Slug, input.City, input.Address, input.StarRating);
        ApplyDetail(hotel, input.Detail);

        await uow.Hotels.AddAsync(hotel, ct);
        await uow.SaveChangesAsync(ct);                                  // один SaveChanges на операцію

        logger.LogInformation("Hotel {HotelId} created with slug {Slug}", hotel.Id, hotel.Slug);
        return await GetByIdAsync(hotel.Id, ct);
    }

    public async Task<HotelDetailsDto> UpdateAsync(int id, UpdateHotelDto input, CancellationToken ct = default)
    {
        using var activity = Telemetry.Source.StartActivity("Hotel.Update");
        activity?.SetTag("hotel.id", id);

        var hotel = await uow.Hotels.GetWithDetailsAsync(id, asTracking: true, ct)
                    ?? throw EntityNotFoundException.For<Hotel>(id);

        if (hotel.Slug != input.Slug && await uow.Hotels.ExistsBySlugAsync(input.Slug, excludeId: id, ct))
            throw new ConflictException($"Hotel with slug '{input.Slug}' already exists");

        hotel.Rename(input.Name);
        hotel.SetSlug(input.Slug);
        hotel.Relocate(input.City, input.Address);
        hotel.ChangeStarRating(input.StarRating);
        ApplyDetail(hotel, input.Detail);

        await uow.SaveChangesAsync(ct);
        logger.LogInformation("Hotel {HotelId} updated", id);
        return mapper.Map<HotelDetailsDto>(hotel);
    }

    public async Task PublishAsync(int id, bool publish, CancellationToken ct = default)
    {
        var hotel = await uow.Hotels.GetByIdAsync(id, ct) ?? throw EntityNotFoundException.For<Hotel>(id);
        if (publish) hotel.Publish(); else hotel.Unpublish();
        await uow.SaveChangesAsync(ct);
        logger.LogInformation("Hotel {HotelId} published={Published}", id, publish);
    }

    public async Task DeleteAsync(int id, CancellationToken ct = default)
    {
        var hotel = await uow.Hotels.GetWithDetailsAsync(id, asTracking: true, ct)
                    ?? throw EntityNotFoundException.For<Hotel>(id);

        if (hotel.RoomTypes.Count > 0)
            throw new ConflictException("Hotel has room types and cannot be deleted; unpublish it instead");

        uow.Hotels.Delete(hotel);                                        // HotelDetail видаляється каскадом
        await uow.SaveChangesAsync(ct);
        logger.LogInformation("Hotel {HotelId} deleted", id);
    }

    private static void ApplyDetail(Hotel hotel, HotelDetailInputDto? detail)
    {
        if (detail is null) return;
        hotel.SetDetail(detail.Description, detail.CheckInTime, detail.CheckOutTime,
            detail.Phone, detail.Email, detail.Latitude, detail.Longitude);
    }
}
