using Library.Contracts;

namespace Library.Data;

public sealed class Book
{
    public Guid Id { get; set; }
    public required string Title { get; set; }
    public required string Author { get; set; }
    public required string Category { get; set; }
    public int PublishedYear { get; set; }
    public int TotalCopies { get; set; }
    public int AvailableCopies { get; set; }
    public required string CoverKey { get; set; }
    public required string Tag { get; set; }
    public required string Description { get; set; }
    public string Isbn { get; set; } = "";
    public string Publisher { get; set; } = "";
    public string Language { get; set; } = "";
    public decimal CoverPrice { get; set; }
    public bool IsHidden { get; set; }
    public ICollection<Reservation> Reservations { get; set; } = new List<Reservation>();
}

public sealed class LibraryUser
{
    public Guid Id { get; set; }
    public required string Name { get; set; }
    public required string Email { get; set; }
    public required string Phone { get; set; }
    public string Role { get; set; } = RoleNames.Reader;
    public bool IsActive { get; set; } = true;
    public string? PasswordHash { get; set; }
    public string? PasswordResetTokenHash { get; set; }
    public DateTimeOffset? PasswordResetExpiresAt { get; set; }
    public string StudentCode { get; set; } = "";
    public string ClassName { get; set; } = "";
    public string ReaderType { get; set; } = "Student";
    public string LibraryCardNumber { get; set; } = "";
    public DateTimeOffset? LibraryCardExpiresAt { get; set; }
    public string LockedReason { get; set; } = "";
    public DateOnly? DateOfBirth { get; set; }
    public string PhotoUrl { get; set; } = "";
    public string Department { get; set; } = "";
    public string Address { get; set; } = "";
    public ICollection<Reservation> Reservations { get; set; } = new List<Reservation>();
    public ICollection<LibraryCard> Cards { get; set; } = new List<LibraryCard>();
}

public sealed class LibraryCard
{
    public Guid Id { get; set; }
    public Guid ReaderId { get; set; }
    public LibraryUser Reader { get; set; } = null!;
    public required string CardNumber { get; set; }
    public required string Status { get; set; }
    public DateTimeOffset IssuedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public string StatusReason { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ClosedAt { get; set; }
}

public sealed class Reservation
{
    public Guid Id { get; set; }
    public Guid BookId { get; set; }
    public Book Book { get; set; } = null!;
    public Guid UserId { get; set; }
    public LibraryUser User { get; set; } = null!;
    public ReservationStatus Status { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? DueAt { get; set; }
    public int RenewalCount { get; set; }
    public decimal FineAmount { get; set; }
    public decimal FinePaidAmount { get; set; }
    public decimal FineWaivedAmount { get; set; }
    public string FineWaiverReason { get; set; } = "";
}

public sealed class OutboxMessage
{
    public Guid Id { get; set; }
    public required string Type { get; set; }
    public required string Payload { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? PublishedAt { get; set; }
    public int Attempts { get; set; }
}
