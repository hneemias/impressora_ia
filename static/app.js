(() => {
  "use strict";

  const state = {
    config: null,
    status: null,
    printers: [],
    jobs: [],
    selectedJobId: null,
    selectedProfileId: null,
    creatorFile: null,
    creatorFilename: "",
    creatorDraft: null,
    creatorPreview: "",
    creatorWarnings: [],
    creatorChat: [],
    creatorUndoStack: [],
  };

  // ---------- Toast (estilo Sonner — nunca usar alert()) ----------
  const toastContainer = document.getElementById("toast-container");
  const notifiedErrorKeys = new Set();

  function showToast(payload, type = "info", durationMs = 4200) {
    const el = document.createElement("div");
    el.className = `toast ${type}`;

    const body = document.createElement("div");
    body.className = "toast-body";

    if (payload && typeof payload === "object") {
      if (payload.title) {
        const titleEl = document.createElement("div");
        titleEl.className = "toast-title";
        titleEl.textContent = payload.title;
        body.appendChild(titleEl);
      }
      if (payload.message) {
        const msgEl = document.createElement("div");
        msgEl.className = "toast-msg";
        msgEl.textContent = payload.message;
        body.appendChild(msgEl);
      }
      if (payload.hint) {
        const hintEl = document.createElement("div");
        hintEl.className = "toast-hint";
        hintEl.textContent = payload.hint;
        body.appendChild(hintEl);
      }
    } else {
      const msgEl = document.createElement("div");
      msgEl.className = "toast-msg";
      msgEl.textContent = String(payload || "");
      body.appendChild(msgEl);
    }

    const closeBtn = document.createElement("button");
    closeBtn.className = "toast-close";
    closeBtn.type = "button";
    closeBtn.setAttribute("aria-label", "Fechar");
    closeBtn.innerHTML = "&times;";

    const close = () => {
      if (el.parentNode) el.remove();
    };
    closeBtn.addEventListener("click", close);

    el.appendChild(body);
    el.appendChild(closeBtn);
    toastContainer.appendChild(el);
    if (durationMs > 0) {
      setTimeout(close, durationMs);
    }
  }

  function showApiError(err, fallbackTitle = "Erro") {
    if (err && (err.title || err.hint)) {
      showToast(
        {
          title: err.title || fallbackTitle,
          message: err.message || "Ocorreu um erro inesperado.",
          hint: err.hint || "",
        },
        "error",
        7800
      );
      return;
    }
    showToast(
      {
        title: fallbackTitle,
        message: (err && err.message) || "Ocorreu um erro inesperado.",
      },
      "error",
      6500
    );
  }

  function notifyJobErrorToast(job) {
    if (!job || job.status !== "error" || !job.error_message) return;
    const key = `${job.id}:${job.updated_at || job.error_message}`;
    if (notifiedErrorKeys.has(key)) return;
    notifiedErrorKeys.add(key);
    showToast(
      {
        title: job.error_title || "Erro na impressão",
        message: job.error_message,
        hint: job.error_hint || "",
      },
      "error",
      8000
    );
  }

  // ---------- ModalConfirm acessível com focus trap (nunca usar window.confirm()) ----------
  const modalEl = document.getElementById("modal-confirm");
  const modalTitleEl = document.getElementById("modal-title");
  const modalMsgEl = document.getElementById("modal-message");
  const modalCancelBtn = document.getElementById("modal-cancel");
  const modalOkBtn = document.getElementById("modal-ok");

  function openModalConfirm({ title, message, confirmLabel = "Confirmar", danger = true }) {
    return new Promise((resolve) => {
      const previouslyFocused = document.activeElement;
      modalTitleEl.textContent = title;
      modalMsgEl.textContent = message;
      modalOkBtn.textContent = confirmLabel;
      modalOkBtn.className = danger ? "btn btn-danger" : "btn btn-primary";
      modalEl.classList.remove("hidden");
      modalCancelBtn.focus();

      const cleanup = (result) => {
        modalEl.classList.add("hidden");
        modalCancelBtn.removeEventListener("click", onCancel);
        modalOkBtn.removeEventListener("click", onOk);
        modalEl.removeEventListener("click", onBackdrop);
        document.removeEventListener("keydown", onKey);
        if (previouslyFocused && typeof previouslyFocused.focus === "function") {
          previouslyFocused.focus();
        }
        resolve(result);
      };
      const onCancel = () => cleanup(false);
      const onOk = () => cleanup(true);
      const onBackdrop = (ev) => {
        if (ev.target === modalEl) cleanup(false);
      };
      const onKey = (ev) => {
        if (ev.key === "Escape") {
          ev.preventDefault();
          cleanup(false);
        } else if (ev.key === "Tab") {
          const focusables = [modalCancelBtn, modalOkBtn];
          const first = focusables[0];
          const last = focusables[focusables.length - 1];
          if (ev.shiftKey && document.activeElement === first) {
            ev.preventDefault();
            last.focus();
          } else if (!ev.shiftKey && document.activeElement === last) {
            ev.preventDefault();
            first.focus();
          }
        }
      };

      modalCancelBtn.addEventListener("click", onCancel);
      modalOkBtn.addEventListener("click", onOk);
      modalEl.addEventListener("click", onBackdrop);
      document.addEventListener("keydown", onKey);
    });
  }

  // ---------- Tema Claro / Escuro ----------
  const btnThemeToggle = document.getElementById("btn-theme-toggle");

  function applyTheme(theme) {
    const resolved = theme === "dark" ? "dark" : "light";
    document.documentElement.setAttribute("data-theme", resolved);
    try { localStorage.setItem("impressora_ia_theme", resolved); } catch (_e) { }
    const moon = btnThemeToggle.querySelector(".icon-moon");
    const sun = btnThemeToggle.querySelector(".icon-sun");
    if (moon && sun) {
      moon.classList.toggle("hidden", resolved === "dark");
      sun.classList.toggle("hidden", resolved === "light");
    }
  }

  btnThemeToggle.addEventListener("click", () => {
    const current = document.documentElement.getAttribute("data-theme") || "light";
    applyTheme(current === "dark" ? "light" : "dark");
  });

  try {
    applyTheme(localStorage.getItem("impressora_ia_theme") || "light");
  } catch (_e) {
    applyTheme("light");
  }

  // ---------- Helpers HTTP ----------
  async function api(path, options = {}) {
    const resp = await fetch(path, options);
    const isJson = (resp.headers.get("content-type") || "").includes("application/json");
    const body = isJson ? await resp.json() : await resp.text();
    if (!resp.ok) {
      const msg = (body && body.detail) || (typeof body === "string" ? body : `Erro HTTP ${resp.status}`);
      const err = new Error(msg);
      if (body && typeof body === "object") {
        if (body.error_title) err.title = body.error_title;
        if (body.error_hint) err.hint = body.error_hint;
        if (body.error_code) err.code = body.error_code;
        if (body.error_technical) err.technical = body.error_technical;
      }
      throw err;
    }
    return body;
  }

  const STATUS_LABELS = {
    received: "Recebido",
    processing: "IA Processando...",
    awaiting_approval: "Aguardando revisão",
    printing: "Imprimindo...",
    printed: "Impresso",
    error: "Erro",
  };

  function formatDateTime(iso) {
    if (!iso) return "";
    const d = new Date(iso);
    return d.toLocaleString("pt-BR", {
      day: "2-digit",
      month: "2-digit",
      hour: "2-digit",
      minute: "2-digit",
      second: "2-digit",
    });
  }

  function formatBytes(bytes) {
    if (!bytes) return "0 B";
    if (bytes < 1024) return `${bytes} B`;
    if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`;
    return `${(bytes / (1024 * 1024)).toFixed(2)} MB`;
  }

  // ---------- Navegação por abas com rotas reais (History API) ----------
  const TAB_TO_ROUTE = {
    queue: "/fila",
    creator: "/criar-layout",
    profiles: "/perfis",
    settings: "/configuracoes",
    about: "/sobre",
  };

  const ROUTE_TO_TAB = {
    "/": "queue",
    "/fila": "queue",
    "/criar-layout": "creator",
    "/perfis": "profiles",
    "/configuracoes": "settings",
    "/sobre": "about",
  };

  const TAB_META = {
    queue: {
      title: "Fila & Preview",
      subtitle: "Acompanhe impressões do ERP em tempo real, revise o cupom térmico e envie para a impressora.",
    },
    creator: {
      title: "Criar Layout (IA)",
      subtitle: "Envie um PDF de exemplo e deixe o Gemini criar o perfil e o molde térmico padronizado.",
    },
    profiles: {
      title: "Perfis de IA",
      subtitle: "Gerencie as instruções e os moldes fixados para cada tipo de relatório do seu ERP.",
    },
    settings: {
      title: "Configurações & Impressoras",
      subtitle: "Configure sua chave do Gemini, a impressora virtual de entrada e a térmica de destino.",
    },
    about: {
      title: "Sobre & Apoiar",
      subtitle: "Créditos do desenvolvedor, contato e apoio ao projeto via Pix.",
    },
  };

  function getTabFromPathname(pathname) {
    const normalized = (pathname || "/").replace(/\/+$/, "") || "/";
    return ROUTE_TO_TAB[normalized] || "queue";
  }

  function activateTab(tabName, { pushHistory = true } = {}) {
    const validTab = TAB_TO_ROUTE[tabName] ? tabName : "queue";
    document.querySelectorAll(".tab").forEach((btn) => {
      const isActive = btn.dataset.tab === validTab;
      btn.classList.toggle("active", isActive);
      btn.setAttribute("aria-selected", String(isActive));
    });
    document.querySelectorAll(".tab-panel").forEach((panel) => {
      panel.classList.toggle("active", panel.id === `panel-${validTab}`);
    });

    const meta = TAB_META[validTab];
    if (meta) {
      document.getElementById("page-title").textContent = meta.title;
      document.getElementById("page-subtitle").textContent = meta.subtitle;
    }

    if (pushHistory) {
      const targetRoute = TAB_TO_ROUTE[validTab];
      if (window.location.pathname !== targetRoute) {
        window.history.pushState({ tab: validTab }, "", targetRoute);
      }
    }
  }

  document.querySelectorAll(".tab").forEach((btn) => {
    btn.addEventListener("click", () => activateTab(btn.dataset.tab));
  });

  window.addEventListener("popstate", () => {
    activateTab(getTabFromPathname(window.location.pathname), { pushHistory: false });
  });

  document.querySelectorAll(".subtab").forEach((btn) => {
    if (btn.dataset.subtab) {
      btn.addEventListener("click", () => {
        const target = btn.dataset.subtab;
        document.querySelectorAll(".subtab[data-subtab]").forEach((b) => b.classList.toggle("active", b === btn));
        document.querySelectorAll(".subtab-content").forEach((c) => c.classList.toggle("active", c.id === `subtab-${target}`));
      });
    } else if (btn.dataset.creatorSubtab) {
      btn.addEventListener("click", () => {
        const target = btn.dataset.creatorSubtab;
        document.querySelectorAll(".subtab[data-creator-subtab]").forEach((b) => b.classList.toggle("active", b === btn));
        document.querySelectorAll(".creator-subtab-content").forEach((c) => c.classList.toggle("active", c.id === `creator-subtab-${target}`));
      });
    } else if (btn.dataset.refSubtab) {
      btn.addEventListener("click", () => {
        const target = btn.dataset.refSubtab;
        document.querySelectorAll(".subtab[data-ref-subtab]").forEach((b) => b.classList.toggle("active", b === btn));
        document.querySelectorAll(".ref-subtab-content").forEach((c) => c.classList.toggle("active", c.id === `ref-subtab-${target}`));
      });
    }
  });

  // ---------- Render Status ----------
  function renderStatus() {
    if (!state.status) return;
    const s = state.status;

    const pillSpooler = document.getElementById("pill-spooler");
    pillSpooler.className = `status-row pill ${s.spooler.running ? "ok" : "err"}`;
    document.getElementById("pill-spooler-text").textContent = s.spooler.running
      ? `Spooler: ${s.spooler.port} ativo`
      : `Spooler parado`;

    const pillVirtual = document.getElementById("pill-virtual");
    pillVirtual.className = `status-row pill ${s.virtual_printer.installed ? "ok" : "warn"}`;
    document.getElementById("pill-virtual-text").textContent = s.virtual_printer.installed
      ? `Virtual: ${s.virtual_printer.name}`
      : `Virtual não instalada`;

    const pillTarget = document.getElementById("pill-target");
    pillTarget.className = `status-row pill ${s.target_printer ? "ok" : "warn"}`;
    const targetText = s.target_printer
      ? `Térmica: ${s.target_printer}`
      : `Sem térmica selecionada`;
    document.getElementById("pill-target-text").textContent = targetText;
    pillTarget.title = targetText;

    const quickAuto = document.getElementById("quick-auto-print");
    quickAuto.checked = Boolean(s.auto_print);
    document.getElementById("quick-auto-print-label").textContent = s.auto_print
      ? "Impressão automática"
      : "Revisar antes";

    const paperChip = document.getElementById("paper-spec-chip");
    if (paperChip) {
      const enc = (state.config && state.config.encoding ? state.config.encoding.toUpperCase() : "CP860");
      paperChip.textContent = `${s.paper_width_mm}mm • ${s.chars_per_line} col • ${enc}`;
    }

    // Badge na aba Configurações
    const cfgVirtualBadge = document.getElementById("cfg-virtual-badge");
    cfgVirtualBadge.className = `status-badge ${s.virtual_printer.installed ? "status-ok" : "status-missing"}`;
    cfgVirtualBadge.textContent = s.virtual_printer.installed
      ? `Instalada (${s.virtual_printer.port})`
      : "Não instalada";

    // Setup Banner
    const missing = [];
    if (!s.gemini_configured) missing.push("informar sua Gemini API Key");
    if (!s.virtual_printer.installed) missing.push("instalar a Impressora Virtual no Windows");
    if (!s.target_printer) missing.push("selecionar sua impressora térmica real");

    const banner = document.getElementById("setup-banner");
    if (missing.length > 0) {
      document.getElementById("setup-banner-text").textContent =
        `Falta configurar: ${missing.join(", ")}.`;
      banner.classList.remove("hidden");
    } else {
      banner.classList.add("hidden");
    }
  }

  document.getElementById("setup-banner-cta").addEventListener("click", () => activateTab("settings"));

  // ---------- Render Perfis ----------
  function populateProfileSelects() {
    if (!state.config) return;
    const profiles = state.config.profiles || [];
    const activeId = state.config.active_profile_id;

    ["upload-profile-select", "reprocess-profile"].forEach((id) => {
      const sel = document.getElementById(id);
      const currentVal = sel.value;
      sel.innerHTML = "";
      profiles.forEach((p) => {
        const opt = document.createElement("option");
        opt.value = p.id;
        opt.textContent = p.name;
        sel.appendChild(opt);
      });
      if (currentVal && profiles.some((p) => p.id === currentVal)) {
        sel.value = currentVal;
      } else if (activeId) {
        sel.value = activeId;
      }
    });
  }

  function renderProfilesTab() {
    if (!state.config) return;
    const profiles = state.config.profiles || [];
    if (!state.selectedProfileId || !profiles.some((p) => p.id === state.selectedProfileId)) {
      state.selectedProfileId = state.config.active_profile_id || (profiles[0] && profiles[0].id) || null;
    }

    const listEl = document.getElementById("profile-list");
    listEl.innerHTML = "";

    profiles.forEach((p) => {
      const isDefault = p.id === state.config.active_profile_id;
      const isSelected = p.id === state.selectedProfileId;
      const card = document.createElement("div");
      card.className = `profile-card ${isSelected ? "selected" : ""}`;
      card.innerHTML = `
        <div>
          <h4></h4>
          <p></p>
          ${p.reference_example ? '<span class="pin-pill">Molde Fixado</span>' : ""}
        </div>
        <button class="btn btn-sm ${isDefault ? "btn-primary" : "btn-ghost"}" type="button">
          ${isDefault ? "Ativo" : "Usar"}
        </button>
      `;
      card.querySelector("h4").textContent = p.name;
      card.querySelector("p").textContent = p.description || "Sem descrição";

      card.addEventListener("click", () => {
        state.selectedProfileId = p.id;
        renderProfilesTab();
      });

      card.querySelector("button").addEventListener("click", async (ev) => {
        ev.stopPropagation();
        state.config.active_profile_id = p.id;
        await saveCurrentConfig("Perfil padrão atualizado!");
        renderProfilesTab();
        populateProfileSelects();
      });

      listEl.appendChild(card);
    });

    const selected = profiles.find((p) => p.id === state.selectedProfileId);
    if (selected) {
      document.getElementById("profile-editor-title").textContent = `Editando: ${selected.name}`;
      document.getElementById("prof-name").value = selected.name;
      document.getElementById("prof-desc").value = selected.description;
      document.getElementById("prof-instructions").value = selected.instructions;
      document.getElementById("btn-delete-profile").disabled = profiles.length <= 1;

      const refBox = document.getElementById("profile-reference-box");
      const refSummary = document.getElementById("profile-reference-summary");
      const unpinBtn = document.getElementById("btn-unpin-profile");
      const viewRefBtn = document.getElementById("btn-toggle-ref-viewer");
      const refViewer = document.getElementById("profile-reference-viewer");
      if (selected.reference_example) {
        const ex = selected.reference_example;
        const metaCount = (ex.metadata || []).length;
        const secNames = (ex.sections || []).map((s) => s.heading || "Seção").join(", ");
        refBox.classList.add("pinned");
        refSummary.textContent = `Molde ativo: Título "${ex.title}" • ${metaCount} campos de cabeçalho • Seções: ${secNames || "nenhuma"}. O Gemini seguirá esta estrutura exata.`;
        unpinBtn.classList.remove("hidden");
        viewRefBtn.classList.remove("hidden");
        refViewer.classList.add("hidden");
        viewRefBtn.textContent = "Visualizar Molde";
        document.getElementById("ref-json-viewer").textContent = JSON.stringify(ex, null, 2);
      } else {
        refBox.classList.remove("pinned");
        refSummary.textContent = 'Nenhum layout fixado. Abra uma impressão aprovada na aba "Fila & Preview" e clique em "Fixar Padrão".';
        unpinBtn.classList.add("hidden");
        viewRefBtn.classList.add("hidden");
        refViewer.classList.add("hidden");
      }
    }
  }

  document.getElementById("btn-toggle-ref-viewer").addEventListener("click", async () => {
    const prof = state.config && state.config.profiles.find((p) => p.id === state.selectedProfileId);
    if (!prof || !prof.reference_example) return;
    const viewer = document.getElementById("profile-reference-viewer");
    const btn = document.getElementById("btn-toggle-ref-viewer");
    const willShow = viewer.classList.contains("hidden");
    if (!willShow) {
      viewer.classList.add("hidden");
      btn.textContent = "Visualizar Molde";
      return;
    }
    viewer.classList.remove("hidden");
    btn.textContent = "Ocultar Molde";
    const pre = document.getElementById("ref-thermal-pre");
    pre.textContent = "Carregando preview do molde...";
    try {
      const res = await api("/api/preview/render", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ receipt: prof.reference_example }),
      });
      pre.textContent = res.preview_text || "";
    } catch (err) {
      pre.textContent = "Não foi possível renderizar o preview: " + err.message;
    }
  });

  document.getElementById("btn-unpin-profile").addEventListener("click", async () => {
    const prof = state.config.profiles.find((p) => p.id === state.selectedProfileId);
    if (!prof || !prof.reference_example) return;
    const confirmed = await openModalConfirm({
      title: "Remover layout fixado",
      message: `Remover o molde obrigatório do perfil "${prof.name}"? A IA voltará a montar o layout apenas pelas instruções de texto.`,
      confirmLabel: "Remover Molde",
      danger: true,
    });
    if (!confirmed) return;
    try {
      const res = await api(`/api/profiles/${prof.id}/reference`, { method: "DELETE" });
      state.config = res.config;
      renderProfilesTab();
      showToast("Molde removido do perfil.", "info");
    } catch (err) {
      showToast(err.message, "error");
    }
  });

  document.getElementById("btn-new-profile").addEventListener("click", async () => {
    const newId = `perfil_${Date.now().toString(36)}`;
    state.config.profiles.push({
      id: newId,
      name: "Novo Perfil Customizado",
      description: "Regras específicas para um relatório do ERP",
      instructions:
        "Converta este relatório A4 para cupom térmico:\n- Destaque o título e número do documento.\n- Preserve todos os números e valores exatos.\n- Remova cabeçalhos repetitivos do A4.",
    });
    state.selectedProfileId = newId;
    await saveCurrentConfig("Novo perfil criado.");
    renderProfilesTab();
    populateProfileSelects();
  });

  document.getElementById("btn-save-profile").addEventListener("click", async () => {
    const prof = state.config.profiles.find((p) => p.id === state.selectedProfileId);
    if (!prof) return;
    const name = document.getElementById("prof-name").value.trim();
    const instructions = document.getElementById("prof-instructions").value.trim();
    if (!name || !instructions) {
      showToast("Informe o nome e as instruções do perfil.", "warning");
      return;
    }
    prof.name = name;
    prof.description = document.getElementById("prof-desc").value.trim();
    prof.instructions = instructions;
    await saveCurrentConfig("Perfil salvo com sucesso!");
    renderProfilesTab();
    populateProfileSelects();
  });

  document.getElementById("btn-delete-profile").addEventListener("click", async () => {
    if (state.config.profiles.length <= 1) return;
    const prof = state.config.profiles.find((p) => p.id === state.selectedProfileId);
    if (!prof) return;
    const confirmed = await openModalConfirm({
      title: "Excluir perfil de IA",
      message: `Deseja excluir o perfil "${prof.name}"?`,
      confirmLabel: "Excluir",
      danger: true,
    });
    if (!confirmed) return;

    state.config.profiles = state.config.profiles.filter((p) => p.id !== prof.id);
    if (state.config.active_profile_id === prof.id) {
      state.config.active_profile_id = state.config.profiles[0].id;
    }
    state.selectedProfileId = state.config.profiles[0].id;
    await saveCurrentConfig("Perfil excluído.");
    renderProfilesTab();
    populateProfileSelects();
  });

  // ---------- Render Configurações ----------
  function renderSettingsForm() {
    if (!state.config) return;
    const c = state.config;
    document.getElementById("cfg-api-key").value = c.gemini_api_key || "";
    document.getElementById("cfg-model").value = c.gemini_model || "gemini-flash-latest";
    document.getElementById("cfg-virtual-name").value = c.virtual_printer_name || "Impressora IA";
    document.getElementById("cfg-listen-port").value = c.listen_port || 9100;
    document.getElementById("cfg-paper-width").value = String(c.paper_width_mm || 80);
    document.getElementById("cfg-chars-line").value = c.chars_per_line || 48;
    document.getElementById("cfg-encoding").value = c.encoding || "cp860";
    document.getElementById("cfg-feed-lines").value = c.feed_lines || 4;
    document.getElementById("cfg-auto-cut").checked = Boolean(c.auto_cut);
    document.getElementById("cfg-auto-print").checked = Boolean(c.auto_print);
    document.getElementById("cfg-cash-drawer").checked = Boolean(c.open_cash_drawer);
    document.getElementById("cfg-tray-notifications").checked = c.tray_notifications !== false;

    renderPrinterSelect();
  }

  function renderPrinterSelect() {
    const sel = document.getElementById("cfg-target-printer");
    sel.innerHTML = "";

    const emptyOpt = document.createElement("option");
    emptyOpt.value = "";
    emptyOpt.textContent = "-- Selecione a impressora térmica real --";
    sel.appendChild(emptyOpt);

    state.printers.forEach((p) => {
      if (p.is_virtual) return; // Evita loop infinito de imprimir na propria impressora virtual!
      const opt = document.createElement("option");
      opt.value = p.name;
      opt.textContent = `${p.name} (${p.port})`;
      sel.appendChild(opt);
    });

    if (state.config && state.config.target_printer) {
      sel.value = state.config.target_printer;
    }
  }

  document.getElementById("cfg-paper-width").addEventListener("change", (ev) => {
    const mm = Number(ev.target.value);
    document.getElementById("cfg-chars-line").value = mm === 58 ? 32 : 48;
  });

  document.getElementById("btn-toggle-key").addEventListener("click", (ev) => {
    const input = document.getElementById("cfg-api-key");
    const isPassword = input.type === "password";
    input.type = isPassword ? "text" : "password";
    ev.target.textContent = isPassword ? "Ocultar" : "Mostrar";
  });

  async function saveCurrentConfig(successMsg = "Configurações salvas!") {
    const saved = await api("/api/config", {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(state.config),
    });
    state.config = saved;
    await loadStatus();
    if (successMsg) showToast(successMsg, "success");
  }

  document.getElementById("btn-save-settings").addEventListener("click", async () => {
    try {
      state.config.gemini_api_key = document.getElementById("cfg-api-key").value.trim();
      state.config.gemini_model = document.getElementById("cfg-model").value.trim() || "gemini-flash-latest";
      state.config.virtual_printer_name = document.getElementById("cfg-virtual-name").value.trim() || "Impressora IA";
      state.config.listen_port = Number(document.getElementById("cfg-listen-port").value) || 9100;
      state.config.target_printer = document.getElementById("cfg-target-printer").value;
      state.config.paper_width_mm = Number(document.getElementById("cfg-paper-width").value) === 58 ? 58 : 80;
      state.config.chars_per_line = Number(document.getElementById("cfg-chars-line").value) || 48;
      state.config.encoding = document.getElementById("cfg-encoding").value;
      state.config.feed_lines = Number(document.getElementById("cfg-feed-lines").value) || 4;
      state.config.auto_cut = document.getElementById("cfg-auto-cut").checked;
      state.config.auto_print = document.getElementById("cfg-auto-print").checked;
      state.config.open_cash_drawer = document.getElementById("cfg-cash-drawer").checked;
      state.config.tray_notifications = document.getElementById("cfg-tray-notifications").checked;

      await saveCurrentConfig("Configurações salvas com sucesso!");
      await loadJobs();
    } catch (err) {
      showToast(`Erro ao salvar: ${err.message}`, "error");
    }
  });

  document.getElementById("quick-auto-print").addEventListener("change", async (ev) => {
    if (!state.config) return;
    state.config.auto_print = ev.target.checked;
    document.getElementById("cfg-auto-print").checked = ev.target.checked;
    try {
      await saveCurrentConfig(
        ev.target.checked
          ? "Modo automático ativado: novas impressões irão direto para a térmica."
          : "Modo revisão ativado: você poderá aprovar antes de imprimir."
      );
    } catch (err) {
      showToast(err.message, "error");
    }
  });

  function populateGeminiModelsDatalist(models) {
    if (!Array.isArray(models) || models.length === 0) return;
    const dl = document.getElementById("gemini-models");
    dl.innerHTML = "";
    models.forEach((m) => {
      const opt = document.createElement("option");
      opt.value = m.id;
      opt.textContent = m.display_name && m.display_name !== m.id ? `${m.id} (${m.display_name})` : m.id;
      dl.appendChild(opt);
    });
  }

  async function fetchGeminiModels(apiKey, { silent = false } = {}) {
    const key = (apiKey || "").trim();
    if (!key) {
      if (!silent) showToast("Informe sua Gemini API Key primeiro para buscar os modelos disponíveis.", "warning");
      return [];
    }
    const res = await api("/api/gemini-models", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ api_key: key }),
    });
    const list = res.models || [];
    populateGeminiModelsDatalist(list);
    if (!silent) {
      showToast(`${list.length} modelos disponíveis carregados para sua chave! Clique no campo Modelo para escolher.`, "success", 5000);
    }
    return list;
  }

  document.getElementById("btn-load-models").addEventListener("click", async (ev) => {
    const btn = ev.currentTarget;
    const apiKey = document.getElementById("cfg-api-key").value.trim();
    btn.disabled = true;
    btn.textContent = "Buscando...";
    try {
      const list = await fetchGeminiModels(apiKey, { silent: false });
      const modelInput = document.getElementById("cfg-model");
      if (list.length > 0 && !list.some((m) => m.id === modelInput.value.trim())) {
        modelInput.value = list[0].id;
        showToast(`Modelo ajustado para "${list[0].id}" (disponível nesta chave).`, "info", 5000);
      }
    } catch (err) {
      showApiError(err, "Erro ao buscar modelos do Gemini");
    } finally {
      btn.disabled = false;
      btn.textContent = "Buscar Modelos";
    }
  });

  // ---------- Testes e Impressora Virtual ----------
  document.getElementById("btn-test-gemini").addEventListener("click", async (ev) => {
    const btn = ev.currentTarget;
    const apiKey = document.getElementById("cfg-api-key").value.trim();
    const model = document.getElementById("cfg-model").value.trim() || "gemini-flash-latest";
    btn.disabled = true;
    btn.textContent = "Testando...";
    try {
      const res = await api("/api/test-gemini", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ api_key: apiKey, model }),
      });
      if (res.available_models && res.available_models.length > 0) {
        populateGeminiModelsDatalist(res.available_models);
      }
      if (res.switched_from) {
        document.getElementById("cfg-model").value = res.model;
        showToast(
          `Modelo "${res.switched_from}" indisponível para esta chave. Trocado automaticamente para "${res.model}" (${res.latency_ms}ms) — clique em Salvar Configurações!`,
          "warning",
          8000
        );
      } else {
        showToast(`Gemini conectado! Modelo ${res.model} respondeu em ${res.latency_ms}ms.`, "success");
      }
    } catch (err) {
      showApiError(err, "Falha na conexão com o Gemini");
    } finally {
      btn.disabled = false;
      btn.textContent = "Testar Conexão";
    }
  });

  document.getElementById("btn-test-print").addEventListener("click", async (ev) => {
    const btn = ev.currentTarget;
    const target = document.getElementById("cfg-target-printer").value;
    btn.disabled = true;
    try {
      const res = await api("/api/test-print", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ target_printer: target }),
      });
      showToast(`Teste enviado para "${res.printer}" (${res.bytes_sent} bytes ESC/POS).`, "success");
    } catch (err) {
      showApiError(err, "Erro no teste de impressão");
    } finally {
      btn.disabled = false;
    }
  });

  document.getElementById("btn-install-virtual").addEventListener("click", async () => {
    try {
      // Salva nome e porta antes de instalar
      state.config.virtual_printer_name = document.getElementById("cfg-virtual-name").value.trim() || "Impressora IA";
      state.config.listen_port = Number(document.getElementById("cfg-listen-port").value) || 9100;
      await saveCurrentConfig(null);

      const res = await api("/api/virtual-printer/install", { method: "POST" });
      showToast(res.message, "info", 6000);
      setTimeout(async () => {
        await loadPrinters();
        await loadStatus();
      }, 3500);
    } catch (err) {
      showToast(err.message, "error", 6000);
    }
  });

  document.getElementById("btn-uninstall-virtual").addEventListener("click", async () => {
    const confirmed = await openModalConfirm({
      title: "Remover Impressora Virtual",
      message: `Deseja remover "${state.config.virtual_printer_name}" do Windows?`,
      confirmLabel: "Remover",
      danger: true,
    });
    if (!confirmed) return;

    try {
      const res = await api("/api/virtual-printer/uninstall", { method: "POST" });
      showToast(res.message, "info", 5000);
      setTimeout(async () => {
        await loadPrinters();
        await loadStatus();
      }, 3000);
    } catch (err) {
      showToast(err.message, "error");
    }
  });

  async function refreshPrintersAction() {
    await loadPrinters();
    await loadStatus();
    showToast("Lista de impressoras atualizada.", "info", 2200);
  }
  document.getElementById("btn-refresh-printers").addEventListener("click", refreshPrintersAction);
  document.getElementById("btn-refresh-printers-top").addEventListener("click", refreshPrintersAction);

  // ---------- Jobs & Preview ----------
  function renderJobList() {
    const listEl = document.getElementById("job-list");
    document.getElementById("tab-queue-count").textContent = String(state.jobs.length);

    if (state.jobs.length === 0) {
      listEl.innerHTML = `
        <div class="empty-state">
          <p>Nenhuma impressão recebida ainda.</p>
          <small>Envie um arquivo de teste acima ou mande imprimir do ERP selecionando a impressora virtual.</small>
        </div>
      `;
      state.selectedJobId = null;
      renderJobDetail();
      return;
    }

    if (!state.selectedJobId || !state.jobs.some((j) => j.id === state.selectedJobId)) {
      state.selectedJobId = state.jobs[0].id;
    }

    listEl.innerHTML = "";
    state.jobs.forEach((job) => {
      const el = document.createElement("div");
      el.className = `job-item ${job.id === state.selectedJobId ? "selected" : ""}`;
      const title = (job.receipt && job.receipt.title) || job.original_filename;
      const sourceLabel = job.source === "virtual_printer" ? "ERP / Virtual" : "Upload Teste";
      el.innerHTML = `
        <div class="job-item-top">
          <span class="job-item-title"></span>
          <span class="status-badge status-${job.status}"></span>
        </div>
        <div class="job-item-sub">
          <span>${sourceLabel} • ${formatBytes(job.raw_size_bytes)}</span>
          <span>${formatDateTime(job.created_at)}</span>
        </div>
      `;
      el.querySelector(".job-item-title").textContent = title;
      el.querySelector(".status-badge").textContent = STATUS_LABELS[job.status] || job.status;
      el.addEventListener("click", () => {
        state.selectedJobId = job.id;
        renderJobList();
        renderJobDetail();
      });
      listEl.appendChild(el);
    });

    renderJobDetail();
  }

  function renderJobDetail() {
    const job = state.jobs.find((j) => j.id === state.selectedJobId);
    const emptyEl = document.getElementById("empty-preview");
    const detailEl = document.getElementById("job-detail");

    if (!job) {
      emptyEl.classList.remove("hidden");
      detailEl.classList.add("hidden");
      return;
    }

    emptyEl.classList.add("hidden");
    detailEl.classList.remove("hidden");

    document.getElementById("detail-title").textContent =
      (job.receipt && job.receipt.title) || job.original_filename;

    const statusBadge = document.getElementById("detail-status");
    statusBadge.className = `status-badge status-${job.status}`;
    statusBadge.textContent = STATUS_LABELS[job.status] || job.status;

    const metaParts = [
      `Arquivo: ${job.original_filename}`,
      `Perfil: ${job.profile_name || job.profile_id}`,
      job.model_used ? `Modelo: ${job.model_used}` : null,
      job.duration_ms ? `IA: ${(job.duration_ms / 1000).toFixed(2)}s` : null,
      job.printed_at ? `Impresso em ${formatDateTime(job.printed_at)}` : null,
    ].filter(Boolean);
    document.getElementById("detail-meta").textContent = metaParts.join("  •  ");

    document.getElementById("btn-open-original").href = `/api/jobs/${job.id}/original`;
    document.getElementById("btn-pin-template").disabled = !job.receipt || job.status === "processing";
    document.getElementById("btn-print-job").disabled = !job.receipt || job.status === "processing" || job.status === "printing";
    const printLbl = document.getElementById("btn-print-job-label");
    if (printLbl) {
      printLbl.textContent = job.status === "printed" ? "Reimprimir na Térmica" : "Imprimir na Térmica";
    }

    const errEl = document.getElementById("detail-error");
    if (job.error_message) {
      renderJobErrorBox(errEl, job);
      errEl.classList.remove("hidden");
    } else {
      errEl.innerHTML = "";
      errEl.classList.add("hidden");
    }

    const warnEl = document.getElementById("detail-warnings");
    if (job.warnings && job.warnings.length > 0) {
      warnEl.textContent = job.warnings.join(" | ");
      warnEl.classList.remove("hidden");
    } else {
      warnEl.classList.add("hidden");
    }

    const notesEl = document.getElementById("detail-ai-notes");
    if (job.receipt && job.receipt.ai_notes) {
      notesEl.textContent = `Notas da IA: ${job.receipt.ai_notes}`;
      notesEl.classList.remove("hidden");
    } else {
      notesEl.classList.add("hidden");
    }

    const pre = document.getElementById("thermal-preview-pre");
    if (job.status === "processing") {
      pre.textContent = "Aguardando Gemini analisar o relatório A4 e montar o cupom térmico...";
    } else if (job.preview_text) {
      pre.textContent = job.preview_text;
    } else {
      pre.textContent = "Nenhum preview disponível para esta impressão.";
    }

    document.getElementById("json-viewer").textContent = job.receipt
      ? JSON.stringify(job.receipt, null, 2)
      : "{}";
  }

  function renderJobErrorBox(container, job) {
    container.innerHTML = "";

    const top = document.createElement("div");
    top.className = "error-box-top";

    const titleGroup = document.createElement("div");
    titleGroup.className = "error-box-title-group";
    titleGroup.innerHTML = `
      <svg class="icon icon-sm" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
        <circle cx="12" cy="12" r="10"></circle>
        <line x1="12" y1="8" x2="12" y2="12"></line>
        <line x1="12" y1="16" x2="12.01" y2="16"></line>
      </svg>
    `;
    const titleEl = document.createElement("span");
    titleEl.className = "error-box-title";
    titleEl.textContent = job.error_title || "Erro ao processar impressão";
    titleGroup.appendChild(titleEl);

    if (job.error_code) {
      const codeEl = document.createElement("span");
      codeEl.className = "error-box-code";
      codeEl.textContent = job.error_code;
      titleGroup.appendChild(codeEl);
    }

    const actions = document.createElement("div");
    actions.className = "error-box-actions";
    const retryBtn = document.createElement("button");
    retryBtn.type = "button";
    retryBtn.className = "btn btn-sm btn-secondary";
    const isPrintError = Boolean(job.receipt && job.error_code && job.error_code.startsWith("PRINTER_"));
    retryBtn.textContent = isPrintError ? "Tentar Imprimir Novamente" : "Tentar Novamente";
    retryBtn.addEventListener("click", async () => {
      retryBtn.disabled = true;
      if (isPrintError) {
        try {
          await api(`/api/jobs/${job.id}/print`, {
            method: "POST",
            headers: { "Content-Type": "application/json" },
            body: JSON.stringify({}),
          });
          showToast("Cupom enviado para a impressora térmica!", "success");
        } catch (err) {
          showApiError(err, "Falha ao imprimir");
        } finally {
          retryBtn.disabled = false;
        }
      } else {
        showToast("Tentando processar novamente no Gemini...", "info", 2800);
        try {
          const updated = await api(`/api/jobs/${job.id}/reprocess`, {
            method: "POST",
            headers: { "Content-Type": "application/json" },
            body: JSON.stringify({ profile_id: job.profile_id || null }),
          });
          if (updated && updated.status === "error") {
            notifyJobErrorToast(updated);
          } else {
            showToast("Documento processado com sucesso!", "success");
          }
        } catch (err) {
          showApiError(err, "Erro ao reprocessar");
        } finally {
          retryBtn.disabled = false;
        }
      }
    });
    actions.appendChild(retryBtn);

    if (job.error_code === "API_KEY_MISSING" || job.error_code === "API_KEY_INVALID" || job.error_code === "GEMINI_MODEL_UNAVAILABLE" || job.error_code === "PRINTER_NOT_SELECTED" || job.error_code === "PRINTER_NOT_FOUND") {
      const cfgBtn = document.createElement("button");
      cfgBtn.type = "button";
      cfgBtn.className = "btn btn-sm btn-ghost";
      cfgBtn.textContent = "Abrir Configurações";
      cfgBtn.addEventListener("click", () => activateTab("settings"));
      actions.appendChild(cfgBtn);
    }

    top.appendChild(titleGroup);
    top.appendChild(actions);
    container.appendChild(top);

    const msgEl = document.createElement("p");
    msgEl.className = "error-box-msg";
    msgEl.textContent = job.error_message;
    container.appendChild(msgEl);

    if (job.error_hint) {
      const hintEl = document.createElement("p");
      hintEl.className = "error-box-hint";
      hintEl.textContent = job.error_hint;
      container.appendChild(hintEl);
    }

    if (job.error_technical && job.error_technical !== job.error_message) {
      const details = document.createElement("details");
      details.className = "error-tech-details";
      const summary = document.createElement("summary");
      summary.textContent = "Ver detalhes técnicos";
      const pre = document.createElement("pre");
      pre.className = "error-tech-pre";
      pre.textContent = job.error_technical;
      details.appendChild(summary);
      details.appendChild(pre);
      container.appendChild(details);
    }
  }

  // Ações do job selecionado
  document.getElementById("btn-pin-template").addEventListener("click", async () => {
    const job = state.jobs.find((j) => j.id === state.selectedJobId);
    if (!job || !job.receipt) return;
    const profileId = job.profile_id || (state.config && state.config.active_profile_id);
    const profile = state.config && state.config.profiles.find((p) => p.id === profileId);
    const profileName = profile ? profile.name : profileId;

    const confirmed = await openModalConfirm({
      title: "Fixar layout como padrão",
      message: `Deseja fixar exatamente o layout desta impressão ("${job.receipt.title}") como molde obrigatório do perfil "${profileName}"? Todas as próximas impressões seguirão esta mesma estrutura.`,
      confirmLabel: "Fixar Padrão",
      danger: false,
    });
    if (!confirmed) return;

    try {
      const res = await api(`/api/jobs/${job.id}/pin-template`, {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ profile_id: profileId }),
      });
      state.config = res.config;
      renderProfilesTab();
      showToast(`Layout fixado como padrão do perfil "${res.profile_name}"!`, "success", 5000);
    } catch (err) {
      showToast(err.message, "error", 6000);
    }
  });

  document.getElementById("btn-print-job").addEventListener("click", async () => {
    if (!state.selectedJobId) return;
    try {
      await api(`/api/jobs/${state.selectedJobId}/print`, {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({}),
      });
      showToast("Cupom enviado para a impressora térmica!", "success");
    } catch (err) {
      showApiError(err, "Falha ao imprimir na térmica");
    }
  });

  document.getElementById("btn-reprocess-toggle").addEventListener("click", () => {
    const box = document.getElementById("reprocess-box");
    box.classList.toggle("hidden");
  });

  document.getElementById("btn-run-reprocess").addEventListener("click", async () => {
    if (!state.selectedJobId) return;
    const profileId = document.getElementById("reprocess-profile").value;
    const custom = document.getElementById("reprocess-custom").value.trim();
    document.getElementById("reprocess-box").classList.add("hidden");
    showToast("Reprocessando documento no Gemini...", "info", 2500);
    try {
      const updated = await api(`/api/jobs/${state.selectedJobId}/reprocess`, {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({
          profile_id: profileId,
          custom_instructions: custom || null,
        }),
      });
      if (updated && updated.status === "error") {
        notifyJobErrorToast(updated);
      } else {
        showToast("Reprocessamento concluído!", "success");
      }
    } catch (err) {
      showApiError(err, "Erro ao reprocessar");
    }
  });

  document.getElementById("btn-delete-job").addEventListener("click", async () => {
    if (!state.selectedJobId) return;
    const confirmed = await openModalConfirm({
      title: "Excluir impressão",
      message: "Deseja remover esta impressão e o arquivo original do histórico?",
      confirmLabel: "Excluir",
      danger: true,
    });
    if (!confirmed) return;
    try {
      await api(`/api/jobs/${state.selectedJobId}`, { method: "DELETE" });
      showToast("Impressão removida.", "info");
    } catch (err) {
      showToast(err.message, "error");
    }
  });

  document.getElementById("btn-clear-jobs").addEventListener("click", async () => {
    if (state.jobs.length === 0) return;
    const confirmed = await openModalConfirm({
      title: "Limpar todo o histórico",
      message: `Deseja remover todas as ${state.jobs.length} impressões salvas?`,
      confirmLabel: "Limpar tudo",
      danger: true,
    });
    if (!confirmed) return;
    try {
      await api("/api/jobs", { method: "DELETE" });
      state.jobs = [];
      state.selectedJobId = null;
      renderJobList();
      showToast("Histórico limpo.", "info");
    } catch (err) {
      showToast(err.message, "error");
    }
  });

  // ---------- Upload / Drag & Drop ----------
  const dropzone = document.getElementById("dropzone");
  const fileInput = document.getElementById("file-input");

  document.getElementById("btn-choose-file").addEventListener("click", () => fileInput.click());

  async function uploadFile(file) {
    if (!file) return;
    const form = new FormData();
    form.append("file", file);
    form.append("profile_id", document.getElementById("upload-profile-select").value || "");
    form.append("auto_print", "false");

    showToast(`Enviando "${file.name}" para o Gemini...`, "info", 3000);
    try {
      const job = await api("/api/jobs/upload", { method: "POST", body: form });
      state.selectedJobId = job.id;
      upsertJob(job);
      if (job.status === "error") {
        notifyJobErrorToast(job);
      } else {
        showToast("Cupom térmico gerado! Confira o preview ao lado.", "success");
      }
    } catch (err) {
      showApiError(err, "Erro no upload");
    } finally {
      fileInput.value = "";
    }
  }

  fileInput.addEventListener("change", (ev) => {
    if (ev.target.files && ev.target.files[0]) {
      uploadFile(ev.target.files[0]);
    }
  });

  ["dragenter", "dragover"].forEach((evt) => {
    dropzone.addEventListener(evt, (ev) => {
      ev.preventDefault();
      dropzone.classList.add("dragover");
    });
  });

  ["dragleave", "drop"].forEach((evt) => {
    dropzone.addEventListener(evt, (ev) => {
      ev.preventDefault();
      dropzone.classList.remove("dragover");
    });
  });

  dropzone.addEventListener("drop", (ev) => {
    const file = ev.dataTransfer && ev.dataTransfer.files && ev.dataTransfer.files[0];
    if (file) uploadFile(file);
  });

  // ---------- Criador Automático de Layout (IA) com Chat de Refinamento ----------
  const creatorDropzone = document.getElementById("creator-dropzone");
  const creatorFileInput = document.getElementById("creator-file-input");
  const creatorFileLabel = document.getElementById("creator-file-label");
  const btnCreatorGenerate = document.getElementById("btn-creator-generate");
  const btnCreatorRefine = document.getElementById("btn-creator-refine");
  const btnCreatorUndo = document.getElementById("btn-creator-undo");
  const creatorRefineInput = document.getElementById("creator-refine-input");

  function renderCreatorDraftView(draft, previewText, warnings, durationMs, filenameLabel) {
    state.creatorDraft = draft;
    state.creatorPreview = previewText || "";
    state.creatorWarnings = warnings || [];

    document.getElementById("creator-prof-name").value = draft.name || "";
    document.getElementById("creator-prof-desc").value = draft.description || "";
    document.getElementById("creator-prof-instructions").value = draft.instructions || "";
    if (durationMs != null) {
      document.getElementById("creator-duration-pill").textContent = `Atualizado em ${(durationMs / 1000).toFixed(2)}s`;
    }
    document.getElementById("creator-result-form").classList.remove("hidden");

    document.getElementById("creator-empty-preview").classList.add("hidden");
    document.getElementById("creator-preview-content").classList.remove("hidden");
    document.getElementById("creator-preview-title").textContent = draft.name || "Novo Layout";
    document.getElementById("creator-preview-meta").textContent =
      `Modelo base: ${filenameLabel || state.creatorFilename || "modelo"} • Molde fixado automaticamente ao salvar`;

    const warnEl = document.getElementById("creator-warnings");
    if (state.creatorWarnings.length > 0) {
      warnEl.textContent = state.creatorWarnings.join(" | ");
      warnEl.classList.remove("hidden");
    } else {
      warnEl.classList.add("hidden");
    }

    document.getElementById("creator-thermal-pre").textContent = state.creatorPreview;
    document.getElementById("creator-json-viewer").textContent = JSON.stringify(draft.reference_example, null, 2);

    const versionNum = state.creatorUndoStack.length + 1;
    document.getElementById("creator-iteration-badge").textContent = `Versão ${versionNum}`;
    btnCreatorUndo.disabled = state.creatorUndoStack.length === 0;
  }

  function renderCreatorChat() {
    const logEl = document.getElementById("creator-chat-log");
    logEl.innerHTML = "";
    state.creatorChat.forEach((msg) => {
      const bubble = document.createElement("div");
      bubble.className = `chat-bubble ${msg.role === "user" ? "user" : "assistant"}`;
      const meta = document.createElement("span");
      meta.className = "chat-bubble-meta";
      meta.textContent = msg.role === "user" ? "Você" : "Gemini";
      const body = document.createElement("div");
      body.textContent = msg.text;
      bubble.appendChild(meta);
      bubble.appendChild(body);
      logEl.appendChild(bubble);
    });
    logEl.scrollTop = logEl.scrollHeight;
  }

  function setCreatorFile(file) {
    if (!file) return;
    state.creatorFile = file;
    state.creatorFilename = file.name;
    creatorDropzone.classList.add("has-file");
    creatorFileLabel.textContent = `Arquivo selecionado: ${file.name} (${formatBytes(file.size)})`;
    btnCreatorGenerate.disabled = false;
  }

  document.getElementById("btn-creator-choose").addEventListener("click", () => creatorFileInput.click());

  creatorFileInput.addEventListener("change", (ev) => {
    if (ev.target.files && ev.target.files[0]) {
      setCreatorFile(ev.target.files[0]);
    }
  });

  ["dragenter", "dragover"].forEach((evt) => {
    creatorDropzone.addEventListener(evt, (ev) => {
      ev.preventDefault();
      creatorDropzone.classList.add("dragover");
    });
  });

  ["dragleave", "drop"].forEach((evt) => {
    creatorDropzone.addEventListener(evt, (ev) => {
      ev.preventDefault();
      creatorDropzone.classList.remove("dragover");
    });
  });

  creatorDropzone.addEventListener("drop", (ev) => {
    const file = ev.dataTransfer && ev.dataTransfer.files && ev.dataTransfer.files[0];
    if (file) setCreatorFile(file);
  });

  btnCreatorGenerate.addEventListener("click", async () => {
    if (!state.creatorFile) {
      showToast("Selecione um arquivo modelo primeiro.", "warning");
      return;
    }
    const goal = document.getElementById("creator-goal").value.trim();
    const form = new FormData();
    form.append("file", state.creatorFile);
    form.append("user_goal", goal);

    const btnLabel = document.getElementById("btn-creator-generate-label");
    btnCreatorGenerate.disabled = true;
    if (btnLabel) btnLabel.textContent = "Gemini analisando e criando layout...";
    showToast("Analisando documento no Gemini para criar o perfil e molde...", "info", 3500);

    try {
      const res = await api("/api/profiles/generate-from-file", { method: "POST", body: form });
      state.creatorFilename = res.filename || state.creatorFilename;
      state.creatorUndoStack = [];
      state.creatorChat = [];
      if (goal) {
        state.creatorChat.push({ role: "user", text: goal });
      }
      state.creatorChat.push({
        role: "assistant",
        text: `Layout inicial "${res.draft.name}" criado. Agora você pode pedir ajustes pontuais abaixo!`,
      });
      renderCreatorDraftView(res.draft, res.preview_text, res.warnings, res.duration_ms, state.creatorFilename);
      renderCreatorChat();
      creatorRefineInput.value = "";
      creatorRefineInput.focus();

      showToast("Layout inicial gerado! Use o chat abaixo para refinar ou salve quando estiver perfeito.", "success", 5000);
    } catch (err) {
      showApiError(err, "Erro ao criar layout");
    } finally {
      btnCreatorGenerate.disabled = false;
      if (btnLabel) btnLabel.textContent = "Recomeçar do Zero";
    }
  });

  async function runCreatorRefine() {
    if (!state.creatorDraft) return;
    const feedback = creatorRefineInput.value.trim();
    if (!feedback) {
      showToast("Digite qual ajuste deseja aplicar ao layout.", "warning");
      creatorRefineInput.focus();
      return;
    }

    // Sincroniza eventuais edicoes manuais nos campos antes de mandar para a IA
    const currentSnapshot = {
      name: document.getElementById("creator-prof-name").value.trim() || state.creatorDraft.name,
      description: document.getElementById("creator-prof-desc").value.trim(),
      instructions: document.getElementById("creator-prof-instructions").value.trim() || state.creatorDraft.instructions,
      reference_example: state.creatorDraft.reference_example,
    };

    const prevUndoItem = {
      draft: JSON.parse(JSON.stringify(currentSnapshot)),
      preview: state.creatorPreview,
      warnings: [...state.creatorWarnings],
      chatLength: state.creatorChat.length,
    };

    const form = new FormData();
    form.append("current_draft_json", JSON.stringify(currentSnapshot));
    form.append("feedback", feedback);
    form.append("history_json", JSON.stringify(state.creatorChat));
    if (state.creatorFile) {
      form.append("file", state.creatorFile);
    }

    const refineLbl = document.getElementById("btn-creator-refine-label");
    btnCreatorRefine.disabled = true;
    creatorRefineInput.disabled = true;
    if (refineLbl) refineLbl.textContent = "Ajustando...";

    // Mostra imediatamente a mensagem do usuario na conversa
    state.creatorChat.push({ role: "user", text: feedback });
    renderCreatorChat();
    creatorRefineInput.value = "";

    try {
      const res = await api("/api/profiles/refine-draft", { method: "POST", body: form });
      state.creatorUndoStack.push(prevUndoItem);
      state.creatorChat.push({
        role: "assistant",
        text: res.change_summary || "Ajuste aplicado ao layout e às instruções.",
      });
      renderCreatorDraftView(res.draft, res.preview_text, res.warnings, res.duration_ms, state.creatorFilename);
      renderCreatorChat();
      showToast("Ajuste aplicado! Confira o preview atualizado ao lado.", "success", 3800);
    } catch (err) {
      // Remove a mensagem otimista em caso de erro e devolve o texto ao input
      state.creatorChat.pop();
      renderCreatorChat();
      creatorRefineInput.value = feedback;
      showApiError(err, "Erro ao refinar layout");
    } finally {
      btnCreatorRefine.disabled = false;
      creatorRefineInput.disabled = false;
      if (refineLbl) refineLbl.textContent = "Ajustar";
      creatorRefineInput.focus();
    }
  }

  btnCreatorRefine.addEventListener("click", runCreatorRefine);
  creatorRefineInput.addEventListener("keydown", (ev) => {
    if (ev.key === "Enter" && !ev.shiftKey) {
      ev.preventDefault();
      runCreatorRefine();
    }
  });

  btnCreatorUndo.addEventListener("click", () => {
    if (state.creatorUndoStack.length === 0) return;
    const prev = state.creatorUndoStack.pop();
    state.creatorChat = state.creatorChat.slice(0, prev.chatLength);
    renderCreatorDraftView(prev.draft, prev.preview, prev.warnings, null, state.creatorFilename);
    renderCreatorChat();
    showToast("Voltou para a versão anterior do rascunho.", "info", 2800);
  });

  document.getElementById("btn-creator-print-draft").addEventListener("click", async (ev) => {
    if (!state.creatorDraft || !state.creatorDraft.reference_example) return;
    const btn = ev.currentTarget;
    btn.disabled = true;
    try {
      const res = await api("/api/preview/print-draft", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ receipt: state.creatorDraft.reference_example }),
      });
      showToast(`Teste do layout enviado para "${res.printer}" (${res.bytes_sent} bytes)!`, "success");
    } catch (err) {
      showApiError(err, "Erro ao imprimir rascunho");
    } finally {
      btn.disabled = false;
    }
  });

  async function saveGeneratedProfile(activate) {
    if (!state.creatorDraft || !state.creatorDraft.reference_example) return;
    const name = document.getElementById("creator-prof-name").value.trim();
    const description = document.getElementById("creator-prof-desc").value.trim();
    const instructions = document.getElementById("creator-prof-instructions").value.trim();
    if (!name || !instructions) {
      showToast("Informe o nome e as instruções do perfil.", "warning");
      return;
    }

    try {
      const res = await api("/api/profiles/save-generated", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({
          name,
          description,
          instructions,
          reference_example: state.creatorDraft.reference_example,
          activate,
        }),
      });
      state.config = res.config;
      state.selectedProfileId = res.profile.id;
      renderProfilesTab();
      populateProfileSelects();
      showToast(
        activate
          ? `Perfil "${res.profile.name}" salvo com molde fixado e ativado como padrão!`
          : `Perfil "${res.profile.name}" salvo com molde fixado!`,
        "success",
        5000
      );
      activateTab("profiles");
    } catch (err) {
      showToast(`Erro ao salvar perfil: ${err.message}`, "error", 6000);
    }
  }

  document.getElementById("btn-creator-save").addEventListener("click", () => saveGeneratedProfile(false));
  document.getElementById("btn-creator-save-activate").addEventListener("click", () => saveGeneratedProfile(true));

  const btnCopyPreview = document.getElementById("btn-copy-preview");
  if (btnCopyPreview) {
    btnCopyPreview.addEventListener("click", async () => {
      const text = document.getElementById("thermal-preview-pre").textContent || "";
      if (!text.trim()) return;
      try {
        await navigator.clipboard.writeText(text);
        showToast("Texto do cupom copiado para a área de transferência.", "success", 2500);
      } catch (_err) {
        showToast("Não foi possível copiar automaticamente.", "warning");
      }
    });
  }

  // ---------- Sobre & Apoiar (Créditos e Pix) ----------
  const AUTHOR_EMAIL = "hneemias.barbosa@gmail.com";
  const PIX_BRCODE =
    "00020126790014br.gov.bcb.pix0126hneemias.barbosa@gmail.com0227Obrigado pelo Impressora IA5204000053039865802BR5922HNEEMIAS SOUZA BARBOSA6005EDEIA62200516CAFEIMPRESSORAIA6304F584";

  async function copyToClipboard(value, successMsg) {
    try {
      await navigator.clipboard.writeText(value);
      showToast(successMsg, "success", 3200);
    } catch (_err) {
      // Fallback para ambientes mais antigos sem Clipboard API
      const ta = document.createElement("textarea");
      ta.value = value;
      ta.style.position = "fixed";
      ta.style.opacity = "0";
      document.body.appendChild(ta);
      ta.select();
      try {
        document.execCommand("copy");
        showToast(successMsg, "success", 3200);
      } catch (_e2) {
        showToast("Não foi possível copiar automaticamente. Copie manualmente: " + value, "warning", 6000);
      }
      ta.remove();
    }
  }

  const btnSidebarCredit = document.getElementById("btn-sidebar-credit");
  if (btnSidebarCredit) {
    btnSidebarCredit.addEventListener("click", () => activateTab("about"));
  }

  const btnCopyAuthorEmail = document.getElementById("btn-copy-author-email");
  if (btnCopyAuthorEmail) {
    btnCopyAuthorEmail.addEventListener("click", () =>
      copyToClipboard(AUTHOR_EMAIL, "E-mail copiado: " + AUTHOR_EMAIL)
    );
  }

  const btnCopyPixKey = document.getElementById("btn-copy-pix-key");
  if (btnCopyPixKey) {
    btnCopyPixKey.addEventListener("click", () =>
      copyToClipboard(AUTHOR_EMAIL, "Chave Pix copiada! Obrigado pelo café.")
    );
  }

  const btnCopyPixBrcode = document.getElementById("btn-copy-pix-brcode");
  if (btnCopyPixBrcode) {
    btnCopyPixBrcode.addEventListener("click", () =>
      copyToClipboard(PIX_BRCODE, "Código Pix Copia e Cola copiado! Cole no app do seu banco.")
    );
  }

  // ---------- Tempo real via SSE ----------
  function upsertJob(job) {
    const idx = state.jobs.findIndex((j) => j.id === job.id);
    const prevStatus = idx >= 0 ? state.jobs[idx].status : null;
    if (idx >= 0) {
      state.jobs[idx] = job;
    } else {
      state.jobs.unshift(job);
      state.selectedJobId = job.id;
      if (job.source === "virtual_printer") {
        showToast(`Nova impressão recebida do ERP (${job.original_filename})!`, "info");
      }
    }
    if (job.status === "error" && prevStatus !== "error") {
      notifyJobErrorToast(job);
    }
    renderJobList();
  }

  function connectSSE() {
    const source = new EventSource("/api/events");
    source.onmessage = (ev) => {
      try {
        const data = JSON.parse(ev.data);
        if (data.type === "job_updated" && data.job) {
          upsertJob(data.job);
        } else if (data.type === "job_deleted" && data.job_id) {
          state.jobs = state.jobs.filter((j) => j.id !== data.job_id);
          if (state.selectedJobId === data.job_id) {
            state.selectedJobId = state.jobs[0] ? state.jobs[0].id : null;
          }
          renderJobList();
        }
      } catch (_err) {
        // Ignora keepalive
      }
    };
    source.onerror = () => {
      source.close();
      setTimeout(connectSSE, 3000);
    };
  }

  // ---------- Inicialização ----------
  async function loadStatus() {
    state.status = await api("/api/status");
    renderStatus();
  }

  async function loadConfig() {
    state.config = await api("/api/config");
    renderSettingsForm();
    renderProfilesTab();
    populateProfileSelects();
  }

  async function loadPrinters() {
    const res = await api("/api/printers");
    state.printers = res.printers || [];
    renderPrinterSelect();
  }

  async function loadJobs() {
    state.jobs = await api("/api/jobs");
    renderJobList();
  }

  async function init() {
    activateTab(getTabFromPathname(window.location.pathname), { pushHistory: false });
    try {
      await Promise.all([loadPrinters(), loadConfig(), loadStatus(), loadJobs()]);
      renderPrinterSelect();
      if (state.config && state.config.gemini_api_key) {
        fetchGeminiModels(state.config.gemini_api_key, { silent: true }).catch(() => { });
      }
      connectSSE();
    } catch (err) {
      showToast(`Erro ao inicializar painel: ${err.message}`, "error", 6000);
    }
  }

  init();
})();
