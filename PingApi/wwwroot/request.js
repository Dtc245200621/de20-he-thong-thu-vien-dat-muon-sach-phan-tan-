(() => {
  const params = new URLSearchParams(location.search);
  const displayId = Number(params.get("book"));
  const summary = document.getElementById("book-summary");
  const account = document.getElementById("account-state");
  const submit = document.getElementById("submit-request");
  const message = document.getElementById("message");
  let selectedBook;
  let signedIn = false;
  let activeUserId = "";

  async function load() {
    if (!Number.isInteger(displayId) || displayId < 1) {
      summary.innerHTML = "<p>Không tìm thấy sách đã chọn. Hãy quay lại thư viện và chọn một cuốn sách.</p>";
      return;
    }
    try {
      const [booksResponse, sessionResponse] = await Promise.all([
        fetch("/books", { credentials: "same-origin" }),
        fetch("/auth/me", { credentials: "same-origin" })
      ]);
      if (!booksResponse.ok) throw new Error("Không tải được danh mục sách. Vui lòng thử lại sau.");
      const books = await booksResponse.json();
      selectedBook = books[displayId - 1];
      if (!selectedBook) throw new Error("Sách này không còn trong danh mục.");
      summary.innerHTML = `<h2 class="book-title">${escapeHTML(selectedBook.title)}</h2><p class="book-author">${escapeHTML(selectedBook.author)}</p><div class="book-details"><span>Thể loại<strong>${escapeHTML(selectedBook.category)}</strong></span><span>Sẵn có<strong>${selectedBook.availableCopies} cuốn</strong></span></div>`;
      if (selectedBook.availableCopies < 1) {
        message.textContent = "Sách hiện đã được mượn hết.";
        return;
      }
      signedIn = sessionResponse.ok;
      if (signedIn) activeUserId = (await sessionResponse.json()).id;
      if (!signedIn) {
        account.hidden = false;
        account.innerHTML = 'Bạn cần <a href="login.html">đăng nhập</a> để gửi yêu cầu mượn sách.';
        submit.disabled = true;
        return;
      }
      submit.disabled = false;
    } catch (error) {
      summary.innerHTML = `<p>${escapeHTML(error.message)}</p>`;
    }
  }

  submit.addEventListener("click", async () => {
    if (!selectedBook || !signedIn) return;
    submit.disabled = true;
    message.classList.remove("success");
    message.textContent = "Đang gửi yêu cầu…";
    try {
      const response = await fetch("/reservations", {
        method: "POST",
        credentials: "same-origin",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ userId: activeUserId, bookId: selectedBook.id })
      });
      const result = await response.json().catch(() => ({}));
      if (!response.ok) throw new Error(result.error || `Gửi yêu cầu thất bại (${response.status}).`);
      message.textContent = "Đã gửi yêu cầu. Thư viện đang kiểm tra số bản còn.";
      message.classList.add("success");
      submit.hidden = true;
      document.getElementById("return-link").hidden = false;
    } catch (error) {
      message.textContent = error.message;
      submit.disabled = false;
    }
  });

  function escapeHTML(value) {
    return String(value ?? "").replace(/[&<>"']/g, char => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[char]));
  }

  load();
})();
