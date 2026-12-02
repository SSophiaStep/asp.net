using AutoMapper;
using StayHub.Catalog.Bll.Dtos;
using StayHub.Catalog.Dal.Abstractions;
using StayHub.Catalog.Domain.Entities;

namespace StayHub.Catalog.Bll.Mapping;

/// <summary>Профіль AutoMapper (Entity → DTO), підключається централізовано в AddCatalogServices.</summary>
public class CatalogProfile : Profile
{
    public CatalogProfile()
    {
        CreateMap<Hotel, HotelDto>();
        CreateMap<HotelDetail, HotelDetailDto>();
        CreateMap<Hotel, HotelDetailsDto>()
            .IncludeBase<Hotel, HotelDto>();

        CreateMap<Room, RoomDto>();
        CreateMap<RoomTypeAmenity, RoomTypeAmenityDto>()
            .ForMember(d => d.Code, o => o.MapFrom(s => s.Amenity.Code))
            .ForMember(d => d.Name, o => o.MapFrom(s => s.Amenity.Name));
        CreateMap<RoomType, RoomTypeDto>()
            .ForMember(d => d.HotelName, o => o.MapFrom(s => s.Hotel != null ? s.Hotel.Name : ""))
            .ForMember(d => d.Amenities, o => o.MapFrom(s => s.RoomTypeAmenities));

        CreateMap<Amenity, AmenityDto>();
        CreateMap<AmenityUsage, AmenityUsageDto>();
        CreateMap<RoomTypeAmenity, RecentlyAddedRoomTypeDto>()
            .ForMember(d => d.RoomTypeName, o => o.MapFrom(s => s.RoomType.Name))
            .ForMember(d => d.HotelId, o => o.MapFrom(s => s.RoomType.HotelId))
            .ForMember(d => d.HotelName, o => o.MapFrom(s => s.RoomType.Hotel.Name))
            .ForMember(d => d.AmenityCode, o => o.MapFrom(s => s.Amenity.Code));
    }
}
