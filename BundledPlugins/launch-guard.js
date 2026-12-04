export const manifest = {
  id: "launch-guard",
  name: "Launch Guard",
  version: "1.0.0",
  author: "Zenith Team",
  description: "Pre-launch integrity checks for conflicting renderer mods, duplicate IDs, and RAM sizing, plus Discord mod-count status.",
  permissions: ["fs.instances"]
};

export const settings = [
  {
    key: "strictBlockConflicts",
    type: "bool",
    title: "Block launch on critical conflicts",
    description: "Prevent launching if conflicting renderers or duplicate mods are detected (otherwise shows a warning).",
    default: false
  },
  {
    key: "syncDiscordRpc",
    type: "bool",
    title: "Show mod count in Discord status",
    description: "Display active mod count in Discord Rich Presence while playing.",
    default: true
  }
];

const I18N = {
  en: {
    nav_title: "Launch Guard",
    tab_title: "Launch Check",
    subtitle: "Pre-launch check for duplicate mods, renderer clashes, and RAM headroom.",
    empty_profile: "Select a Minecraft profile to run an integrity check.",
    btn_recheck: "Run check",
    btn_take_ram: "Set RAM to {0} MB",
    btn_disable_mod: "Disable {0}",
    btn_open_mods: "Open Mods",
    status_ok: "Ready to launch ({0} active mod(s), {1} MB RAM)",
    status_warn: "Warnings found: {0}",
    card_findings: "Pre-launch Findings",
    no_findings: "No duplicate mods, renderer clashes, or memory issues detected.",
    dup_title: "Duplicate Mod ID: {0}",
    dup_desc: "Enabled files sharing this ID: {0}",
    render_title: "Conflicting renderer/shader mods ({0} vs {1})",
    render_desc: "These mods patch the same rendering pipeline and usually crash on startup.",
    vanilla_title: "Mods found in a Vanilla profile ({0})",
    vanilla_desc: "Vanilla ignores mods/ files; install Fabric/Forge/NeoForge or disable them.",
    low_ram_title: "RAM ({0} MB) may be low for {1} active mods",
    low_ram_desc: "Recommended minimum for this mod count is {0} MB (system memory: {1} MB).",
    strict_block_reason: "Launch blocked by Launch Guard: {0}",
    warn_toast: "Launch Guard warning: {0}",
    fix_ram_toast: "Updated RAM to {0} MB.",
    fix_mod_toast: "Disabled mod {0}.",
    discord_details: "Playing {0}",
    discord_state_mods: "{0} {1} · {2} mods",
    discord_state_vanilla: "{0} Vanilla"
  },
  ru: {
    nav_title: "Проверка запуска",
    tab_title: "Аудит запуска",
    subtitle: "Предзапускная проверка дубликатов модов, конфликтов рендера и объёма RAM.",
    empty_profile: "Выберите профиль Minecraft для проверки готовности к запуску.",
    btn_recheck: "Проверить сейчас",
    btn_take_ram: "Выделить {0} МБ RAM",
    btn_disable_mod: "Отключить {0}",
    btn_open_mods: "Открыть моды",
    status_ok: "Готово к запуску ({0} активных мод(ов), {1} МБ RAM)",
    status_warn: "Найдено предупреждений: {0}",
    card_findings: "Замечания перед запуском",
    no_findings: "Дубликатов модов, конфликтов рендереров и проблем с памятью не найдено.",
    dup_title: "Дубликат Mod ID: {0}",
    dup_desc: "Одновременно включены файлы: {0}",
    render_title: "Конфликт модов рендера/шейдеров ({0} и {1})",
    render_desc: "Оба мода меняют конвейер рендеринга и обычно вызывают краш при старте.",
    vanilla_title: "В профиле Vanilla обнаружены моды ({0})",
    vanilla_desc: "Чистый Vanilla не загружает папку mods/; установите загрузчик или отключите моды.",
    low_ram_title: "Мало RAM ({0} МБ) для {1} активных модов",
    low_ram_desc: "Для такого числа модов рекомендуется минимум {0} МБ (в системе: {1} МБ).",
    strict_block_reason: "Запуск остановлен проверкой: {0}",
    warn_toast: "Предупреждение перед запуском: {0}",
    fix_ram_toast: "Лимит RAM увеличен до {0} МБ.",
    fix_mod_toast: "Мод {0} отключён.",
    discord_details: "Играет в {0}",
    discord_state_mods: "{0} {1} · {2} мод.",
    discord_state_vanilla: "{0} Vanilla"
  },
  uk: {
    nav_title: "Перевірка запуску",
    tab_title: "Аудит запуску",
    subtitle: "Перевірка дублікатів модів, конфліктів рендера та обсягу RAM перед стартом.",
    empty_profile: "Виберіть профіль Minecraft для перевірки.",
    btn_recheck: "Перевірити зараз",
    btn_take_ram: "Виділити {0} МБ RAM",
    btn_disable_mod: "Вимкнути {0}",
    btn_open_mods: "Відкрити моди",
    status_ok: "Готово до запуску ({0} активних мод(ів), {1} МБ RAM)",
    status_warn: "Знайдено попереджень: {0}",
    card_findings: "Зауваження перед запуском",
    no_findings: "Дублікатів, конфліктів рендера та проблем із пам'яттю не виявлено.",
    dup_title: "Дублікат Mod ID: {0}",
    dup_desc: "Одночасно увімкнені файли: {0}",
    render_title: "Конфлікт модів рендера/шейдерів ({0} і {1})",
    render_desc: "Ці моди конфліктують під час ініціалізації графіки.",
    vanilla_title: "У профілі Vanilla знайдено моди ({0})",
    vanilla_desc: "Vanilla ігнорує папку mods/; виберіть завантажувач або вимкніть моди.",
    low_ram_title: "Замало RAM ({0} МБ) для {1} активних модів",
    low_ram_desc: "Рекомендований мінімум: {0} МБ (у системі: {1} МБ).",
    strict_block_reason: "Запуск заблоковано: {0}",
    warn_toast: "Попередження запуску: {0}",
    fix_ram_toast: "RAM оновлено до {0} МБ.",
    fix_mod_toast: "Мод {0} вимкнено.",
    discord_details: "Грає в {0}",
    discord_state_mods: "{0} {1} · {2} мод.",
    discord_state_vanilla: "{0} Vanilla"
  },
  de: {
    nav_title: "Startprüfung",
    tab_title: "Start-Audit",
    subtitle: "Prüft vor dem Start auf doppelte Mods, Renderer-Konflikte und ausreichend RAM.",
    empty_profile: "Wähle ein Minecraft-Profil für die Prüfung aus.",
    btn_recheck: "Jetzt prüfen",
    btn_take_ram: "RAM auf {0} MB setzen",
    btn_disable_mod: "{0} deaktivieren",
    btn_open_mods: "Mods öffnen",
    status_ok: "Startbereit ({0} aktive Mods, {1} MB RAM)",
    status_warn: "Hinweise gefunden: {0}",
    card_findings: "Prüfergebnisse vor Start",
    no_findings: "Keine doppelten Mods, Renderer-Konflikte oder Speicherengpässe erkannt.",
    dup_title: "Doppelte Mod-ID: {0}",
    dup_desc: "Gleichzeitig aktive Dateien: {0}",
    render_title: "Renderer-/Shader-Konflikt ({0} vs. {1})",
    render_desc: "Diese Mods überschneiden sich im Rendering und führen meist zum Absturz.",
    vanilla_title: "Mods in einem Vanilla-Profil gefunden ({0})",
    vanilla_desc: "Vanilla lädt keine Mods aus mods/.",
    low_ram_title: "Wenig RAM ({0} MB) für {1} aktive Mods",
    low_ram_desc: "Empfohlenes Minimum: {0} MB (System-RAM: {1} MB).",
    strict_block_reason: "Start gestoppt: {0}",
    warn_toast: "Starthinweis: {0}",
    fix_ram_toast: "RAM auf {0} MB erhöht.",
    fix_mod_toast: "Mod {0} deaktiviert.",
    discord_details: "Spielt {0}",
    discord_state_mods: "{0} {1} · {2} Mods",
    discord_state_vanilla: "{0} Vanilla"
  },
  fr: {
    nav_title: "Contrôle pré-lancement",
    tab_title: "Audit de lancement",
    subtitle: "Vérifie les doublons de mods, conflits de rendu et la RAM avant de lancer.",
    empty_profile: "Sélectionnez un profil Minecraft pour l'analyser.",
    btn_recheck: "Analyser",
    btn_take_ram: "Définir RAM à {0} Mo",
    btn_disable_mod: "Désactiver {0}",
    btn_open_mods: "Ouvrir Mods",
    status_ok: "Prêt à lancer ({0} mod(s) actifs, {1} Mo RAM)",
    status_warn: "Avertissements : {0}",
    card_findings: "Points détectés avant lancement",
    no_findings: "Aucun doublon, conflit de rendu ou manque de RAM détecté.",
    dup_title: "ID de mod en double : {0}",
    dup_desc: "Fichiers actifs partageant cet ID : {0}",
    render_title: "Conflit de moteurs de rendu ({0} vs {1})",
    render_desc: "Ces mods modifient tous deux le pipeline graphique et entrent en conflit.",
    vanilla_title: "Mods présents sur un profil Vanilla ({0})",
    vanilla_desc: "Vanilla ignore le dossier mods/.",
    low_ram_title: "RAM faible ({0} Mo) pour {1} mods actifs",
    low_ram_desc: "Minimum conseillé : {0} Mo (mémoire système : {1} Mo).",
    strict_block_reason: "Lancement bloqué : {0}",
    warn_toast: "Alerte de lancement : {0}",
    fix_ram_toast: "RAM mise à jour à {0} Mo.",
    fix_mod_toast: "Mod {0} désactivé.",
    discord_details: "Joue à {0}",
    discord_state_mods: "{0} {1} · {2} mods",
    discord_state_vanilla: "{0} Vanilla"
  },
  tr: {
    nav_title: "Başlatma Denetçisi",
    tab_title: "Başlatma Denetimi",
    subtitle: "Başlatmadan önce yinelenen modları, görüntü çakışmalarını ve RAM'i kontrol eder.",
    empty_profile: "Denetlemek için bir Minecraft profili seçin.",
    btn_recheck: "Şimdi denetle",
    btn_take_ram: "RAM'i {0} MB yap",
    btn_disable_mod: "{0} devre dışı bırak",
    btn_open_mods: "Modları aç",
    status_ok: "Başlatmaya hazır ({0} etkin mod, {1} MB RAM)",
    status_warn: "Bulunan uyarılar: {0}",
    card_findings: "Başlatma Öncesi Bulgular",
    no_findings: "Yinelenen mod, görüntü çakışması veya RAM sorunu bulunamadı.",
    dup_title: "Yinelenen Mod ID: {0}",
    dup_desc: "Aynı ID'ye sahip etkin dosyalar: {0}",
    render_title: "Çakışan görüntü/gölgelendirici modları ({0} ve {1})",
    render_desc: "Bu modlar aynı görüntü hattını değiştirir ve genelde çökmeye yol açar.",
    vanilla_title: "Vanilla profilinde mod bulundu ({0})",
    vanilla_desc: "Vanilla mods/ klasörünü yüklemez.",
    low_ram_title: "{1} etkin mod için RAM ({0} MB) düşük olabilir",
    low_ram_desc: "Önerilen minimum: {0} MB (sistem belleği: {1} MB).",
    strict_block_reason: "Başlatma engellendi: {0}",
    warn_toast: "Başlatma uyarısı: {0}",
    fix_ram_toast: "RAM {0} MB olarak güncellendi.",
    fix_mod_toast: "{0} modu devre dışı bırakıldı.",
    discord_details: "{0} oynuyor",
    discord_state_mods: "{0} {1} · {2} mod",
    discord_state_vanilla: "{0} Vanilla"
  }
};

