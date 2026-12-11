(() => {
  const sidebar = document.getElementById("library-sidebar");
  const toggle = document.getElementById("sidebar-toggle");
  const scrim = document.getElementById("sidebar-scrim");
  const accountMenu = document.getElementById("account-popover");
  const links = [...sidebar.querySelectorAll("[data-sidebar-view]")];
  if (window.innerWidth > 680) {
    document.body.classList.remove("sidebar-collapsed");
    if (window.innerWidth <= 1000) document.body.classList.add("sidebar-expanded");
    toggle.setAttribute("aria-expanded", "true");
    toggle.setAttribute("aria-label", "Thanh điều hướng luôn mở");
  }

  function setOpen(open) {
    if (window.innerWidth <= 680) {
      document.body.classList.toggle("sidebar-open", open);
      toggle.setAttribute("aria-expanded", String(open));
      toggle.setAttribute("aria-label", open ? "Đóng thanh điều hướng" : "Mở thanh điều hướng");
      scrim.hidden = !open;
    } else {
      document.body.classList.remove("sidebar-open", "sidebar-collapsed");
      document.body.classList.toggle("sidebar-expanded", window.innerWidth <= 1000);
      toggle.setAttribute("aria-expanded", "true");
      toggle.setAttribute("aria-label", "Thanh điều hướng luôn mở");
      scrim.hidden = true;
    }
  }
  function activate(link) {
    links.forEach(item => item.classList.toggle("active", item === link));
    const view = link.dataset.sidebarView;
    if (view === "account") {
      if (document.getElementById("my-account").hidden) { window.location.assign("login.html"); return; }
      window.setFavoritesView(false);
      document.getElementById("my-account").scrollIntoView({ behavior: "smooth", block: "start" });
    } else if (view === "favorites") {
      window.setFavoritesView(true);
      document.getElementById("collection").scrollIntoView({ behavior: "smooth", block: "start" });
    } else if (view === "catalog") {
      window.setFavoritesView(false);
      document.getElementById("collection").scrollIntoView({ behavior: "smooth", block: "start" });
    } else if (["all", "Pending", "Reserved", "Borrowed", "history"].includes(view)) {
      window.setFavoritesView(false);
      window.filterLibraryRequests?.(view === "all" ? "all" : view);
      document.getElementById("my-requests").scrollIntoView({ behavior: "smooth", block: "start" });
    } else {
      window.setFavoritesView(false);
      window.scrollTo({ top: 0, behavior: "smooth" });
    }
    if (window.innerWidth <= 680) setOpen(false);
  }

  links.forEach(link => link.addEventListener("click", event => { event.preventDefault(); activate(link); }));
  toggle.addEventListener("click", () => {
    const openMenu = accountMenu.hidden;
    if (window.innerWidth <= 680) setOpen(!document.body.classList.contains("sidebar-open"));
    else setOpen(true);
    accountMenu.hidden = !openMenu;
    toggle.setAttribute("aria-expanded", String(openMenu));
  });
  scrim.addEventListener("click", () => setOpen(false));
  document.addEventListener("click", event => {
    if (!event.target.closest(".hamburger-menu-wrap")) {
      accountMenu.hidden = true;
      if (window.innerWidth > 680) toggle.setAttribute("aria-expanded", "false");
    }
  });
  document.addEventListener("keydown", event => {
    if (event.key === "Escape") { setOpen(false); accountMenu.hidden = true; }
  });
  window.addEventListener("resize", () => {
    if (window.innerWidth > 680) {
      document.body.classList.remove("sidebar-open", "sidebar-collapsed");
      document.body.classList.toggle("sidebar-expanded", window.innerWidth <= 1000);
      scrim.hidden = true;
      toggle.setAttribute("aria-expanded", "true");
      toggle.setAttribute("aria-label", "Thanh điều hướng luôn mở");
    } else {
      document.body.classList.remove("sidebar-collapsed", "sidebar-expanded");
      accountMenu.hidden = true;
      toggle.setAttribute("aria-expanded", "false"); toggle.setAttribute("aria-label", "Mở thanh điều hướng"); scrim.hidden = true;
    }
  });
})();
