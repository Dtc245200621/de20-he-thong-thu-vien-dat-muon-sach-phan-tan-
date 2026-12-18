namespace Library.Contracts;

public enum ReservationStatus
{
    Pending,
    Reserved,
    Rejected,
    Borrowed,
    Returned,
    Cancelled,
    Lost
}

public static class RoleNames
{
    public const string Reader = "Reader";
    public const string Librarian = "Librarian";
    public const string Admin = "Admin";
}

public sealed record BookDto(
    Guid Id,
    string Title,
    string Author,
    string Category,
    int PublishedYear,
    int AvailableCopies,
    int TotalCopies,
    string CoverKey,
    string Tag,
    string Description,
    string Isbn = "",
    string Publisher = "",
    string Language = "",
    decimal CoverPrice = 0,
    bool IsHidden = false);

public sealed record UserDto(Guid Id, string Name, string Email, string Phone);

public sealed record CreateReservationRequest(Guid UserId, Guid BookId);
public sealed record DirectLoanRequest(Guid UserId, Guid BookId, DateOnly? DueDate = null);
public sealed record ReservationAdminActionRequest(string Action);
public sealed record RegisterUserRequest(string Name, string Email, string Phone, string Password);
public sealed record BookWriteRequest(string Title, string Author, string Category, int PublishedYear, int TotalCopies, string CoverKey, string Tag, string Description, string Isbn = "", string Publisher = "", string Language = "", decimal CoverPrice = 0, bool IsHidden = false);
public sealed record ReaderAdminDto(Guid Id, string Name, string Email, string Phone, string Role, bool IsActive, string StudentCode, string ClassName, string ReaderType, string LibraryCardNumber, DateTimeOffset? LibraryCardIssuedAt, DateTimeOffset? LibraryCardExpiresAt, string CardStatus, string LockedReason, DateOnly? DateOfBirth, string PhotoUrl, string Department, string Address, int MaximumLoans, int LoanDays, int CurrentLoans, decimal OutstandingFine);
public sealed record AdminReaderWriteRequest(string Name, string Email, string Phone, string StudentCode, string ClassName, string ReaderType, DateOnly? DateOfBirth = null, string PhotoUrl = "", string Department = "", string Address = "");
public sealed record AdminReaderCreateRequest(string Name, string Email, string Phone, string StudentCode, string ClassName, string ReaderType, string Password, DateOnly? DateOfBirth = null, string PhotoUrl = "", string Department = "", string Address = "");
public sealed record LibraryCardDto(Guid Id, Guid ReaderId, string CardNumber, string Status, DateTimeOffset IssuedAt, DateTimeOffset ExpiresAt, string StatusReason, DateTimeOffset CreatedAt, DateTimeOffset? ClosedAt);
public sealed record LibraryStatisticsDto(int BookTitles, int TotalCopies, int AvailableCopies, int Readers, int PendingRequests, int ActiveLoans, int OverdueLoans, IReadOnlyList<PopularBookDto> PopularBooks);
public sealed record PopularBookDto(Guid BookId, string Title, int LoanCount);

public sealed record ReservationDto(
    Guid Id,
    Guid BookId,
    string BookTitle,
    Guid UserId,
    string UserName,
    ReservationStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? DueAt,
    int RenewalCount = 0,
    decimal FineAmount = 0,
    decimal FinePaidAmount = 0,
    decimal FineWaivedAmount = 0,
    string FineWaiverReason = "");

public sealed record ReaderStatusRequest(bool IsActive, string Reason = "");
public sealed record BookVisibilityRequest(bool IsHidden);
public sealed record ReaderCardRequest(string Action, string Reason = "");
public sealed record FinePaymentRequest(decimal Amount, string Note = "");
public sealed record FineWaiverRequest(decimal Amount, string Reason);

public sealed record ReservationRequestedMessage(Guid ReservationId, Guid BookId);

public static class QueueNames
{
    public const string Reservations = "library.reservations";
    public const string DeadLetters = "library.reservations.dead";
}
