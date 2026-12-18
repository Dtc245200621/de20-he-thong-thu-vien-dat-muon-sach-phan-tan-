using Library.Contracts;
using Library.Data;
using Library.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using System.Net;
using System.Net.Mail;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Npgsql;

var builder = WebApplication.CreateBuilder(args);
// This app is often started directly from a developer terminal on Windows.
// Avoid the Windows Event Log provider, which can throw when the process has
// no Event Log write permission and abort otherwise handled HTTP requests.
builder.Logging.ClearProviders();
builder.Logging.AddConsole();
if (builder.Environment.IsDevelopment())
{
    // Use a clean, per-app key ring for local development. This avoids stale
    // keys from another Windows profile blocking cookie sign-in.
    var keyDirectory = new DirectoryInfo(Path.Combine(Path.GetTempPath(), "MocLibrary", "DataProtection-Keys"));
    keyDirectory.Create();
    builder.Services.AddDataProtection()
        .SetApplicationName("MocLibrary.PingApi")
        .PersistKeysToFileSystem(keyDirectory);
}
var connectionString = builder.Configuration.GetConnectionString("LibraryDb")
    ?? "Host=localhost;Port=5432;Database=library;Username=library;Password=library_dev";
builder.Services.AddDbContextFactory<LibraryDbContext>(options => options.UseNpgsql(connectionString));
builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(options =>
{
    options.Cookie.Name = "moc.library.session";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.Cookie.SecurePolicy = builder.Environment.IsDevelopment() ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
    options.ExpireTimeSpan = TimeSpan.FromHours(8);
    options.SlidingExpiration = true;
    options.Events.OnRedirectToLogin = context => { context.Response.StatusCode = StatusCodes.Status401Unauthorized; return Task.CompletedTask; };
    options.Events.OnRedirectToAccessDenied = context => { context.Response.StatusCode = StatusCodes.Status403Forbidden; return Task.CompletedTask; };
});
builder.Services.AddAuthorization();
builder.Services.AddRateLimiter(options => options.AddPolicy("auth", context =>
    RateLimitPartition.GetFixedWindowLimiter(context.Connection.RemoteIpAddress?.ToString() ?? "unknown", _ => new FixedWindowRateLimiterOptions
    {
        PermitLimit = 10, Window = TimeSpan.FromMinutes(1), QueueLimit = 0, AutoReplenishment = true
    })));
builder.Services.Configure<RabbitMqOptions>(builder.Configuration.GetSection("RabbitMq"));
builder.Services.AddSingleton(sp => sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<RabbitMqOptions>>().Value);
builder.Services.AddSingleton<RabbitMqPublisher>();
builder.Services.AddHostedService<OutboxPublisherService>();

var app = builder.Build();
app.UseExceptionHandler(errorApp => errorApp.Run(async context =>
{
    var exception = context.Features.Get<Microsoft.AspNetCore.Diagnostics.IExceptionHandlerFeature>()?.Error;
    var databaseUnavailable = false;
    for (var current = exception; current is not null; current = current.InnerException)
        if (current is NpgsqlException) { databaseUnavailable = true; break; }

    app.Logger.LogError(exception, "Request failed. Database unavailable: {DatabaseUnavailable}", databaseUnavailable);
    context.Response.StatusCode = databaseUnavailable ? StatusCodes.Status503ServiceUnavailable : StatusCodes.Status500InternalServerError;
    await context.Response.WriteAsJsonAsync(new
    {
        error = databaseUnavailable
            ? "Không kết nối được PostgreSQL. Hãy khởi động dịch vụ database rồi thử lại."
            : "Đã xảy ra lỗi máy chủ. Vui lòng thử lại."
    });
}));
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();
app.UseDefaultFiles();
app.UseStaticFiles();

