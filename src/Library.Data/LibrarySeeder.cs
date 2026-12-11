using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;

namespace Library.Data;

public static class LibrarySeeder
{
    public static readonly Guid MinhAnhId = Guid.Parse("10000000-0000-0000-0000-000000000001");

    public static async Task InitializeAsync(LibraryDbContext db, bool enableDemoAccounts = false, CancellationToken cancellationToken = default)
    {
        await db.Database.EnsureCreatedAsync(cancellationToken);
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Users\" ADD COLUMN IF NOT EXISTS \"PasswordHash\" text NULL", cancellationToken);
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Users\" ADD COLUMN IF NOT EXISTS \"PasswordResetTokenHash\" character varying(64) NULL", cancellationToken);
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Users\" ADD COLUMN IF NOT EXISTS \"PasswordResetExpiresAt\" timestamp with time zone NULL", cancellationToken);
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Users\" ADD COLUMN IF NOT EXISTS \"StudentCode\" character varying(48) NOT NULL DEFAULT ''", cancellationToken);
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Users\" ADD COLUMN IF NOT EXISTS \"ClassName\" character varying(100) NOT NULL DEFAULT ''", cancellationToken);
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Users\" ADD COLUMN IF NOT EXISTS \"ReaderType\" character varying(32) NOT NULL DEFAULT 'Student'", cancellationToken);
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Users\" ADD COLUMN IF NOT EXISTS \"LibraryCardNumber\" character varying(48) NOT NULL DEFAULT ''", cancellationToken);
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Users\" ADD COLUMN IF NOT EXISTS \"LibraryCardExpiresAt\" timestamp with time zone NULL", cancellationToken);
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Users\" ADD COLUMN IF NOT EXISTS \"LockedReason\" character varying(500) NOT NULL DEFAULT ''", cancellationToken);
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Users\" ADD COLUMN IF NOT EXISTS \"DateOfBirth\" date NULL", cancellationToken);
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Users\" ADD COLUMN IF NOT EXISTS \"PhotoUrl\" character varying(1000) NOT NULL DEFAULT ''", cancellationToken);
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Users\" ADD COLUMN IF NOT EXISTS \"Department\" character varying(160) NOT NULL DEFAULT ''", cancellationToken);
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Users\" ADD COLUMN IF NOT EXISTS \"Address\" character varying(400) NOT NULL DEFAULT ''", cancellationToken);
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Books\" ADD COLUMN IF NOT EXISTS \"Isbn\" character varying(32) NOT NULL DEFAULT ''", cancellationToken);
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Books\" ADD COLUMN IF NOT EXISTS \"Publisher\" character varying(180) NOT NULL DEFAULT ''", cancellationToken);
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Books\" ADD COLUMN IF NOT EXISTS \"Language\" character varying(80) NOT NULL DEFAULT ''", cancellationToken);
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Books\" ADD COLUMN IF NOT EXISTS \"CoverPrice\" numeric(12,2) NOT NULL DEFAULT 0", cancellationToken);
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Books\" ADD COLUMN IF NOT EXISTS \"IsHidden\" boolean NOT NULL DEFAULT false", cancellationToken);
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Users\" ADD COLUMN IF NOT EXISTS \"Role\" character varying(32) NOT NULL DEFAULT 'Reader'", cancellationToken);
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Users\" ADD COLUMN IF NOT EXISTS \"IsActive\" boolean NOT NULL DEFAULT true", cancellationToken);
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Reservations\" ADD COLUMN IF NOT EXISTS \"DueAt\" timestamp with time zone NULL", cancellationToken);
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Reservations\" ADD COLUMN IF NOT EXISTS \"RenewalCount\" integer NOT NULL DEFAULT 0", cancellationToken);
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Reservations\" ADD COLUMN IF NOT EXISTS \"FineAmount\" numeric(12,2) NOT NULL DEFAULT 0", cancellationToken);
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Reservations\" ADD COLUMN IF NOT EXISTS \"FinePaidAmount\" numeric(12,2) NOT NULL DEFAULT 0", cancellationToken);
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Reservations\" ADD COLUMN IF NOT EXISTS \"FineWaivedAmount\" numeric(12,2) NOT NULL DEFAULT 0", cancellationToken);
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Reservations\" ADD COLUMN IF NOT EXISTS \"FineWaiverReason\" character varying(500) NOT NULL DEFAULT ''", cancellationToken);
        await db.Database.ExecuteSqlRawAsync("CREATE TABLE IF NOT EXISTS \"LibraryCards\" (\"Id\" uuid NOT NULL PRIMARY KEY, \"ReaderId\" uuid NOT NULL REFERENCES \"Users\"(\"Id\") ON DELETE RESTRICT, \"CardNumber\" character varying(48) NOT NULL, \"Status\" character varying(24) NOT NULL, \"IssuedAt\" timestamp with time zone NOT NULL, \"ExpiresAt\" timestamp with time zone NOT NULL, \"StatusReason\" character varying(500) NOT NULL DEFAULT '', \"CreatedAt\" timestamp with time zone NOT NULL, \"ClosedAt\" timestamp with time zone NULL)", cancellationToken);
        await db.Database.ExecuteSqlRawAsync("CREATE UNIQUE INDEX IF NOT EXISTS \"IX_LibraryCards_CardNumber\" ON \"LibraryCards\" (\"CardNumber\")", cancellationToken);
        await db.Database.ExecuteSqlRawAsync("CREATE INDEX IF NOT EXISTS \"IX_LibraryCards_ReaderId_CreatedAt\" ON \"LibraryCards\" (\"ReaderId\", \"CreatedAt\")", cancellationToken);
        var readersWithoutCard = await db.Users.Where(user => user.Role == Library.Contracts.RoleNames.Reader && user.LibraryCardNumber == "").ToListAsync(cancellationToken);
        foreach (var reader in readersWithoutCard)
        {
            reader.LibraryCardNumber = $"MOC-{reader.Id.ToString("N")[^10..].ToUpperInvariant()}";
            reader.LibraryCardExpiresAt ??= DateTimeOffset.UtcNow.AddYears(1);
        }
        if (readersWithoutCard.Count > 0) await db.SaveChangesAsync(cancellationToken);
        var usedCardNumbers = await db.LibraryCards.Select(card => card.CardNumber).ToListAsync(cancellationToken);
        var usedCardSet = new HashSet<string>(usedCardNumbers, StringComparer.OrdinalIgnoreCase);
        var readersToMigrate = await db.Users.Where(user => user.Role == Library.Contracts.RoleNames.Reader && !db.LibraryCards.Any(card => card.ReaderId == user.Id)).ToListAsync(cancellationToken);
        foreach (var reader in readersToMigrate)
        {
            var cardNumber = reader.LibraryCardNumber;
            if (string.IsNullOrWhiteSpace(cardNumber) || !usedCardSet.Add(cardNumber))
            {
                do { cardNumber = $"MOC-{Guid.NewGuid():N}"[..16].ToUpperInvariant(); } while (!usedCardSet.Add(cardNumber));
            }
            var expires = reader.LibraryCardExpiresAt ?? DateTimeOffset.UtcNow.AddYears(1);
            db.LibraryCards.Add(new LibraryCard
            {
                Id = Guid.NewGuid(), ReaderId = reader.Id, CardNumber = cardNumber,
                Status = reader.IsActive ? "Active" : "Locked", StatusReason = reader.LockedReason,
                IssuedAt = expires.AddYears(-1), ExpiresAt = expires, CreatedAt = expires.AddYears(-1)
            });
            reader.LibraryCardNumber = cardNumber; reader.LibraryCardExpiresAt = expires;
        }
        if (readersToMigrate.Count > 0) await db.SaveChangesAsync(cancellationToken);
        if (await db.Books.AnyAsync(cancellationToken))
        {
            var seededIds = await db.Books.Select(b => b.Id).ToHashSetAsync(cancellationToken);
            foreach (var book in AdditionalBooks())
                if (!seededIds.Contains(book.Id)) db.Books.Add(book);
            await db.SaveChangesAsync(cancellationToken);
            if (enableDemoAccounts)
            {
                var existingUsers = await db.Users.Where(u => u.PasswordHash == null).ToListAsync(cancellationToken);
                var passwordHasher = new PasswordHasher<LibraryUser>();
                foreach (var user in existingUsers) user.PasswordHash = passwordHasher.HashPassword(user, "MocLibrary@2026");
                await EnsureStaffAsync(db, passwordHasher, cancellationToken);
                if (existingUsers.Count > 0) await db.SaveChangesAsync(cancellationToken);
            }
            return;
        }

        db.Users.AddRange(
            new LibraryUser { Id = MinhAnhId, Name = "Minh Anh", Email = "minhanh@example.com", Phone = "0901234567" },
            new LibraryUser { Id = Guid.Parse("10000000-0000-0000-0000-000000000002"), Name = "Bảo Ngọc", Email = "baongoc@example.com", Phone = "0912345678" },
            new LibraryUser { Id = Guid.Parse("10000000-0000-0000-0000-000000000003"), Name = "Quốc Huy", Email = "quochuy@example.com", Phone = "0987654321" });
        if (enableDemoAccounts)
        {
            var hasher = new PasswordHasher<LibraryUser>();
            foreach (var user in db.Users.Local) user.PasswordHash = hasher.HashPassword(user, "MocLibrary@2026");
            var librarian = new LibraryUser { Id = Guid.Parse("10000000-0000-0000-0000-000000000004"), Name = "Thủ thư Mộc", Email = "thuthu@library.local", Phone = "0900000001", Role = Library.Contracts.RoleNames.Librarian };
            var admin = new LibraryUser { Id = Guid.Parse("10000000-0000-0000-0000-000000000005"), Name = "Quản trị viên", Email = "admin@library.local", Phone = "0900000002", Role = Library.Contracts.RoleNames.Admin };
            librarian.PasswordHash = hasher.HashPassword(librarian, "MocLibrary@2026");
            admin.PasswordHash = hasher.HashPassword(admin, "MocLibrary@2026");
            db.Users.AddRange(librarian, admin);
        }

        db.Books.AddRange(
            Book(1, "Nhà giả kim", "Paulo Coelho", "Văn học", 2022, 6, 4, "Được yêu thích", "Một câu chuyện giàu chất thơ về hành trình theo đuổi ước mơ và lắng nghe tiếng gọi từ trái tim."),
            Book(2, "Cây cam ngọt của tôi", "José Mauro de Vasconcelos", "Văn học", 2021, 5, 2, "Bạn đọc chọn", "Qua đôi mắt trong veo của cậu bé Zezé, những vui buồn tuổi thơ hiện lên hồn nhiên và lay động."),
            Book(3, "Đi tìm lẽ sống", "Viktor E. Frankl", "Kỹ năng", 2023, 4, 0, "Đang được mượn", "Từ trải nghiệm sinh tồn, Viktor Frankl suy ngẫm về khả năng tìm thấy ý nghĩa trong hoàn cảnh khắc nghiệt."),
            Book(4, "Tuổi trẻ đáng giá bao nhiêu", "Rosie Nguyễn", "Kỹ năng", 2020, 5, 3, "Gợi ý tuần này", "Một lời nhắn chân thành: hãy học, trải nghiệm và dấn thân để sống có chủ đích."),
            Book(5, "Bước chậm lại giữa thế gian vội vã", "Hae Min", "Văn học", 2022, 7, 5, "Nhẹ nhàng", "Những trang viết ngắn giúp ta nhìn lại nhịp sống, các mối quan hệ và cách đối xử tử tế với chính mình."),
            Book(6, "Không gia đình", "Hector Malot", "Văn học", 2019, 3, 1, "Kinh điển", "Cuộc phiêu lưu của cậu bé Rémi là câu chuyện cảm động về tình người, nghị lực và mái ấm."),
            Book(7, "Đắc nhân tâm", "Dale Carnegie", "Kỹ năng", 2023, 8, 6, "Kinh điển", "Những nguyên tắc thực tế về giao tiếp và xây dựng mối quan hệ, qua các câu chuyện đời thường."),
            Book(8, "Cho tôi xin một vé đi tuổi thơ", "Nguyễn Nhật Ánh", "Văn học", 2021, 4, 2, "Bạn đọc chọn", "Một chuyến tàu trở về tuổi thơ với những trò nghịch ngợm và cách nghĩ ngộ nghĩnh."),
            Book(9, "Dế Mèn phiêu lưu ký", "Tô Hoài", "Thiếu nhi", 2020, 4, 3, "Thiếu nhi", "Hành trình trưởng thành của chú Dế Mèn qua những miền đất mới và những bài học về trách nhiệm."),
            Book(10, "Tuần làm việc 4 giờ", "Timothy Ferriss", "Kinh doanh", 2022, 3, 1, "Kinh doanh", "Một góc nhìn về thiết kế công việc và cuộc sống linh hoạt, sử dụng thời gian có chủ đích."),
            Book(11, "Mắt biếc", "Nguyễn Nhật Ánh", "Văn học", 2018, 2, 0, "Đang được mượn", "Câu chuyện tình đơn phương nhiều day dứt ở làng Đo Đo, với giọng văn trong trẻo và hoài niệm."),
            Book(12, "Totto-chan bên cửa sổ", "Tetsuko Kuroyanagi", "Thiếu nhi", 2021, 3, 2, "Thiếu nhi", "Những kỷ niệm của Totto-chan tại ngôi trường Tomoe, nơi mỗi đứa trẻ được tôn trọng."));
        db.Books.AddRange(AdditionalBooks());

        await db.SaveChangesAsync(cancellationToken);
        var newReadersWithoutCard = await db.Users.Where(user => user.Role == Library.Contracts.RoleNames.Reader && user.LibraryCardNumber == "").ToListAsync(cancellationToken);
        foreach (var reader in newReadersWithoutCard)
        {
            reader.LibraryCardNumber = $"MOC-{reader.Id.ToString("N")[^10..].ToUpperInvariant()}";
            reader.LibraryCardExpiresAt = DateTimeOffset.UtcNow.AddYears(1);
            var issuedAt = DateTimeOffset.UtcNow;
            db.LibraryCards.Add(new LibraryCard { Id = Guid.NewGuid(), ReaderId = reader.Id, CardNumber = reader.LibraryCardNumber, Status = "Active", IssuedAt = issuedAt, ExpiresAt = reader.LibraryCardExpiresAt.Value, CreatedAt = issuedAt });
        }
        if (newReadersWithoutCard.Count > 0) await db.SaveChangesAsync(cancellationToken);
    }

    private static async Task EnsureStaffAsync(LibraryDbContext db, PasswordHasher<LibraryUser> hasher, CancellationToken cancellationToken)
    {
        var staff = new[]
        {
            new LibraryUser { Id = Guid.Parse("10000000-0000-0000-0000-000000000004"), Name = "Thủ thư Mộc", Email = "thuthu@library.local", Phone = "0900000001", Role = Library.Contracts.RoleNames.Librarian },
            new LibraryUser { Id = Guid.Parse("10000000-0000-0000-0000-000000000005"), Name = "Quản trị viên", Email = "admin@library.local", Phone = "0900000002", Role = Library.Contracts.RoleNames.Admin }
        };
        foreach (var item in staff)
        {
            var existing = await db.Users.FirstOrDefaultAsync(u => u.Email == item.Email, cancellationToken);
            if (existing is null)
            {
                item.PasswordHash = hasher.HashPassword(item, "MocLibrary@2026");
                db.Users.Add(item);
            }
            else
            {
                existing.Role = item.Role;
                if (existing.PasswordHash is null) existing.PasswordHash = hasher.HashPassword(existing, "MocLibrary@2026");
            }
        }
        await db.SaveChangesAsync(cancellationToken);
    }

    private static Book Book(int number, string title, string author, string category, int year, int total, int available, string tag, string description, string? coverKey = null) => new()
    {
        Id = Guid.Parse($"20000000-0000-0000-0000-{number:000000000000}"),
        Title = title, Author = author, Category = category, PublishedYear = year,
        TotalCopies = total, AvailableCopies = available, CoverKey = coverKey ?? number.ToString(), Tag = tag, Description = description
    };

    private static Book[] AdditionalBooks() =>
    [
        Book(13, "Sapiens: Lược sử loài người", "Yuval Noah Harari", "Lịch sử", 2022, 5, 5, "Lịch sử", "Khảo cứu hành trình tiến hóa của loài người và những bước ngoặt đã định hình xã hội hiện đại."),
        Book(14, "Homo Deus: Lược sử tương lai", "Yuval Noah Harari", "Lịch sử", 2021, 4, 4, "Tương lai", "Những suy ngẫm về hướng đi của nhân loại khi công nghệ và dữ liệu ngày càng phát triển."),
        Book(15, "Đại Việt sử ký toàn thư", "Ngô Sĩ Liên", "Lịch sử", 2019, 3, 3, "Sử Việt", "Bộ chính sử ghi chép các triều đại và sự kiện quan trọng trong lịch sử Việt Nam."),
        Book(16, "Lịch sử Việt Nam bằng tranh", "Nhiều tác giả", "Lịch sử", 2023, 6, 6, "Dễ đọc", "Những dấu mốc lịch sử Việt Nam được giới thiệu bằng hình ảnh và lời kể cô đọng."),
        Book(17, "Lược sử thời gian", "Stephen Hawking", "Khoa học", 2020, 4, 4, "Vũ trụ", "Giải thích các câu hỏi lớn về vũ trụ, thời gian và những quy luật nền tảng của tự nhiên."),
        Book(18, "Vũ trụ trong vỏ hạt dẻ", "Stephen Hawking", "Khoa học", 2021, 3, 3, "Vật lý", "Dẫn nhập trực quan vào các ý tưởng vật lý hiện đại và cấu trúc của vũ trụ."),
        Book(19, "Lược sử các phát minh", "William Potter", "Khoa học", 2022, 5, 5, "Khám phá", "Câu chuyện về những phát minh đã làm thay đổi đời sống con người qua nhiều thời kỳ."),
        Book(20, "Gen: Lịch sử và tương lai của nhân loại", "Siddhartha Mukherjee", "Khoa học", 2020, 2, 2, "Sinh học", "Hành trình khám phá gene, di truyền học và những câu hỏi đạo đức mà khoa học đặt ra."),
        Book(21, "Clean Code", "Robert C. Martin", "Công nghệ", 2021, 4, 4, "Lập trình", "Các nguyên tắc viết mã nguồn rõ ràng, dễ bảo trì và làm việc hiệu quả trong nhóm."),
        Book(22, "The Pragmatic Programmer", "David Thomas và Andrew Hunt", "Công nghệ", 2022, 3, 3, "Phần mềm", "Kinh nghiệm thực hành giúp lập trình viên xây dựng phần mềm linh hoạt và đáng tin cậy."),
        Book(23, "Code: The Hidden Language of Computer Hardware and Software", "Charles Petzold", "Công nghệ", 2020, 2, 2, "Máy tính", "Giải thích cách máy tính hoạt động từ những tín hiệu đơn giản đến phần mềm hiện đại."),
        Book(24, "Thiết kế giao diện người dùng", "Jenifer Tidwell", "Công nghệ", 2023, 3, 3, "UX / UI", "Các mẫu thiết kế giao diện giúp sản phẩm số dễ hiểu và thuận tiện cho người dùng."),
        Book(25, "Tư duy nhanh và chậm", "Daniel Kahneman", "Tâm lý học", 2021, 5, 5, "Tư duy", "Khám phá hai hệ thống tư duy ảnh hưởng đến phán đoán và quyết định hằng ngày."),
        Book(26, "Não bộ và hành vi", "David Eagleman", "Tâm lý học", 2020, 4, 4, "Nhận thức", "Giới thiệu cách bộ não hình thành nhận thức, lựa chọn và hành vi của con người."),
        Book(27, "Trí tuệ xúc cảm", "Daniel Goleman", "Tâm lý học", 2022, 3, 3, "Cảm xúc", "Vai trò của nhận biết và điều hòa cảm xúc trong học tập, công việc và các mối quan hệ."),
        Book(28, "Tâm lý học đám đông", "Gustave Le Bon", "Tâm lý học", 2019, 2, 2, "Xã hội", "Một công trình kinh điển về hành vi tập thể và ảnh hưởng của đám đông đến cá nhân."),
        Book(29, "Án mạng trên chuyến tàu tốc hành phương Đông", "Agatha Christie", "Trinh thám", 2021, 4, 4, "Vụ án", "Thám tử Hercule Poirot điều tra một vụ án bí ẩn giữa hành trình tàu bị mắc kẹt vì tuyết."),
        Book(30, "Và rồi chẳng còn ai", "Agatha Christie", "Trinh thám", 2020, 4, 4, "Bí ẩn", "Mười vị khách bị cô lập trên hòn đảo và lần lượt đối diện với một bí mật đáng sợ."),
        Book(31, "Sherlock Holmes: Dấu bộ tứ", "Arthur Conan Doyle", "Trinh thám", 2019, 3, 3, "Điều tra", "Sherlock Holmes lần theo những manh mối phức tạp trong một vụ án nhiều bí ẩn."),
        Book(32, "Cô gái có hình xăm rồng", "Stieg Larsson", "Trinh thám", 2022, 2, 2, "Hình sự", "Một nhà báo và nữ hacker cùng điều tra vụ mất tích lâu năm của một gia đình quyền lực."),
        Book(33, "Doraemon: Chú mèo máy đến từ tương lai", "Fujiko F. Fujio", "Truyện tranh", 2023, 5, 5, "Phiêu lưu vui nhộn", "Doraemon cùng Nobita khám phá những chuyến phiêu lưu kỳ thú với các bảo bối tương lai.", "genre-comic"),
        Book(34, "Thám tử lừng danh Conan: Vụ án đầu tiên", "Gosho Aoyama", "Truyện tranh", 2022, 4, 4, "Trinh thám", "Thám tử trung học Shinichi Kudo bắt đầu hành trình phá giải những vụ án bí ẩn.", "genre-comic"),
        Book(35, "One Piece: Bình minh của cuộc phiêu lưu", "Eiichiro Oda", "Truyện tranh", 2023, 4, 4, "Phiêu lưu", "Luffy ra khơi với ước mơ tìm thấy kho báu huyền thoại và trở thành Vua Hải Tặc.", "genre-comic"),
        Book(36, "Shin - Cậu bé bút chì", "Yoshito Usui", "Truyện tranh", 2021, 3, 3, "Hài hước", "Những tình huống tinh nghịch của Shin và gia đình tạo nên tiếng cười gần gũi.", "genre-comic"),
        Book(37, "Truyện cười dân gian Việt Nam", "Nhiều tác giả", "Truyện cười", 2022, 5, 5, "Dân gian", "Tuyển tập truyện cười dí dỏm, châm biếm thói hư tật xấu và đề cao trí thông minh dân gian.", "genre-comedy"),
        Book(38, "Ba Giai - Tú Xuất", "Nhiều tác giả", "Truyện cười", 2021, 3, 3, "Tiếu lâm", "Những màn đối đáp hóm hỉnh và cách ứng biến bất ngờ của hai nhân vật dân gian nổi tiếng.", "genre-comedy"),
        Book(39, "Truyện cười thế giới chọn lọc", "Nhiều tác giả", "Truyện cười", 2023, 4, 4, "Giải trí", "Các mẩu chuyện vui ngắn gọn từ nhiều nền văn hóa, phù hợp để đọc thư giãn mỗi ngày.", "genre-comedy"),
        Book(40, "Những chuyện cười thông minh", "Nhiều tác giả", "Truyện cười", 2020, 3, 3, "Thông minh", "Tuyển chọn những câu chuyện hài hước có cách kết thúc bất ngờ và giàu ý nghĩa.", "genre-comedy")
    ];
}
