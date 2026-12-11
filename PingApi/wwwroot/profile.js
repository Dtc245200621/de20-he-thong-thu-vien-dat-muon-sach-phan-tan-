(() => {
  const $ = selector => document.querySelector(selector);
  const escapeHTML = value => String(value ?? "").replace(/[&<>"']/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
  async function get(path) {
    const response = await fetch(path, { credentials: "same-origin" });
    const payload = await response.json().catch(() => ({}));
    if (!response.ok) throw new Error(payload.error || `Yêu cầu thất bại (${response.status})`);
    return payload;
  }
  (async () => {
    try {
      const user = await get("/auth/me");
      $("#profile-name").textContent = user.name;
      $("#profile-avatar").textContent = user.name.trim().charAt(0).toUpperCase();
      $("#profile-email").textContent = user.email;
      $("#profile-phone").textContent = user.phone || "Chưa cập nhật";
      let views = [];
      try { views = JSON.parse(localStorage.getItem(`library-view-history:${user.id}`) || "[]"); } catch { }
      $("#view-history-list").innerHTML = views.length
        ? views.map(book => `<li>${escapeHTML(book.title)}<small>${escapeHTML(book.author)} · ${new Intl.DateTimeFormat("vi-VN", { dateStyle: "short", timeStyle: "short" }).format(new Date(book.viewedAt))}</small></li>`).join("")
        : "<li>Chưa xem cuốn sách nào.</li>";
      const reservations = await get(`/users/${user.id}/reservations`);
      const returned = reservations.filter(row => row.status === "Returned");
      $("#read-books-list").innerHTML = returned.length
        ? returned.map(row => `<li>${escapeHTML(row.bookTitle)}<small>Đã trả thư viện · ${new Intl.DateTimeFormat("vi-VN").format(new Date(row.updatedAt))}</small></li>`).join("")
        : "<li>Chưa có sách đã trả.</li>";
      if (location.hash) setTimeout(() => document.getElementById(location.hash.slice(1))?.scrollIntoView({ behavior: "smooth", block: "start" }), 100);
    } catch (error) {
      $("#profile-status").textContent = error.message;
      if (error.message.includes("401")) location.replace("login.html");
    }
  })();
  $("#profile-logout").addEventListener("click", async () => {
    await fetch("/auth/logout", { method: "POST", credentials: "same-origin" });
    localStorage.removeItem("library-user-id");
    location.assign("login.html");
  });
})();