// Keep the static UI and health endpoint available while PostgreSQL starts.
// Database initialization retries in the background so a delayed or missing
// database does not prevent Kestrel from binding the configured HTTP port.
_ = Task.Run(async () =>
{
    for (var attempt = 1; ; attempt++)
    {
        try
        {
            await using var scope = app.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<LibraryDbContext>();
            await LibrarySeeder.InitializeAsync(db, enableDemoAccounts: app.Environment.IsDevelopment());
            app.Logger.LogInformation("Library database initialization completed.");
            return;
        }
        catch (Exception exception)
        {
            app.Logger.LogWarning(exception, "Database initialization attempt {Attempt} failed; retrying in 2 seconds.", attempt);
            await Task.Delay(TimeSpan.FromSeconds(2));
        }
    }
});

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
app.MapPost("/auth/register", async (RegisterUserRequest request, HttpContext http, IDbContextFactory<LibraryDbContext> factory) =>
{
    var name = request.Name?.Trim(); var email = request.Email?.Trim().ToLowerInvariant(); var phone = new string((request.Phone ?? "").Where(char.IsDigit).ToArray());
    if (string.IsNullOrWhiteSpace(name) || name.Length > 160 || string.IsNullOrWhiteSpace(email) || !email.Contains('@') || email.Length > 254 || phone.Length is < 9 or > 15 || string.IsNullOrWhiteSpace(request.Password) || request.Password.Length < 8)
        return Results.BadRequest(new { error = "Vui lòng nhập họ tên, email hợp lệ, số điện thoại 9–15 số và mật khẩu tối thiểu 8 ký tự." });
    await using var db = await factory.CreateDbContextAsync(http.RequestAborted);
    if (await db.Users.AnyAsync(u => u.Email.ToLower() == email || u.Phone == phone, http.RequestAborted))
        return Results.Conflict(new { error = "Email hoặc số điện thoại đã được đăng ký." });
    var user = new LibraryUser { Id = Guid.NewGuid(), Name = name, Email = email, Phone = phone, Role = RoleNames.Reader, IsActive = true, LibraryCardNumber = $"MOC-{Guid.NewGuid():N}"[..16].ToUpperInvariant(), LibraryCardExpiresAt = DateTimeOffset.UtcNow.AddYears(1) };
    user.PasswordHash = new PasswordHasher<LibraryUser>().HashPassword(user, request.Password);
    var issuedAt = DateTimeOffset.UtcNow;
    user.Cards.Add(new LibraryCard { Id = Guid.NewGuid(), ReaderId = user.Id, CardNumber = user.LibraryCardNumber, Status = "Active", IssuedAt = issuedAt, ExpiresAt = user.LibraryCardExpiresAt.Value, CreatedAt = issuedAt });
    db.Users.Add(user);
    try { await db.SaveChangesAsync(http.RequestAborted); }
    catch (DbUpdateException) { return Results.Conflict(new { error = "Email hoặc số điện thoại đã được đăng ký." }); }
    var claims = new[] { new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()), new Claim(ClaimTypes.Name, user.Name), new Claim(ClaimTypes.Email, user.Email), new Claim("phone", user.Phone), new Claim(ClaimTypes.Role, user.Role) };
    await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme)));
    return Results.Created("/auth/me", new { user = new UserDto(user.Id, user.Name, user.Email, user.Phone), role = user.Role });
}).RequireRateLimiting("auth");
app.MapPost("/auth/login", async (LoginRequest request, HttpContext http, IDbContextFactory<LibraryDbContext> factory) =>
{
    if (string.IsNullOrWhiteSpace(request.Identifier) || string.IsNullOrEmpty(request.Password)) return Results.BadRequest(new { error = "Nhập email hoặc số điện thoại và mật khẩu." });
    await using var db = await factory.CreateDbContextAsync(http.RequestAborted);
    var identifier = request.Identifier.Trim();
    var user = await db.Users.FirstOrDefaultAsync(u => u.Email.ToLower() == identifier.ToLower(), http.RequestAborted);
    if (user is null && !identifier.Contains('@'))
    {
        var normalizedPhone = new string(identifier.Where(char.IsDigit).ToArray());
        user = await db.Users.FirstOrDefaultAsync(u => u.Phone == normalizedPhone, http.RequestAborted);
    }
    if (user?.Email.EndsWith("@example.com", StringComparison.OrdinalIgnoreCase) == true && !app.Environment.IsDevelopment()) return Results.Unauthorized();
    if (user is null || !user.IsActive || user.PasswordHash is null || new PasswordHasher<LibraryUser>().VerifyHashedPassword(user, user.PasswordHash, request.Password) == PasswordVerificationResult.Failed)
        return Results.Unauthorized();
    var claims = new[] { new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()), new Claim(ClaimTypes.Name, user.Name), new Claim(ClaimTypes.Email, user.Email), new Claim("phone", user.Phone), new Claim(ClaimTypes.Role, user.Role) };
    await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme)),
        new AuthenticationProperties { IsPersistent = request.RememberMe, AllowRefresh = true });
    return Results.Ok(new { user = new UserDto(user.Id, user.Name, user.Email, user.Phone), role = user.Role });
}).RequireRateLimiting("auth");
app.MapGet("/auth/me", (ClaimsPrincipal principal) =>
{
    var id = principal.FindFirstValue(ClaimTypes.NameIdentifier);
    return id is null ? Results.Unauthorized() : Results.Ok(new { id, name = principal.Identity?.Name, email = principal.FindFirstValue(ClaimTypes.Email), phone = principal.FindFirstValue("phone"), role = principal.FindFirstValue(ClaimTypes.Role) });
});
app.MapPost("/auth/logout", async (HttpContext http) =>
{
    await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    return Results.NoContent();
});
app.MapPost("/auth/forgot-password", async (ForgotPasswordRequest request, HttpContext http, IDbContextFactory<LibraryDbContext> factory, IConfiguration config, ILogger<Program> logger) =>
{
    const string generic = "Nếu email đã đăng ký, hướng dẫn đặt lại mật khẩu sẽ được gửi đến hộp thư của bạn.";
    if (string.IsNullOrWhiteSpace(request.Email) || !request.Email.Contains('@')) return Results.BadRequest(new { error = "Vui lòng nhập địa chỉ email hợp lệ." });
    await using var db = await factory.CreateDbContextAsync(http.RequestAborted);
    var email = request.Email.Trim().ToLowerInvariant();
    var user = await db.Users.FirstOrDefaultAsync(u => u.Email.ToLower() == email, http.RequestAborted);
    if (user is null) return Results.Ok(new { message = generic });

    var token = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
    user.PasswordResetTokenHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    user.PasswordResetExpiresAt = DateTimeOffset.UtcNow.AddMinutes(30);
    await db.SaveChangesAsync(http.RequestAborted);
    var configuredBaseUrl = config["App:PublicBaseUrl"];
    var baseUrl = string.IsNullOrWhiteSpace(configuredBaseUrl) ? $"{http.Request.Scheme}://{http.Request.Host}" : configuredBaseUrl.TrimEnd('/');
    var resetUrl = $"{baseUrl}/login.html?resetToken={Uri.EscapeDataString(token)}";
    var smtpHost = config["Smtp:Host"];
    if (!string.IsNullOrWhiteSpace(smtpHost))
    {
        try
        {
            using var mail = new MailMessage(config["Smtp:From"] ?? config["Smtp:UserName"] ?? "noreply@localhost", user.Email)
            {
                Subject = "Đặt lại mật khẩu Thư viện Mộc",
                Body = $"Bạn vừa yêu cầu đặt lại mật khẩu. Liên kết có hiệu lực trong 30 phút: {resetUrl}",
                IsBodyHtml = false
            };
            using var smtp = new SmtpClient(smtpHost, int.TryParse(config["Smtp:Port"], out var port) ? port : 587)
            {
                EnableSsl = bool.TryParse(config["Smtp:EnableSsl"], out var ssl) ? ssl : true,
                Credentials = string.IsNullOrWhiteSpace(config["Smtp:UserName"]) ? CredentialCache.DefaultNetworkCredentials : new NetworkCredential(config["Smtp:UserName"], config["Smtp:Password"])
            };
            await smtp.SendMailAsync(mail, http.RequestAborted);
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogError(ex, "Failed sending password reset email"); }
    }
    else if (app.Environment.IsDevelopment()) logger.LogWarning("SMTP is not configured. Development password reset link: {ResetUrl}", resetUrl);

    return app.Environment.IsDevelopment() && string.IsNullOrWhiteSpace(smtpHost)
        ? Results.Ok(new { message = generic, developmentResetUrl = resetUrl })
        : Results.Ok(new { message = generic });
}).RequireRateLimiting("auth");
app.MapPost("/auth/reset-password", async (ResetPasswordRequest request, IDbContextFactory<LibraryDbContext> factory, HttpContext http) =>
{
    if (string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrWhiteSpace(request.Token) || string.IsNullOrWhiteSpace(request.NewPassword) || request.NewPassword.Length < 8)
        return Results.BadRequest(new { error = "Mật khẩu mới cần ít nhất 8 ký tự và liên kết phải còn đầy đủ." });
    await using var db = await factory.CreateDbContextAsync(http.RequestAborted);
    var normalizedEmail = request.Email.Trim().ToLowerInvariant();
    var user = await db.Users.FirstOrDefaultAsync(u => u.Email.ToLower() == normalizedEmail, http.RequestAborted);
    var tokenHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(request.Token)));
    if (user?.PasswordResetTokenHash is null || user.PasswordResetExpiresAt <= DateTimeOffset.UtcNow || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(user.PasswordResetTokenHash), Encoding.UTF8.GetBytes(tokenHash)))
        return Results.BadRequest(new { error = "Liên kết đặt lại mật khẩu không hợp lệ hoặc đã hết hạn." });
    user.PasswordHash = new PasswordHasher<LibraryUser>().HashPassword(user, request.NewPassword);
    user.PasswordResetTokenHash = null; user.PasswordResetExpiresAt = null;
    await db.SaveChangesAsync(http.RequestAborted);
    return Results.Ok(new { message = "Mật khẩu đã được cập nhật. Bạn có thể đăng nhập." });
}).RequireRateLimiting("auth");
app.MapGet("/health/ready", async (IDbContextFactory<LibraryDbContext> factory, CancellationToken ct) =>
{
    await using var db = await factory.CreateDbContextAsync(ct);
    return await db.Database.CanConnectAsync(ct) ? Results.Ok(new { status = "ready" }) : Results.StatusCode(503);
});

