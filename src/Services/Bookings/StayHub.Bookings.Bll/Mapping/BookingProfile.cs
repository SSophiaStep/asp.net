using AutoMapper;
using StayHub.Bookings.Bll.Dtos;
using StayHub.Bookings.Domain.Models;

namespace StayHub.Bookings.Bll.Mapping;

/// <summary>
/// Усі профілі мапінгу зібрано централізовано в BLL. Коректність конфігурації
/// перевіряється тестом (MappingTests → AssertConfigurationIsValid).
/// </summary>
public class BookingProfile : Profile
{
    public BookingProfile()
    {
        // ROWVERSION (byte[8]) <-> base64-рядок у DTO
        CreateMap<byte[], string>().ConvertUsing(bytes => Convert.ToBase64String(bytes));

        // ---------- Guests
        CreateMap<Guest, GuestDto>();
        CreateMap<CreateGuestDto, Guest>()
            .ForMember(d => d.Id, o => o.Ignore())
            .ForMember(d => d.CreatedAt, o => o.Ignore())
            .ForMember(d => d.UpdatedAt, o => o.Ignore())
            .ForMember(d => d.IsDeleted, o => o.Ignore())
            .ForMember(d => d.RowVersion, o => o.Ignore());
        CreateMap<UpdateGuestDto, Guest>()
            .IncludeBase<CreateGuestDto, Guest>();

        // ---------- Rooms
        CreateMap<Room, RoomDto>();
        CreateMap<UpsertRoomDto, Room>()
            .ForMember(d => d.SyncedAt, o => o.Ignore());

        // ---------- Bookings
        CreateMap<BookingDetails, BookingDetailsDto>();
        CreateMap<BookingRoom, BookingRoomDto>();
        CreateMap<Booking, BookingSummaryDto>();
        CreateMap<Booking, BookingDto>()
            .IncludeBase<Booking, BookingSummaryDto>()
            .ForMember(d => d.PaidAmount, o => o.Ignore())     // рахується з Payments у сервісі
            .ForMember(d => d.AmountDue, o => o.Ignore());
        CreateMap<BookingStatusChange, BookingStatusChangeDto>();

        // ---------- Payments
        CreateMap<Payment, PaymentDto>();
    }
}
