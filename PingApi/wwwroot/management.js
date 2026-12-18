(() => {
  const $ = selector => document.querySelector(selector);
  const notice = $("#notice");
  const adminRail = $(".admin-rail");
  if (adminRail) {
    const menuButton = document.createElement("button");
    menuButton.type = "button";
    menuButton.className = "admin-menu-toggle";
    menuButton.setAttribute("aria-label", "Mở menu quản trị");
    menuButton.setAttribute("aria-expanded", "false");
    menuButton.textContent = "☰";
    $(".admin-header")?.prepend(menuButton);
    const scrim = document.createElement("button");
    scrim.type = "button";
    scrim.className = "admin-menu-scrim";
    scrim.setAttribute("aria-label", "Đóng menu quản trị");
    document.body.append(scrim);
    const setMenuOpen = open => {
      document.body.classList.toggle("admin-menu-open", open);
      menuButton.setAttribute("aria-expanded", String(open));
      menuButton.setAttribute("aria-label", open ? "Đóng menu quản trị" : "Mở menu quản trị");
    };
    menuButton.addEventListener("click", () => setMenuOpen(!document.body.classList.contains("admin-menu-open")));
    scrim.addEventListener("click", () => setMenuOpen(false));
    adminRail.querySelectorAll("a").forEach(link => link.addEventListener("click", () => setMenuOpen(false)));
    document.addEventListener("keydown", event => { if (event.key === "Escape") setMenuOpen(false); });
  }
  const escapeHtml = value => String(value ?? "").replace(/[&<>"']/g, char => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[char]));
  const api = async (url, options = {}) => {
    const response = await fetch(url, { credentials: "same-origin", headers: { "Content-Type": "application/json" }, ...options });
    const data = response.status === 204 ? null : await response.json().catch(() => null);
    if (!response.ok) throw new Error(data?.error || `Yêu cầu thất bại (${response.status})`);
    return data;
  };
  const say = (message, error = false) => { notice.textContent = message; notice.className = error ? "admin-notice error" : "admin-notice"; };
  let role = "", allReaders = [], allBooks = [], allReservations = [];

  function renderReaders() {
    const body = $("#reader-rows");
    if (!body) return;
    const query = ($("#reader-search")?.value || "").trim().toLocaleLowerCase("vi");
    const active = $("#reader-status")?.value ?? "";
    const rows = allReaders.filter(reader => (!query || [reader.name, reader.email, reader.phone, reader.libraryCardNumber, reader.studentCode].some(value => String(value || "").toLocaleLowerCase("vi").includes(query))) && (active === "" || String(reader.isActive) === active));
    body.innerHTML = rows.map(reader => `<tr><td>${reader.photoUrl ? `<img class="reader-thumb" src="${escapeHtml(reader.photoUrl)}" alt="">` : `<span class="reader-thumb reader-initial">${escapeHtml(reader.name.slice(0, 1).toUpperCase())}</span>`}${escapeHtml(reader.name)}<small><br>${escapeHtml(reader.className || "")} · ${escapeHtml(reader.department || "")} · ${escapeHtml(reader.readerType)}</small></td><td>${escapeHtml(reader.libraryCardNumber || "—")}<small><br>${escapeHtml(reader.cardStatus)} · Hạn ${reader.libraryCardExpiresAt ? new Date(reader.libraryCardExpiresAt).toLocaleDateString("vi-VN") : "—"}</small><button type="button" data-reader-card="${reader.id}">Xem / in thẻ</button></td><td>${escapeHtml(reader.email)}</td><td>${escapeHtml(reader.phone)}</td><td>${reader.isActive ? "Tài khoản hoạt động" : `Tài khoản khóa${reader.lockedReason ? ` · ${escapeHtml(reader.lockedReason)}` : ""}`}<small><br>Mượn ${reader.currentLoans}/${reader.maximumLoans} · Nợ ${Number(reader.outstandingFine || 0).toLocaleString("vi-VN")}đ</small></td><td><button type="button" data-reader-edit="${reader.id}">Sửa</button> <button type="button" data-reader-history="${reader.id}">Lịch sử</button> <button type="button" data-card-renew="${reader.id}">Gia hạn thẻ</button> <button type="button" data-card-reissue="${reader.id}">Cấp lại thẻ</button> <button type="button" data-card-lost="${reader.id}">Báo mất</button> <button type="button" data-card-lock="${reader.id}">${reader.cardStatus === "Locked" ? "Mở thẻ" : "Khóa thẻ"}</button> <button type="button" data-reader-id="${reader.id}" data-reader-active="${!reader.isActive}">${reader.isActive ? "Khóa tài khoản" : "Mở tài khoản"}</button> <button type="button" data-reader-reset="${reader.id}">Đặt lại mật khẩu</button></td></tr>`).join("") || '<tr><td colspan="6">Không tìm thấy bạn đọc phù hợp.</td></tr>';
    const picker = $("#card-reader-select");
    if (picker) {
      const selected = picker.value;
      picker.innerHTML = '<option value="">Chọn một bạn đọc…</option>' + allReaders.map(reader => `<option value="${reader.id}">${escapeHtml(reader.name)} · ${escapeHtml(reader.libraryCardNumber || "Chưa cấp thẻ")}</option>`).join("");
      picker.value = allReaders.some(reader => reader.id === selected) ? selected : "";
      renderCardSummary();
    }
  }
  function renderCardSummary() {
    const picker = $("#card-reader-select"), host = $("#card-summary"), open = $("#card-open-selected");
    if (!picker || !host || !open) return;
    const reader = allReaders.find(item => item.id === picker.value);
    open.disabled = !reader;
    host.innerHTML = reader ? `<strong>${escapeHtml(reader.name)}</strong><span>${escapeHtml(reader.libraryCardNumber || "Chưa cấp thẻ")} · ${escapeHtml(reader.cardStatus)}</span><span>Hạn ${reader.libraryCardExpiresAt ? new Date(reader.libraryCardExpiresAt).toLocaleDateString("vi-VN") : "—"} · ${reader.currentLoans}/${reader.maximumLoans} sách đang mượn · Nợ ${Number(reader.outstandingFine || 0).toLocaleString("vi-VN")} đồng</span>` : "Chọn bạn đọc để xem hồ sơ thẻ, lịch sử thẻ và bản in.";
  }
  async function loadReaders() { allReaders = await api("/admin/readers"); renderReaders(); }

  function renderBooks() {
    const body = $("#book-rows");
    if (!body) return;
    const query = ($("#book-search")?.value || "").trim().toLocaleLowerCase("vi");
    const category = $("#book-category")?.value || "";
    const rows = allBooks.filter(book => (!query || [book.title, book.author, book.category, book.isbn].some(value => String(value || "").toLocaleLowerCase("vi").includes(query))) && (!category || book.category === category));
    body.innerHTML = rows.map(book => `<tr><td>${escapeHtml(book.title)}<small><br>${escapeHtml(book.author)} · ${escapeHtml(book.publisher || "")}</small></td><td>${escapeHtml(book.isbn || "—")}</td><td>${escapeHtml(book.category)}</td><td>${book.availableCopies} / ${book.totalCopies}</td><td>${book.isHidden ? "Đã ẩn" : "Đang lưu hành"}</td><td><button type="button" data-edit="${book.id}">Sửa</button> <button type="button" data-hidden="${book.id}" data-is-hidden="${!book.isHidden}">${book.isHidden ? "Hiện lại" : "Ẩn"}</button></td></tr>`).join("") || '<tr><td colspan="6">Không tìm thấy đầu sách phù hợp.</td></tr>';
    const categories = $("#book-category");
    if (categories) {
      const selected = categories.value;
      categories.innerHTML = '<option value="">Mọi thể loại</option>' + [...new Set(allBooks.map(book => book.category))].sort((a, b) => a.localeCompare(b, "vi")).map(value => `<option value="${escapeHtml(value)}">${escapeHtml(value)}</option>`).join("");
      categories.value = selected;
    }
  }
  async function loadBooks() { allBooks = await api("/books?includeHidden=true"); renderBooks(); }

  function renderReservations() {
    const body = $("#reservation-rows");
    if (!body) return;
    const query = ($("#reservation-search")?.value || "").trim().toLocaleLowerCase("vi");
    const selected = $("#reservation-filter")?.value || "";
    const now = Date.now();
    const rows = allReservations.filter(row => (!query || `${row.userName} ${row.bookTitle}`.toLocaleLowerCase("vi").includes(query)) && (!selected || (selected === "Overdue" ? row.status === "Borrowed" && row.dueAt && new Date(row.dueAt).getTime() < now : row.status === selected)));
    const labels = { Pending: "Đang chờ", Reserved: "Chờ nhận sách", Borrowed: "Đang mượn", Returned: "Đã trả", Rejected: "Từ chối", Cancelled: "Đã hủy", Lost: "Báo mất" };
    body.innerHTML = rows.map(row => {
      const overdue = row.status === "Borrowed" && row.dueAt && new Date(row.dueAt).getTime() < now;
      const fineBalance = Math.max(0, Number(row.fineAmount || 0) - Number(row.finePaidAmount || 0) - Number(row.fineWaivedAmount || 0));
      let actions = "—";
      if (row.status === "Pending") actions = `<button data-action="approve" data-id="${row.id}">Duyệt</button> <button data-action="reject" data-id="${row.id}">Từ chối</button>`;
      else if (row.status === "Reserved") actions = `<button data-action="borrow" data-id="${row.id}">Giao sách</button> <button data-action="cancel" data-id="${row.id}">Hủy giữ</button>`;
      else if (row.status === "Borrowed") actions = `<button data-action="return" data-id="${row.id}">Nhận trả</button> <button data-action="renew" data-id="${row.id}">Gia hạn</button>${overdue ? ` <button data-action="remind" data-id="${row.id}">Nhắc trả</button>` : ""}`;
      if (fineBalance > 0) actions += ` <button data-action="payment" data-id="${row.id}" data-balance="${fineBalance}">Thu ${fineBalance.toLocaleString("vi-VN")}đ</button> <button data-action="waive" data-id="${row.id}" data-balance="${fineBalance}">Miễn giảm</button>`;
      return `<tr><td>${escapeHtml(row.userName)}</td><td>${escapeHtml(row.bookTitle)}<small><br>Phạt ${Number(row.fineAmount || 0).toLocaleString("vi-VN")}đ · Đã nộp ${Number(row.finePaidAmount || 0).toLocaleString("vi-VN")}đ · Đã miễn ${Number(row.fineWaivedAmount || 0).toLocaleString("vi-VN")}đ</small></td><td>${overdue ? "Quá hạn" : labels[row.status] || escapeHtml(row.status)}${row.renewalCount ? `<small><br>Đã gia hạn ${row.renewalCount} lần</small>` : ""}${row.fineWaiverReason ? `<small><br>Lý do miễn: ${escapeHtml(row.fineWaiverReason)}</small>` : ""}</td><td>${row.dueAt ? new Date(row.dueAt).toLocaleDateString("vi-VN") : "—"}</td><td>${actions}</td></tr>`;
    }).join("") || '<tr><td colspan="5">Không có phiếu phù hợp.</td></tr>';
  }
  async function loadReservations() {
    const status = $("#reservation-filter")?.value || "";
    allReservations = await api("/staff/reservations" + (status && status !== "Overdue" ? `?status=${encodeURIComponent(status)}` : ""));
    renderReservations();
  }
  function renderDirectLoanChoices() {
    const readers = $("#direct-loan-reader"), books = $("#direct-loan-book");
    if (!readers || !books) return;
    readers.innerHTML = '<option value="">Chọn bạn đọc</option>' + allReaders.filter(reader => reader.isActive && reader.cardStatus === "Active" && reader.outstandingFine <= 0 && reader.currentLoans < reader.maximumLoans).map(reader => `<option value="${reader.id}">${escapeHtml(reader.name)} · ${escapeHtml(reader.libraryCardNumber)}</option>`).join("");
    books.innerHTML = '<option value="">Chọn đầu sách</option>' + allBooks.filter(book => !book.isHidden && book.availableCopies > 0).map(book => `<option value="${book.id}">${escapeHtml(book.title)} · còn ${book.availableCopies}</option>`).join("");
  }
  async function loadStats() {
    const stats = await api("/admin/statistics");
    const cards = $("#stat-cards");
    if (cards) {
      const labels = { bookTitles: "Đầu sách", totalCopies: "Tổng số bản", availableCopies: "Bản còn", readers: "Độc giả", pendingRequests: "Chờ xử lý", activeLoans: "Đang mượn", overdueLoans: "Quá hạn" };
      cards.innerHTML = Object.entries(labels).map(([key, label]) => `<article><small>${label}</small><h2>${stats[key]}</h2></article>`).join("");
    }
    const popular = $("#popular-books");
    if (popular) popular.innerHTML = stats.popularBooks.map(book => `<li>${escapeHtml(book.title)} — ${book.loanCount} lượt</li>`).join("") || "<li>Chưa có dữ liệu</li>";
  }

  $("#reader-search")?.addEventListener("input", renderReaders);
  $("#reader-status")?.addEventListener("change", renderReaders);
  $("#card-reader-select")?.addEventListener("change", renderCardSummary);
  $("#card-open-selected")?.addEventListener("click", () => { const id = $("#card-reader-select").value; if (id) showReaderCard(id).catch(error => say(error.message, true)); });
  $("#reload-readers")?.addEventListener("click", () => loadReaders().then(() => say("Đã cập nhật danh sách bạn đọc.")).catch(error => say(error.message, true)));
  $("#reader-rows")?.addEventListener("click", async event => {
    const lock = event.target.closest("[data-reader-id]");
    const reset = event.target.closest("[data-reader-reset]");
    const edit = event.target.closest("[data-reader-edit]");
    const card = event.target.closest("[data-card-renew], [data-card-reissue]");
    const lost = event.target.closest("[data-card-lost]");
    const cardLock = event.target.closest("[data-card-lock]");
    const history = event.target.closest("[data-reader-history]");
    const cardView = event.target.closest("[data-reader-card]");
    try {
      if (card || lost || cardLock) {
        const id = card?.dataset.cardRenew || card?.dataset.cardReissue || lost?.dataset.cardLost || cardLock?.dataset.cardLock;
        const action = card?.dataset.cardRenew ? "renew" : card?.dataset.cardReissue ? "reissue" : lost ? "lost" : allReaders.find(item => item.id === id)?.cardStatus === "Locked" ? "unlock" : "lock";
        const reason = action === "lost" || action === "lock" ? prompt(action === "lost" ? "Ghi chú tình trạng thẻ bị mất:" : "Lý do khóa thẻ:") : "";
        if ((action === "lost" || action === "lock") && !reason?.trim()) return;
        await api(`/admin/readers/${id}/card`, { method: "POST", body: JSON.stringify({ action, reason: reason || "" }) });
        say(action === "reissue" ? "Đã cấp thẻ mới. Thẻ cũ được lưu vào lịch sử." : action === "lost" ? "Đã khóa thẻ báo mất." : action === "lock" ? "Đã khóa thẻ." : action === "unlock" ? "Đã mở khóa thẻ." : "Đã gia hạn thẻ thêm một năm."); await loadReaders();
      } else if (cardView) {
        await showReaderCard(cardView.dataset.readerCard);
      } else if (history) {
        const rows = await api(`/admin/readers/${history.dataset.readerHistory}/reservations`);
        const dialog = $("#reader-history");
        $("#reader-history-list").innerHTML = rows.map(row => `<li><strong>${escapeHtml(row.bookTitle)}</strong> · ${escapeHtml(row.status)} · ${new Date(row.createdAt).toLocaleDateString("vi-VN")}${row.dueAt ? ` · Hạn trả ${new Date(row.dueAt).toLocaleDateString("vi-VN")}` : ""}</li>`).join("") || "<li>Chưa có lịch sử mượn.</li>";
        dialog.showModal();
      } else if (edit) {
        const reader = allReaders.find(item => item.id === edit.dataset.readerEdit), form = $("#reader-form");
        if (!reader || !form) return;
        for (const [key, value] of Object.entries({ id: reader.id, name: reader.name, email: reader.email, phone: reader.phone, studentCode: reader.studentCode, className: reader.className, readerType: reader.readerType, dateOfBirth: reader.dateOfBirth, photoUrl: reader.photoUrl, department: reader.department, address: reader.address })) if (form.elements[key]) form.elements[key].value = value || "";
        form.elements.password.required = false;
        $("#reader-form-title").textContent = "Cập nhật tài khoản";
        form.scrollIntoView({ behavior: "smooth" });
      } else if (lock) {
        const active = lock.dataset.readerActive === "true";
        const reason = active ? prompt("Nhập lý do khóa tài khoản:") : "";
        if (active && !reason?.trim()) return;
        await api(`/admin/readers/${lock.dataset.readerId}/status`, { method: "PATCH", body: JSON.stringify({ isActive: active, reason: reason?.trim() || "" }) });
        say(active ? "Đã khóa tài khoản." : "Đã mở khóa tài khoản.");
        await loadReaders();
      } else if (reset) {
        if (!confirm("Tạo liên kết đặt lại mật khẩu cho bạn đọc này? Admin không thể xem mật khẩu hiện tại.")) return;
        const result = await api(`/admin/readers/${reset.dataset.readerReset}/reset-password`, { method: "POST" });
        if (result.developmentResetUrl) say(`Liên kết đặt lại (chỉ dùng trong môi trường phát triển): ${result.developmentResetUrl}`);
        else say(result.message || "Đã gửi hướng dẫn đặt lại mật khẩu.");
      }
    } catch (error) { say(error.message, true); }
  });

  $("#reader-form-reset")?.addEventListener("click", () => setTimeout(() => { $("#reader-form").elements.password.required = true; $("#reader-form-title").textContent = "Tạo tài khoản"; }, 0));
  $("#reader-form")?.addEventListener("submit", async event => {
    event.preventDefault();
    const form = event.currentTarget, data = new FormData(form), id = data.get("id");
    const reader = Object.fromEntries(["name", "email", "phone", "studentCode", "className", "readerType", "dateOfBirth", "photoUrl", "department", "address"].map(key => [key, data.get(key) || ""]));
    try {
      if (id) await api(`/admin/readers/${id}`, { method: "PUT", body: JSON.stringify(reader) });
      else await api("/admin/readers", { method: "POST", body: JSON.stringify({ ...reader, password: data.get("password") }) });
      form.reset(); form.elements.password.required = true; $("#reader-form-title").textContent = "Tạo tài khoản";
      say(id ? "Đã cập nhật hồ sơ bạn đọc." : "Đã tạo tài khoản bạn đọc. Mã thẻ được cấp tự động."); await loadReaders();
    } catch (error) { say(error.message, true); }
  });
  $("#reader-history-close")?.addEventListener("click", () => $("#reader-history").close());
  $("#reader-card-close")?.addEventListener("click", () => $("#reader-card-dialog").close());
  $("#reader-card-print")?.addEventListener("click", () => window.print());

  async function showReaderCard(readerId) {
    const reader = allReaders.find(item => item.id === readerId);
    if (!reader) return;
    const cards = await api(`/admin/readers/${readerId}/cards`);
    const card = cards[0];
    const printArea = $("#reader-card-print-area");
    if (!card) {
      printArea.innerHTML = '<p class="panel-note">Bạn đọc chưa được cấp thẻ.</p>';
    } else {
      const photo = reader.photoUrl ? `<img class="membership-photo" src="${escapeHtml(reader.photoUrl)}" alt="Ảnh ${escapeHtml(reader.name)}">` : `<div class="membership-photo membership-initial">${escapeHtml(reader.name.slice(0, 1).toUpperCase())}</div>`;
      printArea.innerHTML = `<article class="membership-card-print"><div class="membership-brand"><span class="membership-logo">m</span><span><strong>MỘC</strong><small>THƯ VIỆN</small></span><span class="membership-school">HỆ THỐNG THƯ VIỆN</span></div><div class="membership-main">${photo}<div class="membership-fields"><small>THẺ BẠN ĐỌC · ${escapeHtml(reader.readerType === "Student" ? "SINH VIÊN" : reader.readerType === "Faculty" ? "GIẢNG VIÊN" : "KHÁCH")}</small><h2>${escapeHtml(reader.name)}</h2><span>Mã bạn đọc: <strong>${escapeHtml(card.cardNumber)}</strong></span><span>Ngày sinh: ${reader.dateOfBirth ? new Date(`${reader.dateOfBirth}T00:00:00`).toLocaleDateString("vi-VN") : "—"}</span><span>Lớp / đơn vị: ${escapeHtml(reader.className || reader.department || "—")}</span><span>Ngày cấp: ${new Date(card.issuedAt).toLocaleDateString("vi-VN")}</span><span>Hết hạn: ${new Date(card.expiresAt).toLocaleDateString("vi-VN")}</span></div></div><div class="membership-barcode">${code39Svg(card.cardNumber)}<small>${escapeHtml(card.cardNumber)}</small></div></article>`;
    }
    $("#reader-card-internal").innerHTML = `<h3>Thông tin chỉ lưu trong hệ thống</h3><div class="card-internal-grid"><span>Trạng thái thẻ<strong>${escapeHtml(card?.status || reader.cardStatus)}</strong></span><span>Lý do khóa / báo mất<strong>${escapeHtml(card?.statusReason || reader.lockedReason || "—")}</strong></span><span>Email<strong>${escapeHtml(reader.email)}</strong></span><span>Điện thoại<strong>${escapeHtml(reader.phone)}</strong></span><span>Địa chỉ<strong>${escapeHtml(reader.address || "—")}</strong></span><span>Tài khoản liên kết<strong>${escapeHtml(reader.email)} · ${reader.isActive ? "Hoạt động" : "Đã khóa"}</strong></span><span>Giới hạn mượn<strong>${reader.maximumLoans} sách · ${reader.loanDays} ngày</strong></span><span>Sách đang mượn<strong>${reader.currentLoans}</strong></span><span>Phạt còn nợ<strong>${Number(reader.outstandingFine || 0).toLocaleString("vi-VN")} đồng</strong></span></div><h3>Lịch sử thẻ</h3><ul class="card-history-list">${cards.map(item => `<li><strong>${escapeHtml(item.cardNumber)}</strong> · ${escapeHtml(item.status)} · ${new Date(item.issuedAt).toLocaleDateString("vi-VN")} – ${new Date(item.expiresAt).toLocaleDateString("vi-VN")}${item.statusReason ? ` · ${escapeHtml(item.statusReason)}` : ""}</li>`).join("")}</ul>`;
    $("#reader-card-dialog").showModal();
  }

  function code39Svg(value) {
    const patterns = { "0":"000110100", "1":"100100001", "2":"001100001", "3":"101100000", "4":"000110001", "5":"100110000", "6":"001110000", "7":"000100101", "8":"100100100", "9":"001100100", A:"100001001", B:"001001001", C:"101001000", D:"000011001", E:"100011000", F:"001011000", G:"000001101", H:"100001100", I:"001001100", J:"000011100", K:"100000011", L:"001000011", M:"101000010", N:"000010011", O:"100010010", P:"001010010", Q:"000000111", R:"100000110", S:"001000110", T:"000010110", U:"110000001", V:"011000001", W:"111000000", X:"010010001", Y:"110010000", Z:"011010000", "-":"010000101", "*":"010010100" };
    const chars = `*${String(value).toUpperCase()}*`;
    let x = 10, bars = "";
    for (const char of chars) {
      const pattern = patterns[char];
      if (!pattern) continue;
      [...pattern].forEach((wide, index) => { const width = wide === "1" ? 3 : 1; if (index % 2 === 0) bars += `<rect x="${x}" y="0" width="${width}" height="42"/>`; x += width; });
      x += 1;
    }
    x += 10;
    return `<svg class="code39" viewBox="0 0 ${x} 42" role="img" aria-label="Mã vạch ${escapeHtml(value)}" xmlns="http://www.w3.org/2000/svg">${bars}</svg>`;
  }
  $("#reader-import")?.addEventListener("change", async event => {
    const file = event.target.files?.[0]; if (!file) return;
    try {
      const rows = parseCsv(await file.text());
      if (rows.length < 2) throw new Error("Tệp cần có dòng tiêu đề và ít nhất một dòng bạn đọc.");
      const headers = rows[0].map(value => value.trim().toLowerCase());
      const column = name => headers.indexOf(name);
      const required = ["name", "email", "phone", "password"];
      if (required.some(name => column(name) < 0)) throw new Error("CSV cần các cột: name,email,phone,password (có thể thêm studentCode,className,readerType).");
      let created = 0;
      for (const values of rows.slice(1).filter(row => row.some(value => value.trim()))) {
        const value = name => column(name) < 0 ? "" : values[column(name)] || "";
        await api("/admin/readers", { method: "POST", body: JSON.stringify({ name: value("name"), email: value("email"), phone: value("phone"), password: value("password"), studentCode: value("studentcode"), className: value("classname"), readerType: value("readertype") || "Student", dateOfBirth: value("dateofbirth") || null, photoUrl: value("photourl"), department: value("department"), address: value("address") }) });
        created++;
      }
      say(`Đã nhập ${created} tài khoản.`); await loadReaders();
    } catch (error) { say(error.message, true); }
    finally { event.target.value = ""; }
  });

  function parseCsv(text) {
    const firstLine = text.split(/\r?\n/, 1)[0] || "";
    const delimiter = (firstLine.match(/;/g) || []).length > (firstLine.match(/,/g) || []).length ? ";" : ",";
    const rows = []; let row = [], value = "", quoted = false;
    for (let index = 0; index < text.length; index++) {
      const char = text[index];
      if (char === '"' && quoted && text[index + 1] === '"') { value += '"'; index++; }
      else if (char === '"') quoted = !quoted;
      else if (char === delimiter && !quoted) { row.push(value); value = ""; }
      else if ((char === "\n" || char === "\r") && !quoted) { if (char === "\r" && text[index + 1] === "\n") index++; row.push(value); rows.push(row); row = []; value = ""; }
      else value += char;
    }
    if (value || row.length) { row.push(value); rows.push(row); }
    return rows;
  }

  $("#book-search")?.addEventListener("input", renderBooks);
  $("#book-category")?.addEventListener("change", renderBooks);
  $("#reload-books")?.addEventListener("click", () => loadBooks().then(() => say("Đã cập nhật danh mục.")).catch(error => say(error.message, true)));
  $("#book-import")?.addEventListener("change", async event => {
    const file = event.target.files?.[0]; if (!file) return;
    try {
      const rows = parseCsv(await file.text());
      if (rows.length < 2) throw new Error("Tệp cần có dòng tiêu đề và ít nhất một đầu sách.");
      const headers = rows[0].map(value => value.trim().toLowerCase());
      const column = name => headers.indexOf(name);
      const required = ["title", "author", "category", "publishedyear", "totalcopies"];
      if (required.some(name => column(name) < 0)) throw new Error("CSV cần các cột: title,author,category,publishedYear,totalCopies.");
      let created = 0;
      for (const values of rows.slice(1).filter(row => row.some(value => value.trim()))) {
        const value = name => column(name) < 0 ? "" : values[column(name)] || "";
        await api("/books", { method: "POST", body: JSON.stringify({ title: value("title"), author: value("author"), category: value("category"), publishedYear: Number(value("publishedyear")), totalCopies: Number(value("totalcopies")), isbn: value("isbn"), publisher: value("publisher"), language: value("language"), coverPrice: Number(value("coverprice") || 0), coverKey: value("coverkey"), tag: value("tag"), description: value("description") }) });
        created++;
      }
      say(`Đã nhập ${created} đầu sách.`); await loadBooks();
    } catch (error) { say(error.message, true); }
    finally { event.target.value = ""; }
  });
  $("#book-form")?.addEventListener("submit", async event => {
    event.preventDefault();
    try {
      const form = new FormData(event.currentTarget), id = form.get("id");
      const keys = ["title", "author", "category", "publishedYear", "totalCopies", "coverKey", "tag", "description", "isbn", "publisher", "language", "coverPrice"];
      const body = Object.fromEntries(keys.map(key => [key, ["publishedYear", "totalCopies"].includes(key) ? Number(form.get(key)) : key === "coverPrice" ? Number(form.get(key) || 0) : form.get(key) || ""]));
      body.isHidden = form.elements.isHidden.checked;
      await api(id ? `/books/${id}` : "/books", { method: id ? "PUT" : "POST", body: JSON.stringify(body) });
      event.currentTarget.reset(); say("Đã lưu đầu sách."); await loadBooks();
    } catch (error) { say(error.message, true); }
  });
  $("#book-rows")?.addEventListener("click", async event => {
    const edit = event.target.closest("[data-edit]"), toggle = event.target.closest("[data-hidden]");
    try {
      if (edit) {
        const book = await api(`/books/${edit.dataset.edit}`), form = $("#book-form");
        for (const [key, value] of Object.entries(book)) if (form.elements[key] && form.elements[key].type !== "checkbox") form.elements[key].value = value;
        if (form.elements.isHidden) form.elements.isHidden.checked = book.isHidden;
        form.scrollIntoView({ behavior: "smooth" });
      } else if (toggle) {
        await api(`/admin/books/${toggle.dataset.hidden}/visibility`, { method: "PATCH", body: JSON.stringify({ isHidden: toggle.dataset.isHidden === "true" }) });
        say(toggle.dataset.isHidden === "true" ? "Đã ẩn đầu sách khỏi danh mục bạn đọc." : "Đã hiện lại đầu sách."); await loadBooks();
      }
    } catch (error) { say(error.message, true); }
  });

  $("#reservation-search")?.addEventListener("input", renderReservations);
  $("#reload-reservations")?.addEventListener("click", () => loadReservations().then(() => say("Đã cập nhật phiếu mượn trả.")).catch(error => say(error.message, true)));
  $("#reservation-filter")?.addEventListener("change", () => loadReservations().catch(error => say(error.message, true)));
  if ($("#reservation-filter") && !$("#reservation-filter [value=Overdue]")) $("#reservation-filter").add(new Option("Quá hạn", "Overdue"));
  const adminRoute = new URLSearchParams(location.search);
  if ($("#reservation-filter") && ["Pending", "Reserved", "Borrowed", "Returned", "Rejected", "Cancelled"].includes(adminRoute.get("status"))) $("#reservation-filter").value = adminRoute.get("status");
  if (adminRoute.get("newLoan") === "1" && $("#direct-loan-form")) $("#direct-loan-form").hidden = false;
  $("#direct-loan-open")?.addEventListener("click", () => { $("#direct-loan-form").hidden = false; });
  $("#direct-loan-cancel")?.addEventListener("click", () => { $("#direct-loan-form").hidden = true; });
  $("#direct-loan-form")?.addEventListener("submit", async event => {
    event.preventDefault();
    try {
      const dueDate = $("#direct-loan-due").value || null;
      await api("/admin/reservations/direct", { method: "POST", body: JSON.stringify({ userId: $("#direct-loan-reader").value, bookId: $("#direct-loan-book").value, dueDate }) });
      event.currentTarget.reset(); event.currentTarget.hidden = true;
      say("Đã tạo phiếu mượn tại quầy.");
      await Promise.all([loadReservations(), loadBooks()]); renderDirectLoanChoices();
    } catch (error) { say(error.message, true); }
  });
  $("#reservation-export")?.addEventListener("click", () => {
    const quote = value => `"${String(value ?? "").replaceAll('"', '""')}"`;
    const rows = [["Bạn đọc", "Đầu sách", "Trạng thái", "Ngày tạo", "Hạn trả", "Tiền phạt", "Đã nộp", "Đã miễn"], ...allReservations.map(row => [row.userName, row.bookTitle, row.status, new Date(row.createdAt).toLocaleString("vi-VN"), row.dueAt ? new Date(row.dueAt).toLocaleDateString("vi-VN") : "", row.fineAmount, row.finePaidAmount, row.fineWaivedAmount])];
    const csv = String.fromCharCode(0xFEFF) + rows.map(row => row.map(quote).join(",")).join(String.fromCharCode(13, 10));
    const url = URL.createObjectURL(new Blob([csv], { type: "text/csv;charset=utf-8" }));
    const link = document.createElement("a"); link.href = url; link.download = "phieu-muon-tra.csv"; link.click(); URL.revokeObjectURL(url);
  });
  $("#reservation-rows")?.addEventListener("click", async event => {
    const button = event.target.closest("[data-action]");
    if (!button) return;
    try {
      const action = button.dataset.action, id = button.dataset.id;
      let result;
      if (["approve", "reject", "cancel"].includes(action)) result = await api(`/admin/reservations/${id}/action`, { method: "POST", body: JSON.stringify({ action }) });
      else if (action === "borrow" || action === "return") result = await api(`/reservations/${id}/${action}`, { method: "POST" });
      else if (action === "renew") result = await api(`/staff/reservations/${id}/renew`, { method: "POST" });
      else if (action === "payment") {
        const raw = prompt(`Số tiền cần thu (tối đa ${Number(button.dataset.balance).toLocaleString("vi-VN")} đồng):`, button.dataset.balance);
        if (!raw) return;
        result = await api(`/staff/reservations/${id}/fine/payment`, { method: "POST", body: JSON.stringify({ amount: Number(raw) }) });
      } else if (action === "waive") {
        const raw = prompt(`Số tiền miễn giảm (tối đa ${Number(button.dataset.balance).toLocaleString("vi-VN")} đồng):`);
        if (!raw) return;
        const reason = prompt("Lý do miễn giảm:"); if (!reason?.trim()) return;
        result = await api(`/staff/reservations/${id}/fine/waive`, { method: "POST", body: JSON.stringify({ amount: Number(raw), reason }) });
      } else if (action === "remind") result = await api(`/staff/reservations/${id}/remind`, { method: "POST" });
      say(result?.message || ({ approve: "Đã duyệt và giữ sách cho bạn đọc.", reject: "Đã từ chối phiếu đặt mượn.", cancel: "Đã hủy phiếu giữ sách.", borrow: "Đã ghi nhận giao sách.", return: "Đã ghi nhận trả sách.", renew: "Đã gia hạn phiếu mượn.", payment: "Đã ghi nhận thu phạt.", waive: "Đã ghi nhận miễn giảm tiền phạt.", remind: "Đã gửi email nhắc trả sách." }[action] || "Đã cập nhật phiếu."));
      await Promise.all([loadReservations(), loadBooks()]); renderDirectLoanChoices();
    } catch (error) { say(error.message, true); }
  });

  (async () => {
    try {
      const session = await api("/auth/me");
      role = session.role;
      const expected = document.body.classList.contains("librarian-page") ? "Librarian" : "Admin";
      if (role !== expected && !(role === "Admin" && expected === "Librarian")) {
        location.replace(role === "Admin" ? "admin.html" : role === "Librarian" ? "librarian.html" : "index.html");
        return;
      }
      $("#staff-name").textContent = session.name;
      $("#staff-logout").addEventListener("click", async () => { try { await api("/auth/logout", { method: "POST" }); } finally { location.replace("login.html"); } });
      const jobs = [];
      if ($("#stat-cards")) jobs.push(loadStats());
      if ($("#reader-rows")) jobs.push(loadReaders());
      if ($("#book-rows")) jobs.push(loadBooks());
      if ($("#reservation-rows")) jobs.push(loadReservations());
      if ($("#direct-loan-form")) jobs.push(loadReaders(), loadBooks());
      const results = await Promise.allSettled(jobs);
      if ($("#direct-loan-form")) renderDirectLoanChoices();
      const failed = results.find(result => result.status === "rejected");
      if (failed) say(failed.reason.message, true);
    } catch (error) {
      say(error.message, true);
      if (error.message.includes("401")) location.replace("login.html");
    }
  })();
})();