app.MapGet("/books", async (string? q, string? category, ClaimsPrincipal principal, IDbContextFactory<LibraryDbContext> factory, CancellationToken ct, bool includeHidden = false) =>
{
    await using var db = await factory.CreateDbContextAsync(ct);
    var query = db.Books.AsNoTracking().AsQueryable();
    if (!includeHidden || !(principal.IsInRole(RoleNames.Admin) || principal.IsInRole(RoleNames.Librarian))) query = query.Where(b => !b.IsHidden);
    if (!string.IsNullOrWhiteSpace(q)) query = query.Where(b => EF.Functions.ILike(b.Title, $"%{q}%") || EF.Functions.ILike(b.Author, $"%{q}%") || EF.Functions.ILike(b.Isbn, $"%{q}%"));
    if (!string.IsNullOrWhiteSpace(category) && category != "Tất cả") query = query.Where(b => b.Category == category);
    var books = await query.OrderBy(b => b.Id).ToListAsync(ct);
    return Results.Ok(books.Select(ToBookDto));
});
app.MapGet("/books/{id:guid}", async (Guid id, IDbContextFactory<LibraryDbContext> factory, CancellationToken ct) =>
{
    await using var db = await factory.CreateDbContextAsync(ct);
    var book = await db.Books.AsNoTracking().FirstOrDefaultAsync(b => b.Id == id, ct);
    return book is null ? Results.NotFound() : Results.Ok(ToBookDto(book));
});
app.MapPost("/books", async (BookWriteRequest request, IDbContextFactory<LibraryDbContext> factory, CancellationToken ct) =>
{
    var error = ValidateBook(request); if (error is not null) return Results.BadRequest(new { error });
    await using var db = await factory.CreateDbContextAsync(ct);
    var book = new Book { Id = Guid.NewGuid(), Title = request.Title.Trim(), Author = request.Author.Trim(), Category = request.Category.Trim(), PublishedYear = request.PublishedYear,
        TotalCopies = request.TotalCopies, AvailableCopies = request.TotalCopies, CoverKey = request.CoverKey.Trim(), Tag = request.Tag.Trim(), Description = request.Description.Trim(), Isbn = request.Isbn.Trim(), Publisher = request.Publisher.Trim(), Language = request.Language.Trim(), CoverPrice = request.CoverPrice, IsHidden = request.IsHidden };
    db.Books.Add(book); await db.SaveChangesAsync(ct);
    return Results.Created($"/books/{book.Id}", ToBookDto(book));
}).RequireAuthorization(policy => policy.RequireRole(RoleNames.Librarian, RoleNames.Admin));
app.MapPut("/books/{id:guid}", async (Guid id, BookWriteRequest request, IDbContextFactory<LibraryDbContext> factory, CancellationToken ct) =>
{
    var error = ValidateBook(request); if (error is not null) return Results.BadRequest(new { error });
    await using var db = await factory.CreateDbContextAsync(ct);
    var book = await db.Books.FirstOrDefaultAsync(b => b.Id == id, ct);
    if (book is null) return Results.NotFound();
    var copiesInUse = book.TotalCopies - book.AvailableCopies;
    if (request.TotalCopies < copiesInUse) return Results.Conflict(new { error = $"Có {copiesInUse} bản đang được giữ hoặc cho mượn." });
    book.Title = request.Title.Trim(); book.Author = request.Author.Trim(); book.Category = request.Category.Trim(); book.PublishedYear = request.PublishedYear;
    book.TotalCopies = request.TotalCopies; book.AvailableCopies = request.TotalCopies - copiesInUse;
    book.CoverKey = request.CoverKey.Trim(); book.Tag = request.Tag.Trim(); book.Description = request.Description.Trim();
    book.Isbn = request.Isbn.Trim(); book.Publisher = request.Publisher.Trim(); book.Language = request.Language.Trim(); book.CoverPrice = request.CoverPrice; book.IsHidden = request.IsHidden;
    await db.SaveChangesAsync(ct); return Results.Ok(ToBookDto(book));
}).RequireAuthorization(policy => policy.RequireRole(RoleNames.Librarian, RoleNames.Admin));
app.MapDelete("/books/{id:guid}", async (Guid id, IDbContextFactory<LibraryDbContext> factory, CancellationToken ct) =>
{
    await using var db = await factory.CreateDbContextAsync(ct);
    var book = await db.Books.FirstOrDefaultAsync(b => b.Id == id, ct);
    if (book is null) return Results.NotFound();
    book.IsHidden = true; await db.SaveChangesAsync(ct); return Results.NoContent();
}).RequireAuthorization(policy => policy.RequireRole(RoleNames.Librarian, RoleNames.Admin));
app.MapGet("/admin/readers", async (IDbContextFactory<LibraryDbContext> factory, CancellationToken ct) =>
{
    await using var db = await factory.CreateDbContextAsync(ct);
    var readers = await db.Users.AsNoTracking().Include(u => u.Cards).Include(u => u.Reservations).Where(u => u.Role == RoleNames.Reader).OrderBy(u => u.Name).ToListAsync(ct);
    return Results.Ok(readers.Select(user => ToReaderAdminDto(user, user.Cards.Where(card => card.Status != "Replaced").OrderByDescending(card => card.CreatedAt).FirstOrDefault())).ToList());
}).RequireAuthorization(policy => policy.RequireRole(RoleNames.Admin));
app.MapPost("/admin/readers", async (AdminReaderCreateRequest request, IDbContextFactory<LibraryDbContext> factory, CancellationToken ct) =>
{
    var name = request.Name.Trim(); var email = request.Email.Trim().ToLowerInvariant(); var phone = new string(request.Phone.Where(char.IsDigit).ToArray());
    if (string.IsNullOrWhiteSpace(name) || !email.Contains('@') || phone.Length is < 9 or > 15 || request.Password.Length < 8 || request.ReaderType is not ("Student" or "Faculty" or "Guest")) return Results.BadRequest(new { error = "Kiểm tra họ tên, email, số điện thoại, nhóm bạn đọc và mật khẩu (tối thiểu 8 ký tự)." });
    await using var db = await factory.CreateDbContextAsync(ct);
    if (await db.Users.AnyAsync(u => u.Email.ToLower() == email || u.Phone == phone || (request.StudentCode != "" && u.StudentCode == request.StudentCode), ct)) return Results.Conflict(new { error = "Email, điện thoại hoặc mã sinh viên đã tồn tại." });
    var issuedAt = DateTimeOffset.UtcNow;
    var cardNumber = $"MOC-{Guid.NewGuid():N}"[..16].ToUpperInvariant();
    var user = new LibraryUser { Id = Guid.NewGuid(), Name = name, Email = email, Phone = phone, StudentCode = request.StudentCode.Trim(), ClassName = request.ClassName.Trim(), ReaderType = request.ReaderType, LibraryCardNumber = cardNumber, LibraryCardExpiresAt = issuedAt.AddYears(1), DateOfBirth = request.DateOfBirth, PhotoUrl = request.PhotoUrl.Trim(), Department = request.Department.Trim(), Address = request.Address.Trim() };
    user.PasswordHash = new PasswordHasher<LibraryUser>().HashPassword(user, request.Password);
    user.Cards.Add(new LibraryCard { Id = Guid.NewGuid(), ReaderId = user.Id, CardNumber = cardNumber, Status = "Active", IssuedAt = issuedAt, ExpiresAt = issuedAt.AddYears(1), CreatedAt = issuedAt });
    db.Users.Add(user); await db.SaveChangesAsync(ct);
    return Results.Created($"/admin/readers/{user.Id}", ToReaderAdminDto(user, user.Cards.First()));
}).RequireAuthorization(policy => policy.RequireRole(RoleNames.Admin));
app.MapPut("/admin/readers/{id:guid}", async (Guid id, AdminReaderWriteRequest request, IDbContextFactory<LibraryDbContext> factory, CancellationToken ct) =>
{
    var email = request.Email.Trim().ToLowerInvariant(); var phone = new string(request.Phone.Where(char.IsDigit).ToArray());
    if (string.IsNullOrWhiteSpace(request.Name) || !email.Contains('@') || phone.Length is < 9 or > 15 || request.ReaderType is not ("Student" or "Faculty" or "Guest")) return Results.BadRequest(new { error = "Thông tin bạn đọc không hợp lệ." });
    await using var db = await factory.CreateDbContextAsync(ct);
    var user = await db.Users.Include(u => u.Cards).Include(u => u.Reservations).FirstOrDefaultAsync(u => u.Id == id && u.Role == RoleNames.Reader, ct); if (user is null) return Results.NotFound();
    if (await db.Users.AnyAsync(u => u.Id != id && (u.Email.ToLower() == email || u.Phone == phone || (request.StudentCode != "" && u.StudentCode == request.StudentCode)), ct)) return Results.Conflict(new { error = "Email, điện thoại hoặc mã sinh viên đã được tài khoản khác sử dụng." });
    user.Name = request.Name.Trim(); user.Email = email; user.Phone = phone; user.StudentCode = request.StudentCode.Trim(); user.ClassName = request.ClassName.Trim(); user.ReaderType = request.ReaderType; user.DateOfBirth = request.DateOfBirth; user.PhotoUrl = request.PhotoUrl.Trim(); user.Department = request.Department.Trim(); user.Address = request.Address.Trim();
    await db.SaveChangesAsync(ct);
    return Results.Ok(ToReaderAdminDto(user, user.Cards.Where(card => card.Status != "Replaced").OrderByDescending(card => card.CreatedAt).FirstOrDefault()));
}).RequireAuthorization(policy => policy.RequireRole(RoleNames.Admin));
app.MapPost("/admin/readers/{id:guid}/card", async (Guid id, ReaderCardRequest request, IDbContextFactory<LibraryDbContext> factory, CancellationToken ct) =>
{
    await using var db = await factory.CreateDbContextAsync(ct);
    var reader = await db.Users.Include(u => u.Cards).Include(u => u.Reservations).FirstOrDefaultAsync(u => u.Id == id && u.Role == RoleNames.Reader, ct); if (reader is null) return Results.NotFound();
    var now = DateTimeOffset.UtcNow;
    var activeCard = reader.Cards.Where(card => card.Status == "Active").OrderByDescending(card => card.CreatedAt).FirstOrDefault();
    if (request.Action is "lost" or "lock" && string.IsNullOrWhiteSpace(request.Reason)) return Results.BadRequest(new { error = "Cần nhập lý do khóa hoặc báo mất thẻ." });
    if (request.Action == "renew")
    {
        if (activeCard is null) return Results.Conflict(new { error = "Không có thẻ đang hoạt động để gia hạn. Hãy cấp lại thẻ." });
        activeCard.ExpiresAt = (activeCard.ExpiresAt > now ? activeCard.ExpiresAt : now).AddYears(1);
        reader.LibraryCardExpiresAt = activeCard.ExpiresAt;
    }
    else if (request.Action is "issue" or "reissue")
    {
        if (activeCard is { Status: "Active" } && activeCard.ExpiresAt > now && request.Action == "issue") return Results.Conflict(new { error = "Bạn đọc đã có thẻ còn hiệu lực." });
        if (activeCard is not null) { activeCard.Status = request.Action == "reissue" ? "Replaced" : activeCard.Status; activeCard.StatusReason = request.Action == "reissue" ? "Thay thẻ mới" : activeCard.StatusReason; activeCard.ClosedAt = now; }
        var cardNumber = $"MOC-{Guid.NewGuid():N}"[..16].ToUpperInvariant();
        var newCard = new LibraryCard { Id = Guid.NewGuid(), ReaderId = reader.Id, CardNumber = cardNumber, Status = "Active", IssuedAt = now, ExpiresAt = now.AddYears(1), CreatedAt = now };
        reader.Cards.Add(newCard); reader.LibraryCardNumber = cardNumber; reader.LibraryCardExpiresAt = newCard.ExpiresAt;
    }
    else if (request.Action is "lost" or "lock")
    {
        if (activeCard is null) return Results.NotFound(new { error = "Không có thẻ đang hoạt động." });
        activeCard.Status = request.Action == "lost" ? "Lost" : "Locked"; activeCard.StatusReason = request.Reason.Trim(); activeCard.ClosedAt = now;
    }
    else if (request.Action == "unlock")
    {
        var lockedCard = reader.Cards.Where(card => card.Status == "Locked").OrderByDescending(card => card.CreatedAt).FirstOrDefault();
        if (lockedCard is null) return Results.NotFound(new { error = "Không có thẻ đang khóa." });
        if (lockedCard.ExpiresAt <= now) return Results.Conflict(new { error = "Thẻ đã hết hạn; hãy cấp lại thay vì mở khóa." });
        lockedCard.Status = "Active"; lockedCard.StatusReason = ""; lockedCard.ClosedAt = null;
    }
    else return Results.BadRequest(new { error = "Thao tác thẻ không hợp lệ." });
    await db.SaveChangesAsync(ct);
    return Results.Ok(ToReaderAdminDto(reader, reader.Cards.Where(card => card.Status != "Replaced").OrderByDescending(card => card.CreatedAt).FirstOrDefault()));
}).RequireAuthorization(policy => policy.RequireRole(RoleNames.Admin));
app.MapGet("/admin/readers/{id:guid}/cards", async (Guid id, IDbContextFactory<LibraryDbContext> factory, CancellationToken ct) =>
{
    await using var db = await factory.CreateDbContextAsync(ct);
    if (!await db.Users.AnyAsync(user => user.Id == id && user.Role == RoleNames.Reader, ct)) return Results.NotFound();
    var cards = await db.LibraryCards.AsNoTracking().Where(card => card.ReaderId == id).OrderByDescending(card => card.CreatedAt).ToListAsync(ct);
    return Results.Ok(cards.Select(ToLibraryCardDto));
}).RequireAuthorization(policy => policy.RequireRole(RoleNames.Admin));
app.MapGet("/admin/readers/{id:guid}/reservations", async (Guid id, IDbContextFactory<LibraryDbContext> factory, CancellationToken ct) =>
{
    await using var db = await factory.CreateDbContextAsync(ct);
    var rows = await db.Reservations.AsNoTracking().Where(r => r.UserId == id).Include(r => r.Book).Include(r => r.User).OrderByDescending(r => r.CreatedAt).Take(250).ToListAsync(ct);
    return Results.Ok(rows.Select(ToReservationDto));
}).RequireAuthorization(policy => policy.RequireRole(RoleNames.Admin));
app.MapPatch("/admin/readers/{id:guid}/status", async (Guid id, ReaderStatusRequest request, IDbContextFactory<LibraryDbContext> factory, CancellationToken ct) =>
{
    await using var db = await factory.CreateDbContextAsync(ct);
    var reader = await db.Users.Include(u => u.Cards).Include(u => u.Reservations).FirstOrDefaultAsync(u => u.Id == id && u.Role == RoleNames.Reader, ct);
    if (reader is null) return Results.NotFound();
    if (!request.IsActive && string.IsNullOrWhiteSpace(request.Reason)) return Results.BadRequest(new { error = "Cần ghi lý do khóa tài khoản." });
    var oldReason = reader.LockedReason;
    reader.IsActive = request.IsActive; reader.LockedReason = request.IsActive ? "" : request.Reason.Trim();
    foreach (var card in reader.Cards.Where(card => card.Status == (request.IsActive ? "Locked" : "Active") && (request.IsActive ? card.StatusReason == oldReason : true)))
    {
        card.Status = request.IsActive ? "Active" : "Locked"; card.StatusReason = request.IsActive ? "" : request.Reason.Trim(); card.ClosedAt = request.IsActive ? null : DateTimeOffset.UtcNow;
    }
    await db.SaveChangesAsync(ct);
    return Results.Ok(ToReaderAdminDto(reader, reader.Cards.Where(card => card.Status != "Replaced").OrderByDescending(card => card.CreatedAt).FirstOrDefault()));
}).RequireAuthorization(policy => policy.RequireRole(RoleNames.Admin));
app.MapPatch("/admin/books/{id:guid}/visibility", async (Guid id, BookVisibilityRequest request, IDbContextFactory<LibraryDbContext> factory, CancellationToken ct) =>
{
    await using var db = await factory.CreateDbContextAsync(ct);
    var book = await db.Books.FirstOrDefaultAsync(b => b.Id == id, ct); if (book is null) return Results.NotFound();
    book.IsHidden = request.IsHidden; await db.SaveChangesAsync(ct); return Results.Ok(ToBookDto(book));
}).RequireAuthorization(policy => policy.RequireRole(RoleNames.Admin, RoleNames.Librarian));
app.MapPost("/admin/readers/{id:guid}/reset-password", async (Guid id, IDbContextFactory<LibraryDbContext> factory, IConfiguration config, HttpContext http, CancellationToken ct) =>
{
    await using var db = await factory.CreateDbContextAsync(ct);
    var reader = await db.Users.FirstOrDefaultAsync(u => u.Id == id && u.Role == RoleNames.Reader, ct); if (reader is null) return Results.NotFound();
    var token = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
    reader.PasswordResetTokenHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    reader.PasswordResetExpiresAt = DateTimeOffset.UtcNow.AddMinutes(30); await db.SaveChangesAsync(ct);
    var baseUrl = string.IsNullOrWhiteSpace(config["App:PublicBaseUrl"]) ? $"{http.Request.Scheme}://{http.Request.Host}" : config["App:PublicBaseUrl"]!.TrimEnd('/');
    var resetUrl = $"{baseUrl}/login.html?resetToken={Uri.EscapeDataString(token)}&email={Uri.EscapeDataString(reader.Email)}";
    var host = config["Smtp:Host"];
    if (string.IsNullOrWhiteSpace(host)) return app.Environment.IsDevelopment() ? Results.Ok(new { message = "Liên kết chỉ hiển thị trong môi trường phát triển.", developmentResetUrl = resetUrl }) : Results.Problem("SMTP chưa được cấu hình để gửi thư đặt lại mật khẩu.", statusCode: StatusCodes.Status503ServiceUnavailable);
    using var mail = new MailMessage(config["Smtp:From"] ?? config["Smtp:UserName"] ?? "noreply@localhost", reader.Email) { Subject = "Đặt lại mật khẩu thư viện", Body = $"Dùng liên kết sau trong 30 phút để đặt mật khẩu mới: {resetUrl}" };
    using var smtp = new SmtpClient(host, int.TryParse(config["Smtp:Port"], out var port) ? port : 587) { EnableSsl = !bool.TryParse(config["Smtp:EnableSsl"], out var ssl) || ssl, Credentials = string.IsNullOrWhiteSpace(config["Smtp:UserName"]) ? CredentialCache.DefaultNetworkCredentials : new NetworkCredential(config["Smtp:UserName"], config["Smtp:Password"]) };
    await smtp.SendMailAsync(mail, ct);
    return Results.Ok(new { message = "Đã gửi hướng dẫn đặt lại mật khẩu đến email bạn đọc." });
}).RequireAuthorization(policy => policy.RequireRole(RoleNames.Admin));
app.MapGet("/admin/statistics", async (IDbContextFactory<LibraryDbContext> factory, CancellationToken ct) =>
{
    await using var db = await factory.CreateDbContextAsync(ct);
    var now = DateTimeOffset.UtcNow;
    var loanRows = await db.Reservations.AsNoTracking().Where(r => r.Status == ReservationStatus.Borrowed || r.Status == ReservationStatus.Returned)
        .Select(r => new { r.BookId, r.Book.Title }).ToListAsync(ct);
    var popular = loanRows.GroupBy(r => new { r.BookId, r.Title }).Select(group => new PopularBookDto(group.Key.BookId, group.Key.Title, group.Count()))
        .OrderByDescending(row => row.LoanCount).Take(5).ToList();
    var result = new LibraryStatisticsDto(
        await db.Books.CountAsync(ct), await db.Books.SumAsync(b => (int?)b.TotalCopies, ct) ?? 0,
        await db.Books.SumAsync(b => (int?)b.AvailableCopies, ct) ?? 0,
        await db.Users.CountAsync(u => u.Role == RoleNames.Reader, ct),
        await db.Reservations.CountAsync(r => r.Status == ReservationStatus.Pending, ct),
        await db.Reservations.CountAsync(r => r.Status == ReservationStatus.Reserved || r.Status == ReservationStatus.Borrowed, ct),
        await db.Reservations.CountAsync(r => r.Status == ReservationStatus.Borrowed && r.DueAt < now, ct), popular);
    return Results.Ok(result);
}).RequireAuthorization(policy => policy.RequireRole(RoleNames.Admin));
app.MapGet("/staff/reservations", async (string? status, IDbContextFactory<LibraryDbContext> factory, CancellationToken ct) =>
{
    await using var db = await factory.CreateDbContextAsync(ct);
    var query = db.Reservations.AsNoTracking().Include(r => r.Book).Include(r => r.User).AsQueryable();
    if (!string.IsNullOrWhiteSpace(status))
    {
        if (!Enum.TryParse<ReservationStatus>(status, true, out var parsed)) return Results.BadRequest(new { error = "Trạng thái phiếu không hợp lệ." });
        query = query.Where(r => r.Status == parsed);
    }
    var items = await query.OrderByDescending(r => r.CreatedAt).Take(250).ToListAsync(ct);
    return Results.Ok(items.Select(ToReservationDto));
}).RequireAuthorization(policy => policy.RequireRole(RoleNames.Librarian, RoleNames.Admin));
app.MapPost("/admin/reservations/{id:guid}/action", async (Guid id, ReservationAdminActionRequest request, IDbContextFactory<LibraryDbContext> factory, CancellationToken ct) =>
{
    var action = request.Action?.Trim().ToLowerInvariant();
    if (action is not ("approve" or "reject" or "cancel")) return Results.BadRequest(new { error = "Thao tác phiếu không hợp lệ." });
    await using var db = await factory.CreateDbContextAsync(ct);
    await using var tx = await db.Database.BeginTransactionAsync(ct);
    var item = await db.Reservations.FromSqlInterpolated($"SELECT * FROM \"Reservations\" WHERE \"Id\" = {id} FOR UPDATE").Include(r => r.Book).Include(r => r.User).ThenInclude(user => user.Cards).FirstOrDefaultAsync(ct);
    if (item is null) return Results.NotFound();
    if (action == "approve")
    {
        if (item.Status != ReservationStatus.Pending) return Results.Conflict(new { error = "Chỉ duyệt được phiếu đang chờ." });
        var book = await db.Books.FromSqlInterpolated($"SELECT * FROM \"Books\" WHERE \"Id\" = {item.BookId} FOR UPDATE").FirstAsync(ct);
        if (!item.User.IsActive || !item.User.Cards.Any(card => card.Status == "Active" && card.ExpiresAt > DateTimeOffset.UtcNow)) return Results.Conflict(new { error = "Tài khoản hoặc thẻ bạn đọc chưa đủ điều kiện." });
        if (book.AvailableCopies <= 0) return Results.Conflict(new { error = "Sách hiện không còn bản để giữ." });
        book.AvailableCopies--;
        item.Status = ReservationStatus.Reserved;
    }
    else if (action == "reject")
    {
        if (item.Status != ReservationStatus.Pending) return Results.Conflict(new { error = "Chỉ từ chối được phiếu đang chờ." });
        item.Status = ReservationStatus.Rejected;
    }
    else
    {
        if (item.Status is not (ReservationStatus.Pending or ReservationStatus.Reserved)) return Results.Conflict(new { error = "Chỉ hủy được phiếu đang chờ hoặc đã giữ sách." });
        if (item.Status == ReservationStatus.Reserved)
        {
            var book = await db.Books.FromSqlInterpolated($"SELECT * FROM \"Books\" WHERE \"Id\" = {item.BookId} FOR UPDATE").FirstAsync(ct);
            book.AvailableCopies = Math.Min(book.TotalCopies, book.AvailableCopies + 1);
        }
        item.Status = ReservationStatus.Cancelled;
    }
    item.UpdatedAt = DateTimeOffset.UtcNow;
    await db.SaveChangesAsync(ct);
    await tx.CommitAsync(ct);
    return Results.Ok(ToReservationDto(item));
}).RequireAuthorization(policy => policy.RequireRole(RoleNames.Admin));
app.MapPost("/admin/reservations/direct", async (DirectLoanRequest request, IDbContextFactory<LibraryDbContext> factory, CancellationToken ct) =>
{
    if (request.UserId == Guid.Empty || request.BookId == Guid.Empty) return Results.BadRequest(new { error = "Chọn bạn đọc và đầu sách." });
    await using var db = await factory.CreateDbContextAsync(ct);
    await using var tx = await db.Database.BeginTransactionAsync(ct);
    var reader = await db.Users.Include(user => user.Cards).FirstOrDefaultAsync(user => user.Id == request.UserId && user.Role == RoleNames.Reader, ct);
    if (reader is null) return Results.NotFound(new { error = "Không tìm thấy bạn đọc." });
    if (!reader.IsActive || !reader.Cards.Any(card => card.Status == "Active" && card.ExpiresAt > DateTimeOffset.UtcNow)) return Results.Conflict(new { error = "Tài khoản hoặc thẻ bạn đọc chưa đủ điều kiện." });
    var unpaidFine = await db.Reservations.Where(row => row.UserId == reader.Id).SumAsync(row => (decimal?)(row.FineAmount - row.FinePaidAmount - row.FineWaivedAmount), ct) ?? 0m;
    if (unpaidFine > 0) return Results.Conflict(new { error = $"Bạn đọc còn nợ phạt {unpaidFine:N0} đồng." });
    var maximumLoans = reader.ReaderType == "Faculty" ? 10 : reader.ReaderType == "Guest" ? 3 : 5;
    var activeLoans = await db.Reservations.CountAsync(row => row.UserId == reader.Id && (row.Status == ReservationStatus.Pending || row.Status == ReservationStatus.Reserved || row.Status == ReservationStatus.Borrowed), ct);
    if (activeLoans >= maximumLoans) return Results.Conflict(new { error = "Bạn đọc đã đạt giới hạn mượn." });
    var book = await db.Books.FromSqlInterpolated($"SELECT * FROM \"Books\" WHERE \"Id\" = {request.BookId} FOR UPDATE").FirstOrDefaultAsync(ct);
    if (book is null || book.IsHidden) return Results.NotFound(new { error = "Không tìm thấy đầu sách." });
    if (book.AvailableCopies <= 0) return Results.Conflict(new { error = "Sách hiện không còn bản sẵn có." });
    var now = DateTimeOffset.UtcNow;
    var loanDays = reader.ReaderType == "Faculty" ? 30 : reader.ReaderType == "Guest" ? 7 : 14;
    var dueAt = request.DueDate is { } dueDate
        ? new DateTimeOffset(DateTime.SpecifyKind(dueDate.ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc))
        : now.AddDays(loanDays);
    if (dueAt <= now) return Results.BadRequest(new { error = "Hạn trả phải là ngày trong tương lai." });
    book.AvailableCopies--;
    var reservation = new Reservation { Id = Guid.NewGuid(), BookId = book.Id, Book = book, UserId = reader.Id, User = reader, Status = ReservationStatus.Borrowed, CreatedAt = now, UpdatedAt = now, DueAt = dueAt };
    db.Reservations.Add(reservation);
    await db.SaveChangesAsync(ct);
    await tx.CommitAsync(ct);
    return Results.Created($"/reservations/{reservation.Id}", ToReservationDto(reservation));
}).RequireAuthorization(policy => policy.RequireRole(RoleNames.Admin));
app.MapGet("/users", async (IDbContextFactory<LibraryDbContext> factory, CancellationToken ct) =>
{
    await using var db = await factory.CreateDbContextAsync(ct);
    return Results.Ok(await db.Users.AsNoTracking().OrderBy(u => u.Name).Select(u => new UserDto(u.Id, u.Name, u.Email, u.Phone)).ToListAsync(ct));
}).RequireAuthorization(policy => policy.RequireRole(RoleNames.Admin));
app.MapPost("/reservations", async (CreateReservationRequest request, ClaimsPrincipal principal, IDbContextFactory<LibraryDbContext> factory, CancellationToken ct) =>
{
    if (request.UserId == Guid.Empty || request.BookId == Guid.Empty) return Results.BadRequest(new { error = "UserId và BookId là bắt buộc." });
    if (!Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var signedInUserId) || signedInUserId != request.UserId) return Results.Forbid();
    await using var db = await factory.CreateDbContextAsync(ct);
    var user = await db.Users.AsNoTracking().Include(u => u.Cards).FirstOrDefaultAsync(u => u.Id == request.UserId, ct);
    if (user is null) return Results.BadRequest(new { error = "Không tìm thấy người dùng." });
    if (!user.IsActive) return Results.Conflict(new { error = "Tài khoản bạn đọc đang bị khóa." });
    var activeCard = user.Cards.Where(card => card.Status == "Active").OrderByDescending(card => card.CreatedAt).FirstOrDefault();
    if (activeCard is null || activeCard.ExpiresAt <= DateTimeOffset.UtcNow) return Results.Conflict(new { error = "Không có thẻ thư viện đang hiệu lực. Hãy liên hệ thủ thư để cấp hoặc gia hạn thẻ." });
    var unpaidFine = await db.Reservations.Where(r => r.UserId == request.UserId).SumAsync(r => (decimal?)(r.FineAmount - r.FinePaidAmount - r.FineWaivedAmount), ct) ?? 0m;
    if (unpaidFine > 0) return Results.Conflict(new { error = $"Bạn còn nợ phạt {unpaidFine:N0} đồng. Hãy thanh toán trước khi đặt mượn thêm." });
    var book = await db.Books.AsNoTracking().FirstOrDefaultAsync(b => b.Id == request.BookId && !b.IsHidden, ct);
    if (book is null) return Results.NotFound(new { error = "Không tìm thấy sách." });
    var now = DateTimeOffset.UtcNow;
    if (await db.Reservations.AnyAsync(r => r.UserId == request.UserId && r.Status == ReservationStatus.Borrowed && r.DueAt < now, ct)) return Results.Conflict(new { error = "Bạn đang có sách quá hạn nên chưa thể đặt mượn thêm." });
    var maximumLoans = user.ReaderType == "Faculty" ? 10 : user.ReaderType == "Guest" ? 3 : 5;
    var activeLoans = await db.Reservations.CountAsync(r => r.UserId == request.UserId && (r.Status == ReservationStatus.Pending || r.Status == ReservationStatus.Reserved || r.Status == ReservationStatus.Borrowed), ct);
    if (activeLoans >= maximumLoans) return Results.Conflict(new { error = $"Bạn đã đạt giới hạn {maximumLoans} sách đang đặt hoặc mượn." });
    var active = await db.Reservations.AnyAsync(r => r.UserId == request.UserId && r.BookId == request.BookId &&
        (r.Status == ReservationStatus.Pending || r.Status == ReservationStatus.Reserved || r.Status == ReservationStatus.Borrowed), ct);
    if (active) return Results.Conflict(new { error = "Bạn đã có yêu cầu đang xử lý cho cuốn sách này." });
    var reservation = new Reservation { Id = Guid.NewGuid(), BookId = request.BookId, UserId = request.UserId, Status = ReservationStatus.Pending, CreatedAt = now, UpdatedAt = now };
    var message = new ReservationRequestedMessage(reservation.Id, reservation.BookId);
    db.Reservations.Add(reservation);
    db.OutboxMessages.Add(new OutboxMessage { Id = Guid.NewGuid(), Type = nameof(ReservationRequestedMessage), Payload = System.Text.Json.JsonSerializer.Serialize(message), CreatedAt = now });
    await db.SaveChangesAsync(ct);
    return Results.Accepted($"/reservations/{reservation.Id}", new { reservation.Id, status = reservation.Status.ToString(), reservation.CreatedAt });
}).RequireAuthorization(policy => policy.RequireRole(RoleNames.Reader));
app.MapPost("/reservations/{id:guid}/cancel", async (Guid id, ClaimsPrincipal principal, IDbContextFactory<LibraryDbContext> factory, CancellationToken ct) =>
{
    await using var db = await factory.CreateDbContextAsync(ct);
    await using var tx = await db.Database.BeginTransactionAsync(ct);
    var item = await db.Reservations.FromSqlInterpolated($"SELECT * FROM \"Reservations\" WHERE \"Id\" = {id} FOR UPDATE").Include(r => r.Book).FirstOrDefaultAsync(ct);
    if (item is null) return Results.NotFound();
    if (principal.FindFirstValue(ClaimTypes.NameIdentifier) != item.UserId.ToString()) return Results.Forbid();
    if (item.Status is not (ReservationStatus.Pending or ReservationStatus.Reserved)) return Results.Conflict(new { error = "Chỉ có thể hủy yêu cầu đang chờ hoặc đã giữ sách." });
    if (item.Status == ReservationStatus.Reserved) item.Book.AvailableCopies++;
    item.Status = ReservationStatus.Cancelled; item.UpdatedAt = DateTimeOffset.UtcNow;
    await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
    return Results.Ok(new { item.Id, status = item.Status.ToString() });
}).RequireAuthorization(policy => policy.RequireRole(RoleNames.Reader));
app.MapGet("/reservations/{id:guid}", async (Guid id, ClaimsPrincipal principal, IDbContextFactory<LibraryDbContext> factory, CancellationToken ct) =>
{
    await using var db = await factory.CreateDbContextAsync(ct);
    var item = await db.Reservations.AsNoTracking().Include(r => r.Book).Include(r => r.User).FirstOrDefaultAsync(r => r.Id == id, ct);
    if (item is null) return Results.NotFound();
    if (principal.FindFirstValue(ClaimTypes.NameIdentifier) != item.UserId.ToString()) return Results.Forbid();
    return Results.Ok(ToReservationDto(item));
}).RequireAuthorization();
app.MapGet("/users/{userId:guid}/reservations", async (Guid userId, ClaimsPrincipal principal, IDbContextFactory<LibraryDbContext> factory, CancellationToken ct) =>
{
    if (principal.FindFirstValue(ClaimTypes.NameIdentifier) != userId.ToString()) return Results.Forbid();
    await using var db = await factory.CreateDbContextAsync(ct);
    if (!await db.Users.AnyAsync(u => u.Id == userId, ct)) return Results.NotFound();
    var items = await db.Reservations.AsNoTracking().Where(r => r.UserId == userId).Include(r => r.Book).Include(r => r.User).OrderByDescending(r => r.CreatedAt).ToListAsync(ct);
    return Results.Ok(items.Select(ToReservationDto));
}).RequireAuthorization();
app.MapPost("/reservations/{id:guid}/borrow", async (Guid id, IDbContextFactory<LibraryDbContext> factory, CancellationToken ct) =>
{
    await using var db = await factory.CreateDbContextAsync(ct);
    var item = await db.Reservations.Include(r => r.User).ThenInclude(user => user.Cards).FirstOrDefaultAsync(r => r.Id == id, ct);
    if (item is null) return Results.NotFound();
    if (item.Status != ReservationStatus.Reserved) return Results.Conflict(new { error = "Chỉ yêu cầu đã giữ sách mới được chuyển sang đang mượn." });
    if (!item.User.IsActive) return Results.Conflict(new { error = "Tài khoản bạn đọc đang bị khóa." });
    if (!item.User.Cards.Any(card => card.Status == "Active" && card.ExpiresAt > DateTimeOffset.UtcNow)) return Results.Conflict(new { error = "Thẻ thư viện không còn hiệu lực." });
    var loanDays = item.User.ReaderType == "Faculty" ? 30 : item.User.ReaderType == "Guest" ? 7 : 14;
    item.Status = ReservationStatus.Borrowed; item.DueAt = DateTimeOffset.UtcNow.AddDays(loanDays); item.UpdatedAt = DateTimeOffset.UtcNow; await db.SaveChangesAsync(ct);
    return Results.Ok(new { item.Id, status = item.Status.ToString() });
}).RequireAuthorization(policy => policy.RequireRole(RoleNames.Librarian, RoleNames.Admin));
app.MapPost("/reservations/{id:guid}/return", async (Guid id, IDbContextFactory<LibraryDbContext> factory, CancellationToken ct) =>
{
    await using var db = await factory.CreateDbContextAsync(ct);
    await using var tx = await db.Database.BeginTransactionAsync(ct);
    var item = await db.Reservations.FromSqlInterpolated($"SELECT * FROM \"Reservations\" WHERE \"Id\" = {id} FOR UPDATE").Include(r => r.Book).FirstOrDefaultAsync(ct);
    if (item is null) return Results.NotFound();
    if (item.Status != ReservationStatus.Borrowed) return Results.Conflict(new { error = "Chỉ sách đang mượn mới được trả." });
    var now = DateTimeOffset.UtcNow;
    if (item.DueAt is { } due && due < now) item.FineAmount += (decimal)Math.Ceiling((now - due).TotalDays) * 1000m;
    item.Status = ReservationStatus.Returned; item.UpdatedAt = now; item.Book.AvailableCopies++;
    await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
    return Results.Ok(new { item.Id, status = item.Status.ToString() });
}).RequireAuthorization(policy => policy.RequireRole(RoleNames.Librarian, RoleNames.Admin));
app.MapPost("/staff/reservations/{id:guid}/renew", async (Guid id, IDbContextFactory<LibraryDbContext> factory, CancellationToken ct) =>
{
    await using var db = await factory.CreateDbContextAsync(ct);
    var item = await db.Reservations.Include(r => r.User).FirstOrDefaultAsync(r => r.Id == id, ct); if (item is null) return Results.NotFound();
    if (item.Status != ReservationStatus.Borrowed) return Results.Conflict(new { error = "Chỉ có thể gia hạn sách đang mượn." });
    if (item.RenewalCount >= 2) return Results.Conflict(new { error = "Phiếu này đã dùng hết hai lần gia hạn." });
    if (await db.Reservations.AnyAsync(r => r.BookId == item.BookId && r.Status == ReservationStatus.Pending, ct)) return Results.Conflict(new { error = "Có bạn đọc đang chờ sách này, không thể gia hạn." });
    var days = item.User.ReaderType == "Faculty" ? 30 : item.User.ReaderType == "Guest" ? 7 : 14;
    item.DueAt = (item.DueAt ?? DateTimeOffset.UtcNow).AddDays(days); item.RenewalCount++; item.UpdatedAt = DateTimeOffset.UtcNow;
    await db.SaveChangesAsync(ct); return Results.Ok(ToReservationDto(item));
}).RequireAuthorization(policy => policy.RequireRole(RoleNames.Librarian, RoleNames.Admin));
app.MapPost("/staff/reservations/{id:guid}/fine/payment", async (Guid id, FinePaymentRequest request, IDbContextFactory<LibraryDbContext> factory, CancellationToken ct) =>
{
    if (request.Amount <= 0) return Results.BadRequest(new { error = "Số tiền thu phải lớn hơn 0." });
    await using var db = await factory.CreateDbContextAsync(ct);
    var item = await db.Reservations.FirstOrDefaultAsync(r => r.Id == id, ct); if (item is null) return Results.NotFound();
    var balance = item.FineAmount - item.FinePaidAmount - item.FineWaivedAmount;
    if (request.Amount > balance) return Results.Conflict(new { error = $"Số tiền còn phải thu là {balance:N0} đồng." });
    item.FinePaidAmount += request.Amount; item.UpdatedAt = DateTimeOffset.UtcNow; await db.SaveChangesAsync(ct);
    return Results.Ok(ToReservationDto(await db.Reservations.Include(r => r.Book).Include(r => r.User).FirstAsync(r => r.Id == id, ct)));
}).RequireAuthorization(policy => policy.RequireRole(RoleNames.Librarian, RoleNames.Admin));
app.MapPost("/staff/reservations/{id:guid}/fine/waive", async (Guid id, FineWaiverRequest request, IDbContextFactory<LibraryDbContext> factory, CancellationToken ct) =>
{
    if (request.Amount <= 0 || string.IsNullOrWhiteSpace(request.Reason)) return Results.BadRequest(new { error = "Nhập số tiền miễn giảm và lý do." });
    await using var db = await factory.CreateDbContextAsync(ct);
    var item = await db.Reservations.FirstOrDefaultAsync(r => r.Id == id, ct); if (item is null) return Results.NotFound();
    var balance = item.FineAmount - item.FinePaidAmount - item.FineWaivedAmount;
    if (request.Amount > balance) return Results.Conflict(new { error = $"Số tiền còn phải miễn giảm là {balance:N0} đồng." });
    item.FineWaivedAmount += request.Amount; item.FineWaiverReason = request.Reason.Trim(); item.UpdatedAt = DateTimeOffset.UtcNow; await db.SaveChangesAsync(ct);
    return Results.Ok(ToReservationDto(await db.Reservations.Include(r => r.Book).Include(r => r.User).FirstAsync(r => r.Id == id, ct)));
}).RequireAuthorization(policy => policy.RequireRole(RoleNames.Librarian, RoleNames.Admin));
app.MapPost("/staff/reservations/{id:guid}/remind", async (Guid id, IDbContextFactory<LibraryDbContext> factory, IConfiguration config, CancellationToken ct) =>
{
    await using var db = await factory.CreateDbContextAsync(ct);
    var item = await db.Reservations.Include(r => r.Book).Include(r => r.User).FirstOrDefaultAsync(r => r.Id == id, ct);
    if (item is null) return Results.NotFound();
    if (item.Status != ReservationStatus.Borrowed || item.DueAt is null || item.DueAt >= DateTimeOffset.UtcNow) return Results.Conflict(new { error = "Chỉ gửi nhắc cho phiếu đang quá hạn." });
    var host = config["Smtp:Host"];
    if (string.IsNullOrWhiteSpace(host)) return Results.Problem("SMTP chưa được cấu hình để gửi thông báo.", statusCode: StatusCodes.Status503ServiceUnavailable);
    using var mail = new MailMessage(config["Smtp:From"] ?? config["Smtp:UserName"] ?? "noreply@localhost", item.User.Email) { Subject = "Nhắc trả sách thư viện", Body = $"Chào {item.User.Name}, sách '{item.Book.Title}' đã quá hạn trả. Vui lòng liên hệ thư viện để hoàn trả." };
    using var smtp = new SmtpClient(host, int.TryParse(config["Smtp:Port"], out var port) ? port : 587) { EnableSsl = !bool.TryParse(config["Smtp:EnableSsl"], out var ssl) || ssl, Credentials = string.IsNullOrWhiteSpace(config["Smtp:UserName"]) ? CredentialCache.DefaultNetworkCredentials : new NetworkCredential(config["Smtp:UserName"], config["Smtp:Password"]) };
    await smtp.SendMailAsync(mail, ct); return Results.Ok(new { message = "Đã gửi email nhắc trả sách." });
}).RequireAuthorization(policy => policy.RequireRole(RoleNames.Librarian, RoleNames.Admin));