export function register(api) {
  let lang = normalizeLang(api.launcher.getLanguage ? api.launcher.getLanguage() : "en");
  let sidebarHandle = null;
  const tabHandles = {};

  function normalizeLang(code) {
    const clean = String(code || "en").trim().toLowerCase().split(/[-_]/)[0];
    return I18N[clean] ? clean : "en";
  }

  function t(key) {
    const dict = I18N[lang] || I18N.en;
    let str = dict[key] !== undefined ? dict[key] : (I18N.en[key] !== undefined ? I18N.en[key] : key);
    for (let i = 1; i < arguments.length; i++) {
      str = str.replace(new RegExp("\\{" + (i - 1) + "\\}", "g"), String(arguments[i] == null ? "" : arguments[i]));
    }
    return str;
  }

  function inspectInstance(inst) {
    const mods = (api.instances.getMods(inst.id) || []).filter(m => m && m.isEnabled);
    const settingsInfo = api.instances.getSettings(inst.id) || { effectiveRamMb: 4096, systemMemoryMb: 8192 };
    const findings = [];

    // 1. Duplicate mod IDs
    const byId = {};
    mods.forEach(m => {
      const id = String(m.id || "").trim().toLowerCase();
      if (!id) return;
      byId[id] = byId[id] || [];
      byId[id].push(m);
    });
    Object.keys(byId).forEach(id => {
      if (byId[id].length > 1) {
        findings.push({
          critical: true,
          title: t("dup_title", id),
          desc: t("dup_desc", byId[id].map(x => x.fileName).join(", ")),
          actions: [
            { kind: "disable", mod: byId[id][1] },
            { kind: "open_mods" }
          ]
        });
      }
    });

    // 2. Renderer/shader incompatibility matrix
    const pairs = [
      [/optifine|optifabric/i, /sodium|embeddium|rubidium|iris|oculus/i],
      [/sodium/i, /embeddium|rubidium/i],
      [/iris/i, /oculus/i]
    ];
    pairs.forEach(pair => {
      const mA = mods.find(m => pair[0].test(m.id + " " + m.fileName));
      const mB = mods.find(m => pair[1].test(m.id + " " + m.fileName));
      if (mA && mB && mA.fileName !== mB.fileName) {
        findings.push({
          critical: true,
          title: t("render_title", mA.name, mB.name),
          desc: t("render_desc"),
          actions: [
            { kind: "disable", mod: mA },
            { kind: "disable", mod: mB }
          ]
        });
      }
    });

    // 3. Enabled mods on Vanilla profile
    if (String(inst.loaderType || "").toLowerCase() === "vanilla" && mods.length > 0) {
      findings.push({
        critical: false,
        title: t("vanilla_title", mods.length),
        desc: t("vanilla_desc"),
        actions: [{ kind: "open_mods" }]
      });
    }

    // 4. Low RAM threshold heuristic
    const curRam = settingsInfo.effectiveRamMb || 4096;
    const sysMb = settingsInfo.systemMemoryMb || 8192;
    const recommendedRam = mods.length >= 25 ? 4096 : (mods.length >= 10 ? 3072 : 0);
    if (recommendedRam > 0 && curRam < recommendedRam && sysMb >= recommendedRam + 1024) {
      findings.push({
        critical: false,
        title: t("low_ram_title", curRam, mods.length),
        desc: t("low_ram_desc", recommendedRam, sysMb),
        actions: [{ kind: "ram", ramMb: recommendedRam }]
      });
    }

    return {
      instance: inst,
      enabledModsCount: mods.length,
      ramMb: curRam,
      findings: findings
    };
  }

  function renderAudit(inst) {
    if (!inst) {
      return [
        { type: "heading", text: t("nav_title"), subtitle: t("subtitle") },
        { type: "text", text: t("empty_profile"), muted: true }
      ];
    }

    const res = inspectInstance(inst);
    const blocks = [
      { type: "heading", text: inst.name, subtitle: t("subtitle") },
      {
        type: "row",
        spacing: 8,
        children: [
          {
            type: "badge",
            text: res.findings.length === 0
              ? t("status_ok", res.enabledModsCount, res.ramMb)
              : t("status_warn", res.findings.length),
            tone: res.findings.length === 0 ? "accent" : "danger"
          },
          {
            type: "button",
            text: t("btn_recheck"),
            style: "sub",
            onClick: () => redraw()
          }
        ]
      }
    ];

    if (res.findings.length === 0) {
      blocks.push({
        type: "card",
        title: t("card_findings"),
        children: [{ type: "text", text: t("no_findings"), muted: true }]
      });
      return blocks;
    }

    res.findings.forEach(f => {
      const buttons = (f.actions || []).map((a, idx) => {
        if (a.kind === "disable") {
          return {
            type: "button",
            text: t("btn_disable_mod", a.mod.name),
            style: idx === 0 ? "primary" : "sub",
            onClick: () => {
              api.instances.setModEnabled(inst.id, a.mod.fileName, false)
                .then(ok => {
                  if (ok) {
                    api.ui.showToast(t("fix_mod_toast", a.mod.name));
                    redraw();
                  }
                });
            }
          };
        }
        if (a.kind === "ram") {
          return {
            type: "button",
            text: t("btn_take_ram", a.ramMb),
            style: "primary",
            onClick: () => {
              api.instances.updateSettings(inst.id, { ramMb: a.ramMb })
                .then(ok => {
                  if (ok) {
                    api.ui.showToast(t("fix_ram_toast", a.ramMb));
                    redraw();
                  }
                });
            }
          };
        }
        return {
          type: "button",
          text: t("btn_open_mods"),
          style: "sub",
          onClick: () => api.instances.openSettings(inst.id, "Mods")
        };
      });

      blocks.push({
        type: "card",
        title: f.title,
        children: [
          { type: "text", text: f.desc, muted: true },
          { type: "row", spacing: 8, children: buttons }
        ]
      });
    });

    return blocks;
  }

  function redraw() {
    if (sidebarHandle) {
      sidebarHandle.setTitle(t("nav_title"));
      sidebarHandle.update(renderAudit(api.instances.getSelected()));
    }
    Object.keys(tabHandles).forEach(id => {
      const h = tabHandles[id];
      if (!h) return;
      h.setTitle(t("tab_title"));
      h.update(renderAudit(api.instances.getById(id)));
    });
  }

  const shieldSvg = "M12 1L3 5v6c0 5.55 3.84 10.74 9 12 5.16-1.26 9-6.45 9-12V5l-9-4zm-1 6h2v6h-2V7zm0 8h2v2h-2v-2z";

  sidebarHandle = api.ui.addSidebarPage({
    id: "launch-guard-sidebar",
    title: t("nav_title"),
    iconSvg: shieldSvg,
    order: 220,
    render: () => renderAudit(api.instances.getSelected())
  });

  api.ui.addInstanceTab({
    id: "launch-guard-tab",
    title: t("tab_title"),
    iconSvg: shieldSvg,
    order: 220,
    render: (inst, ctx) => {
      tabHandles[inst.id] = ctx;
      return renderAudit(inst);
    }
  });

  api.onBeforeGameLaunch(ctx => {
    const res = inspectInstance(ctx.instance);
    if (res.findings.length > 0) {
      const firstCritical = res.findings.find(f => f.critical);
      if (firstCritical && api.config.get("strictBlockConflicts", false)) {
        ctx.cancel = true;
        ctx.cancelReason = t("strict_block_reason", firstCritical.title);
      } else {
        api.ui.showToast(t("warn_toast", res.findings[0].title));
      }
      redraw();
    }
  });

  api.onGameLaunched(inst => {
    if (!api.config.get("syncDiscordRpc", true)) return;
    const mods = (api.instances.getMods(inst.id) || []).filter(m => m && m.isEnabled);
    const stateText = String(inst.loaderType || "").toLowerCase() === "vanilla"
      ? t("discord_state_vanilla", inst.version)
      : t("discord_state_mods", inst.version, inst.loaderType, mods.length);
    api.discord.setOverride({ details: t("discord_details", inst.name), state: stateText });
  });

  api.onGameExited(() => {
    api.discord.clearOverride();
  });

  api.onInstanceSelected(() => redraw());
  api.onLanguageChanged(nextLang => {
    lang = normalizeLang(nextLang);
    redraw();
  });
}
