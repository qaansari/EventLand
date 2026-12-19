namespace EventLand.Application.Dtos;

public record EventSummaryDto(
    int Id,
    string Title,
    string Status,
    bool IsFeatured,
    int CountryId,
    string? CountryName,
    int CityId,
    string CityName,
    int VenueId,
    string VenueName,
    int? AuditoriumId,
    string? AuditoriumName,
    DateTimeOffset StartDateUtc,
    DateTimeOffset EndDateUtc,
    string PriceRange,
    decimal StartingPrice,
    string TicketingType,
    string Banner,
    string? ScarcityText,
    int OrganizerId,
    string OrganizerName,
    List<TagDto> Tags,
    List<EventShowDto>? Shows = null,
    string EventType = "Event",
    string VenueEnvironment = "Indoor",
    bool IsPublished = true
);

public record EventShowDto(
    int Id,
    int EventId,
    string ShowTitle,
    DateTimeOffset StartTimeUtc,
    DateTimeOffset EndTimeUtc,
    List<TicketTierDto> TicketTiers,
    bool IsClosed = false,
    bool IsExpired = false
);

public record EventDetailDto(
    int Id,
    string Title,
    string Status,
    bool IsFeatured,
    int CountryId,
    string? CountryName,
    int CityId,
    string CityName,
    int VenueId,
    string VenueName,
    int? AuditoriumId,
    string? AuditoriumName,
    DateTimeOffset StartDateUtc,
    DateTimeOffset EndDateUtc,
    string PriceRange,
    decimal StartingPrice,
    string TicketingType,
    string Banner,
    string Description,
    string? ScarcityText,
    OrganizerDto Organizer,
    List<EventShowDto> Shows,
    List<TicketTierDto> TicketTiers,
    List<SeatingZoneDto> SeatingZones,
    List<TagDto> Tags,
    string? SeatChartUrl = null,
    string EventType = "Event",
    string AttractionsOrActivities = "X",
    string VenueEnvironment = "Indoor",
    string? DressCode = null,
    bool FoodDrinksAvailable = false,
    bool FoodDrinksIncluded = false,
    bool PetsAllowed = false,
    bool ParkingAvailable = false,
    bool ValetAvailable = false,
    string SeatingArrangement = "Seating",
    bool WheelchairAccessible = false,
    string AudienceRestrictions = "[]",
    string FoodDrinksRestrictions = "[]",
    string SmokingRestrictions = "[]",
    string TicketNameChangeAllowed = "Yes",
    string TicketNamePolicy = "Only the person whose name is on the ticket can use the ticket",
    string TicketDaysInterchangeable = "No",
    bool IsPublished = true,
    int OrganizerId = 0
);

public record TicketTierDto(
    int Id,
    int EventId,
    int? EventShowId,
    string Name,
    string Description,
    decimal Price,
    int AvailableQuantity,
    int SoldCount,
    int MaxPerOrder,
    int SortOrder,
    string? RowRange = null,
    string Status = "Available"
);

public record SeatingZoneDto(
    int Id,
    int EventId,
    string Zone,
    int Rows,
    int Cols,
    decimal Price,
    int TotalCapacity,
    int SortOrder,
    string? LayoutJson,
    List<SeatDto> Seats
);

public record SeatDto(
    int Id,
    int ZoneId,
    int Row,
    int Col,
    string Label,
    string Status,
    decimal? Price = null
);

public record TagDto(
    int Id,
    string Name,
    string Slug
);

public record OrganizerDto(
    int Id,
    string Name,
    string Email,
    string Phone,
    string? LogoUrl,
    string? WebsiteUrl,
    bool IsVerified,
    string BrandName = "",
    string CompanyType = "Individual",
    string RegisteredAddress = "",
    string? CompanyNtn = null,
    string? Description = null,
    string InstagramUrl = "",
    string? FacebookUrl = null
);