app.Run();

static BookDto ToBookDto(Book b) => new(b.Id, b.Title, b.Author, b.Category, b.PublishedYear, b.AvailableCopies, b.TotalCopies, b.CoverKey, b.Tag, b.Description, b.Isbn, b.Publisher, b.Language, b.CoverPrice, b.IsHidden);
static ReservationDto ToReservationDto(Reservation r) => new(r.Id, r.BookId, r.Book.Title, r.UserId, r.User.Name, r.Status, r.CreatedAt, r.UpdatedAt, r.DueAt, r.RenewalCount, r.FineAmount, r.FinePaidAmount, r.FineWaivedAmount, r.FineWaiverReason);
static LibraryCardDto ToLibraryCardDto(LibraryCard card) => new(card.Id, card.ReaderId, card.CardNumber, card.Status == "Active" && card.ExpiresAt <= DateTimeOffset.UtcNow ? "Expired" : card.Status, card.IssuedAt, card.ExpiresAt, card.StatusReason, card.CreatedAt, card.ClosedAt);
static ReaderAdminDto ToReaderAdminDto(LibraryUser user, LibraryCard? card)
{
    var maximumLoans = user.ReaderType == "Faculty" ? 10 : user.ReaderType == "Guest" ? 3 : 5;
    var loanDays = user.ReaderType == "Faculty" ? 30 : user.ReaderType == "Guest" ? 7 : 14;
    var outstandingFine = user.Reservations.Sum(reservation => Math.Max(0m, reservation.FineAmount - reservation.FinePaidAmount - reservation.FineWaivedAmount));
    var cardStatus = card is null ? "NotIssued" : card.Status == "Active" && card.ExpiresAt <= DateTimeOffset.UtcNow ? "Expired" : card.Status;
    return new ReaderAdminDto(user.Id, user.Name, user.Email, user.Phone, user.Role, user.IsActive, user.StudentCode, user.ClassName, user.ReaderType,
        card?.CardNumber ?? user.LibraryCardNumber, card?.IssuedAt, card?.ExpiresAt ?? user.LibraryCardExpiresAt, cardStatus,
        card?.StatusReason is { Length: > 0 } reason ? reason : user.LockedReason, user.DateOfBirth, user.PhotoUrl, user.Department, user.Address,
        maximumLoans, loanDays, user.Reservations.Count(reservation => reservation.Status == ReservationStatus.Borrowed), outstandingFine);
}
static string? ValidateBook(BookWriteRequest r) => string.IsNullOrWhiteSpace(r.Title) || r.Title.Length > 240 ? "Tên sách là bắt buộc (tối đa 240 ký tự)."
    : string.IsNullOrWhiteSpace(r.Author) || r.Author.Length > 160 ? "Tác giả là bắt buộc (tối đa 160 ký tự)."
    : string.IsNullOrWhiteSpace(r.Category) || r.Category.Length > 100 ? "Thể loại là bắt buộc (tối đa 100 ký tự)."
    : r.PublishedYear is < 0 or > 2100 ? "Năm xuất bản không hợp lệ."
    : r.TotalCopies is < 0 or > 100000 ? "Số bản sách không hợp lệ."
    : r.CoverPrice < 0 ? "Giá bìa không thể âm."
    : (r.Isbn?.Length ?? 0) > 32 || (r.Publisher?.Length ?? 0) > 180 || (r.Language?.Length ?? 0) > 80 || (r.CoverKey?.Length ?? 0) > 40 || (r.Tag?.Length ?? 0) > 80 || (r.Description?.Length ?? 0) > 1200 ? "Thông tin ISBN, nhà xuất bản, bìa, nhãn hoặc mô tả quá dài."
    : null;

record LoginRequest(string Identifier, string Password, bool RememberMe = false);
record ForgotPasswordRequest(string Email);
record ResetPasswordRequest(string Email, string Token, string NewPassword);
